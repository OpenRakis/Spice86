namespace Spice86.Tests.Emulator.Devices.Sound;

using FluentAssertions;

using Spice86.Core.Emulator.Devices.Sound.Blaster;
using Spice86.Core.Emulator.VM;

using Xunit;

/// <summary>
/// A Sound Blaster 16 DMA playback must reach the same DMA counter state and raise its IRQ on the
/// same emulated cycle no matter what the host mixer thread does: never pulling, pulling very fast,
/// locking the mixer (which stops the output queue) in the middle of the playback, or the DAC
/// channel being disabled the way the mixer's channel sleep does it. The machine is stepped by hand
/// on the test thread, one millisecond per CPU cycle, so the only host-timing input is what the
/// test itself injects.
/// </summary>
public sealed class SoundBlasterDmaDeterminismTests {
    private const ushort DspWriteDataPort = 0x22C;
    private const ushort DmaChannel1AddressPort = 0x02;
    private const ushort DmaChannel1CountPort = 0x03;
    private const ushort DmaMaskPort = 0x0A;
    private const ushort DmaFlipFlopResetPort = 0x0C;
    private const ushort DmaChannel1PagePort = 0x83;
    private const byte UnmaskChannel1 = 0x01;
    private const byte SetTimeConstant = 0x40;
    private const byte SingleCycle8BitDmaDac = 0x14;
    private const byte AutoInit8BitDma = 0x1C;
    private const byte SetDmaBlockSize = 0x48;
    private const byte TimeConstantFor11025Hz = 165;
    private const byte SoundBlasterIrq = 7;
    private const int MaxSteps = 300;
    private const int ScenarioTimeoutSeconds = 30;

    public enum MixerBehavior {
        NeverPulls,
        PullsFast,
        LockedThenUnlocked,
        ChannelDisabledMidPlayback
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DmaPlaybackDoesNotDependOnTheMixerThread(bool autoInit) {
        PlaybackOutcome neverPulls = RunPlayback(autoInit, MixerBehavior.NeverPulls);
        PlaybackOutcome pullsFast = RunPlayback(autoInit, MixerBehavior.PullsFast);
        PlaybackOutcome lockedThenUnlocked = RunPlayback(autoInit, MixerBehavior.LockedThenUnlocked);
        PlaybackOutcome channelDisabled = RunPlayback(autoInit, MixerBehavior.ChannelDisabledMidPlayback);

        neverPulls.IrqCycle.Should().BePositive("the playback must raise the SB IRQ in the reference run");
        pullsFast.Should().Be(neverPulls);
        lockedThenUnlocked.Should().Be(neverPulls);
        channelDisabled.Should().Be(neverPulls);
    }

    private sealed record PlaybackOutcome(int IrqCycle, uint DmaLeft, int Steps);

    private static PlaybackOutcome RunPlayback(bool autoInit, MixerBehavior behavior) {
        // The scenario can hang on a broken implementation: a GenerateFrames call that adds no
        // frame spins its loop forever inside ProcessEvents. Run it on a background thread so the
        // test fails instead of hanging the test run.
        Task<PlaybackOutcome> task = Task.Run(() => RunPlaybackCore(autoInit, behavior));
        bool completed = task.Wait(TimeSpan.FromSeconds(ScenarioTimeoutSeconds));
        completed.Should().BeTrue($"the playback must terminate (mixer behavior {behavior})");
        return task.Result;
    }

    private static PlaybackOutcome RunPlaybackCore(bool autoInit, MixerBehavior behavior) {
        using Spice86Creator creator = new("externalint", sbType: SbType.Sb16, instructionTimeScale: 1000);
        using Spice86DependencyInjection di = creator.Create();
        Machine machine = di.Machine;

        // Keep the real mixer thread out of the way: the lock stops the output queue (the SB's
        // NotifyLockMixer) and blocks the mixer thread, so the only pulls are the ones the test
        // injects itself. The lock is held on this thread for the whole run, except that the
        // LockedThenUnlocked behavior releases it in the middle of the playback.
        machine.SoftwareMixer.LockMixerThread();
        bool lockHeld = true;
        try {
            ProgramDmaChannel1(machine, count: 255);
            WriteDsp(machine, SetTimeConstant, TimeConstantFor11025Hz);
            if (autoInit) {
                // Old-style auto-init reads its block size from the 0x48 block size register;
                // without it the size is zero and the IRQ fires at once.
                WriteDsp(machine, SetDmaBlockSize, 0xFF, 0x00);
                WriteDsp(machine, AutoInit8BitDma);
            } else {
                WriteDsp(machine, SingleCycle8BitDmaDac, 0xFF, 0x00);
            }
            machine.IoPortDispatcher.WriteByte(DmaMaskPort, UnmaskChannel1);

            int irqCycle = 0;
            int step = 0;
            int stepsAfterIrq = -1;
            while (step < MaxSteps) {
                machine.CpuState.Cycles++;
                machine.EmulationLoopScheduler.ProcessEvents();
                step++;

                if (behavior == MixerBehavior.PullsFast) {
                    // BulkDequeue blocks while the running queue does not have enough frames, and
                    // no concurrent producer fills it on this single thread. Stop the queue first
                    // so the pull returns at once with whatever is available, like the mixer's own
                    // NotifyLockMixer does.
                    machine.SoundBlaster.OutputQueue.Stop();
                    machine.SoundBlaster.DacChannel.Mix(4096);
                }
                if (behavior == MixerBehavior.LockedThenUnlocked && step == 10 && lockHeld) {
                    machine.SoftwareMixer.UnlockMixerThread();
                    lockHeld = false;
                }
                if (behavior == MixerBehavior.ChannelDisabledMidPlayback && step == 5) {
                    machine.SoundBlaster.DacChannel.Enable(false);
                }

                if (irqCycle == 0) {
                    (byte Irq, byte VectorNumber)? next = machine.DualPic.PeekNextRequest();
                    if (next is { } request && request.Irq == SoundBlasterIrq) {
                        irqCycle = (int)machine.CpuState.Cycles;
                        stepsAfterIrq = step + 5;
                    }
                } else if (step >= stepsAfterIrq) {
                    break;
                }
            }

            uint dmaLeft = machine.SoundBlaster.CaptureState().Dma.Left;
            return new PlaybackOutcome(irqCycle, dmaLeft, step);
        } finally {
            if (lockHeld) {
                machine.SoftwareMixer.UnlockMixerThread();
            }
        }
    }

    private static void ProgramDmaChannel1(Machine machine, ushort count) {
        machine.IoPortDispatcher.WriteByte(DmaFlipFlopResetPort, 0);
        machine.IoPortDispatcher.WriteByte(DmaChannel1PagePort, 0x02);
        machine.IoPortDispatcher.WriteByte(DmaChannel1AddressPort, 0x00);
        machine.IoPortDispatcher.WriteByte(DmaChannel1AddressPort, 0x10);
        machine.IoPortDispatcher.WriteByte(DmaChannel1CountPort, (byte)(count & 0xFF));
        machine.IoPortDispatcher.WriteByte(DmaChannel1CountPort, (byte)(count >> 8));
    }

    private static void WriteDsp(Machine machine, params byte[] values) {
        foreach (byte value in values) {
            machine.IoPortDispatcher.WriteByte(DspWriteDataPort, value);
        }
    }
}
