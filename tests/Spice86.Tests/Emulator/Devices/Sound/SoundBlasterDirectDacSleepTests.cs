namespace Spice86.Tests.Emulator.Devices.Sound;

using FluentAssertions;

using Spice86.Core.Emulator.Devices.Sound.Blaster;
using Spice86.Core.Emulator.VM;

using Xunit;

/// <summary>
/// The mixer thread puts the DAC channel to sleep by host time. Direct DAC output (DSP command 0x10) that
/// wakes the channel must leave the emulated timing as it is when the channel did not sleep.
/// </summary>
public sealed class SoundBlasterDirectDacSleepTests {
    private const ushort DspWriteDataPort = 0x22C;
    private const byte SoundBlasterIrq = 7;
    private const int CyclesPerSecond = 1000000;
    private const int MaxSteps = 100000;

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 50)]
    [InlineData(true, 100)]
    [InlineData(true, 150)]
    [InlineData(false, 150)]
    public void ShortDmaAfterDirectDacDoesNotDependOnChannelSleep(bool sleeps, int cyclesBeforeDma) {
        (int Rate, long IrqCycle) reference = Run(false, cyclesBeforeDma);
        (int Rate, long IrqCycle) outcome = Run(sleeps, cyclesBeforeDma);

        reference.IrqCycle.Should().BePositive("the transfer must raise the SB IRQ in the reference run");
        outcome.Should().Be(reference);
    }

    [Fact]
    public void LongEmulatedPauseResetsTheRateMeasurementWithoutASleep() {
        // No sleep, but a pause longer than the idle reset: the rate measurement starts over,
        // so the channel never measures the 5000 Hz of the second play and keeps the first rate.
        (int Rate, long IrqCycle) shortPause = Run(false, cyclesBeforeDma: 50);
        (int Rate, long IrqCycle) longPause = Run(false, cyclesBeforeDma: 50, waitMs: 600);

        longPause.IrqCycle.Should().BePositive("the transfer must raise the SB IRQ");
        shortPause.Rate.Should().Be(5000, "without a reset the measurement follows the second play");
        longPause.Rate.Should().Be(8000, "after the reset the measurement starts again at the minimum rate");
    }

    private static (int Rate, long IrqCycle) Run(bool sleeps, int cyclesBeforeDma, int waitMs = 200) {
        using Spice86Creator creator = new("externalint", sbType: SbType.Sb16, instructionTimeScale: CyclesPerSecond);
        using Spice86DependencyInjection di = creator.Create();
        Machine machine = di.Machine;
        machine.SoftwareMixer.LockMixerThread();
        try {
            PlayDirect(machine, samples: 40, cyclesPerSample: CyclesPerSecond / 8000);
            Step(machine, CyclesPerSecond * waitMs / 1000);
            if (sleeps) {
                machine.SoundBlaster.DacChannel.Enable(false);
            }
            PlayDirect(machine, samples: 40, cyclesPerSample: CyclesPerSecond / 5000);
            Step(machine, cyclesBeforeDma);
            int rate = machine.SoundBlaster.DacChannel.SampleRate;

            // Four bytes on DMA channel 1, which keeps the per-frame event of the direct output
            machine.IoPortDispatcher.WriteByte(0x0C, 0);
            machine.IoPortDispatcher.WriteByte(0x83, 0x02);
            machine.IoPortDispatcher.WriteByte(0x02, 0x00);
            machine.IoPortDispatcher.WriteByte(0x02, 0x10);
            machine.IoPortDispatcher.WriteByte(0x03, 0x03);
            machine.IoPortDispatcher.WriteByte(0x03, 0x00);
            WriteDsp(machine, 0x40, 165);
            WriteDsp(machine, 0x14, 0x03, 0x00);
            machine.IoPortDispatcher.WriteByte(0x0A, 0x01);
            long start = machine.CpuState.Cycles;
            for (int i = 0; i < MaxSteps; i++) {
                Step(machine, 1);
                if (machine.DualPic.PeekNextRequest() is { } request && request.Irq == SoundBlasterIrq) {
                    return (rate, machine.CpuState.Cycles - start);
                }
            }
            return (rate, 0);
        } finally {
            machine.SoftwareMixer.UnlockMixerThread();
        }
    }

    private static void PlayDirect(Machine machine, int samples, int cyclesPerSample) {
        for (int i = 0; i < samples; i++) {
            WriteDsp(machine, 0x10, 0x80);
            Step(machine, cyclesPerSample);
        }
    }

    private static void Step(Machine machine, int cycles) {
        for (int i = 0; i < cycles; i++) {
            machine.CpuState.Cycles++;
            machine.EmulationLoopScheduler.ProcessEvents();
        }
    }

    private static void WriteDsp(Machine machine, params byte[] values) {
        foreach (byte value in values) {
            machine.IoPortDispatcher.WriteByte(DspWriteDataPort, value);
        }
    }
}
