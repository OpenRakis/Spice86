namespace Spice86.Tests.Emulator.Devices.Sound;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Audio.Common;
using Spice86.Audio.Filters;
using Spice86.Core.CLI.RuntimeOptions;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.DirectMemoryAccess;
using Spice86.Core.Emulator.Devices.ExternalInput;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.Devices.Sound.Blaster;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.Mmu;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Core.Emulator.VM.DeviceScheduler;

/// <summary>
/// The real sound stack (I/O ports, DMA controllers, PICs, device scheduler, mixer, OPL and Sound Blaster)
/// on a clock that the test moves by hand. The card is programmed through its ports, as a DOS program does.
/// The rig holds the mixer lock, so the mixer thread never pulls: only the test plays the mixer's role.
/// Create, use and dispose a rig on one thread, because that thread owns the mixer lock.
/// </summary>
internal sealed class SoundStackRig : IDisposable {
    public const int MixerBlockFrames = 1024;
    public const int MixerRateHz = 48000;
    public const byte SoundBlasterIrq = 7;
    public const uint DmaBufferAddress = 0x21000;

    private const ushort Base = 0x220;
    private readonly IEmulatedClock _clock = Substitute.For<IEmulatedClock>();
    private readonly PauseHandler _pauseHandler;
    private double _nowMs;

    public SoundStackRig(SbType sbType, bool followsHostTime = true) {
        ILogger logger = Substitute.For<ILogger>();
        State state = new(CpuModel.INTEL_80386);
        _clock.ElapsedTimeMs.Returns(_ => _nowMs);
        FollowsHostTime = followsHostTime;
        _clock.FollowsHostTime.Returns(_ => FollowsHostTime);
        Ports = new IOPortDispatcher(new AddressReadWriteBreakpoints(), state, logger, false);
        Memory = new Memory(new AddressReadWriteBreakpoints(), new Ram(0x200000), new A20Gate(),
            new RealModeMmu386(), false);
        Scheduler = new DeviceScheduler(_clock, logger, "sound rig");
        Pic = new DualPic(Ports, state, logger, false);
        DmaBus dmaBus = new(Memory, state, Ports, false, logger);
        _pauseHandler = new PauseHandler(logger);
        Mixer = new SoftwareMixer(AudioEngine.Dummy, _pauseHandler);
        AudioRuntimeOptions options = new(AudioEngine.Dummy, null, OplMode.Opl3, Base, true,
            SoundBlasterIrq, 1, 5, sbType);
        Opl = new Opl3Fm(options, Mixer, state, _clock, Ports, false, logger);
        Card = new SoundBlaster(Ports, state, dmaBus, Pic, Mixer, Opl, logger, Scheduler, _clock, options);
        Mixer.LockMixerThread();
        // The lock stops the device queues. Only the mixer thread must stay out of the way, so run them again.
        Card.OutputQueue.Start();
    }

    public IOPortDispatcher Ports { get; }
    public Memory Memory { get; }
    public DeviceScheduler Scheduler { get; }
    public DualPic Pic { get; }
    public SoftwareMixer Mixer { get; }
    public Opl3Fm Opl { get; }
    public SoundBlaster Card { get; }
    public double NowMs => _nowMs;

    public bool FollowsHostTime { get; set; }

    public uint DmaLeft => Card.CaptureState().Dma.Left;

    public bool IrqRequested => (Pic.RequestedLines & (1 << SoundBlasterIrq)) != 0;

    public void Dispose() {
        Mixer.UnlockMixerThread();
        Opl.Dispose();
        Mixer.Dispose();
        _pauseHandler.Dispose();
    }

    /// <summary>Moves the clock in steps and runs the due device events after each step.</summary>
    public void Advance(double milliseconds, double stepMs = 1) {
        int steps = (int)Math.Round(milliseconds / stepMs);
        for (int i = 0; i < steps; i++) {
            _nowMs += stepMs;
            Scheduler.ProcessEvents();
        }
    }

    /// <summary>Advances until the card requests its IRQ and returns the time it took.</summary>
    public double AdvanceUntilIrq(double timeoutMs, double stepMs = 1) {
        double start = _nowMs;
        while (!IrqRequested) {
            if (_nowMs - start > timeoutMs) {
                throw new TimeoutException($"No Sound Blaster IRQ within {timeoutMs} ms.");
            }
            Advance(stepMs, stepMs);
        }
        return _nowMs - start;
    }

    /// <summary>Plays the mixer thread's pull of one block, without waiting for missing frames.</summary>
    public AudioFrame[] PullMixerBlock(int frames = MixerBlockFrames) {
        Card.OutputQueue.Stop();
        Card.DacChannel.Mix(frames);
        Card.OutputQueue.Start();
        if (Card.DacChannel.AudioFrames.Count == 0) {
            return [];
        }
        AudioFrame[] block = Card.DacChannel.AudioFrames.AsSpan()[..frames].ToArray();
        Card.DacChannel.AudioFrames.RemoveRange(0, frames);
        return block;
    }

    /// <summary>Starts the mixer thread's pull of one block and returns the number of frames, at the card's
    /// rate, that the mixer thread then waits for.</summary>
    public int StartMixerPull() {
        int wanted = (int)Math.Ceiling(MixerBlockFrames * ((float)Card.DacChannel.SampleRate / MixerRateHz));
        int available = Card.OutputQueue.Size;
        PullMixerBlock();
        return Math.Max(0, wanted - available);
    }

    /// <summary>Takes the frames the card made, at the card's own rate. This is not a mixer pull.</summary>
    public AudioFrame[] TakeCardFrames(int maxFrames = int.MaxValue) {
        AudioFrame[] frames = new AudioFrame[Math.Min(maxFrames, Card.OutputQueue.Size)];
        if (frames.Length > 0) {
            Card.OutputQueue.BulkDequeue(frames, frames.Length);
        }
        return frames;
    }

    public void Out(ushort port, byte value) => Ports.WriteByte(port, value);

    public byte In(ushort port) => Ports.ReadByte(port);

    public void WriteDsp(params byte[] values) {
        foreach (byte value in values) {
            Out(Base + 0xC, value);
        }
    }

    public byte ReadDsp() => In(Base + 0xA);

    public bool DspHasData => (In(Base + 0xE) & 0x80) != 0;

    public void Acknowledge8BitIrq() => In(Base + 0xE);

    public void Acknowledge16BitIrq() => In(Base + 0xF);

    public void WriteMixer(byte register, byte value) {
        Out(Base + 4, register);
        Out(Base + 5, value);
    }

    public byte ReadMixer(byte register) {
        Out(Base + 4, register);
        return In(Base + 5);
    }

    public void ResetDsp() {
        Out(Base + 6, 1);
        Out(Base + 6, 0);
        Advance(1);
    }

    /// <summary>Turns the speaker on and reads its status, as a program that checks the speaker does.</summary>
    public void EnableSpeaker() {
        WriteDsp(0xD1);
        WriteDsp(0xD8);
        ReadDsp();
    }

    public void SetRate(byte timeConstant) => WriteDsp(0x40, timeConstant);

    /// <summary>Copies the data to the DMA buffer and programs DMA channel 1 for it. The channel stays masked
    /// until <see cref="UnmaskDma8"/>.</summary>
    public void ProgramDma8(ReadOnlySpan<byte> data, bool autoInit = false) {
        CopyToDmaBuffer(data);
        int count = data.Length - 1;
        Out(0x0A, 0x05);
        Out(0x0C, 0);
        Out(0x0B, (byte)(autoInit ? 0x59 : 0x49));
        Out(0x83, (byte)(DmaBufferAddress >> 16));
        Out(0x02, (byte)(DmaBufferAddress & 0xFF));
        Out(0x02, (byte)((DmaBufferAddress >> 8) & 0xFF));
        Out(0x03, (byte)count);
        Out(0x03, (byte)(count >> 8));
    }

    public void UnmaskDma8() => Out(0x0A, 0x01);

    public void MaskDma8() => Out(0x0A, 0x05);

    /// <summary>The same as <see cref="ProgramDma8"/> for DMA channel 5, which counts 16-bit words.</summary>
    public void ProgramDma16(ReadOnlySpan<short> data, bool autoInit = false) {
        CopyToDmaBuffer(System.Runtime.InteropServices.MemoryMarshal.AsBytes(data));
        int count = data.Length - 1;
        uint wordAddress = (DmaBufferAddress >> 1) & 0xFFFF;
        Out(0xD4, 0x05);
        Out(0xD8, 0);
        Out(0xD6, (byte)(autoInit ? 0x59 : 0x49));
        Out(0x8B, (byte)(DmaBufferAddress >> 16));
        Out(0xC4, (byte)wordAddress);
        Out(0xC4, (byte)(wordAddress >> 8));
        Out(0xC6, (byte)count);
        Out(0xC6, (byte)(count >> 8));
    }

    public void UnmaskDma16() => Out(0xD4, 0x01);

    private void CopyToDmaBuffer(ReadOnlySpan<byte> data) {
        for (int i = 0; i < data.Length; i++) {
            Memory[(uint)(DmaBufferAddress + i)] = data[i];
        }
    }
}
