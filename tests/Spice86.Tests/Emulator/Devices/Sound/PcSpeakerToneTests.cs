namespace Spice86.Tests.Emulator.Devices.Sound;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Audio.Filters;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.ExternalInput;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.Devices.Timer;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Core.Emulator.VM.DeviceScheduler;

using Xunit;

/// <summary>
/// The PC speaker as a DOS program plays it: timer 2 makes a square wave (ports 43h and 42h), and bits 0 and 1
/// of port 61h connect it to the speaker. The samples are the speaker's own, before the mixer's filters.
/// </summary>
[Trait("Category", "Sound")]
public sealed class PcSpeakerToneTests : IDisposable {
    private const double PitFrequencyHz = 1193182;

    private readonly IEmulatedClock _clock = Substitute.For<IEmulatedClock>();
    private readonly IOPortDispatcher _ports;
    private readonly DeviceScheduler _scheduler;
    private readonly PauseHandler _pauseHandler;
    private readonly SoftwareMixer _mixer;
    private readonly PcSpeaker _speaker;
    private double _nowMs;

    public PcSpeakerToneTests() {
        ILogger logger = Substitute.For<ILogger>();
        State state = new(CpuModel.INTEL_80386);
        _clock.ElapsedTimeMs.Returns(_ => _nowMs);
        _ports = new IOPortDispatcher(new AddressReadWriteBreakpoints(), state, logger, false);
        _scheduler = new DeviceScheduler(_clock, logger, "speaker test");
        _pauseHandler = new PauseHandler(logger);
        _mixer = new SoftwareMixer(AudioEngine.Dummy, _pauseHandler);
        DualPic pic = new(_ports, state, logger, false);
        _speaker = new PcSpeaker(_mixer, state, _ports, logger, _scheduler, _clock, false);
        PitTimer pit = new(_ports, state, pic, _speaker, _scheduler, _clock, logger, false);
        _speaker.AttachPitControl(pit);
        // Only the test takes samples: the lock keeps the mixer thread away and stops the queue
        _mixer.LockMixerThread();
        _speaker.OutputQueue.Start();
    }

    public void Dispose() {
        _mixer.UnlockMixerThread();
        _speaker.Dispose();
        _mixer.Dispose();
        _pauseHandler.Dispose();
    }

    [Theory]
    [InlineData(2712)]
    [InlineData(1193)]
    [InlineData(596)]
    public void TheToneHasTheFrequencyOfTimer2(int divisor) {
        // Arrange
        StartTone(divisor);
        Play(50);

        // Act
        List<float> samples = Play(500);

        // Assert
        double seconds = samples.Count / (double)_speaker.Channel.SampleRate;
        seconds.Should().BeApproximately(0.5, 0.01);
        double expectedHz = PitFrequencyHz / divisor;
        (CountRisingEdges(samples) / seconds).Should().BeApproximately(expectedHz, expectedHz * 0.02);
    }

    [Fact]
    public void ClearingPort61hBitsStopsTheTone() {
        // Arrange
        StartTone(1193);
        Play(100);

        // Act
        _ports.WriteByte(0x61, (byte)(_ports.ReadByte(0x61) & 0xFC));
        Play(100);
        List<float> samples = Play(100);

        // Assert
        CountRisingEdges(samples).Should().BeLessThanOrEqualTo(1, "the level only settles, and 100 ms of the tone has 100 edges");
    }

    private void StartTone(int divisor) {
        _ports.WriteByte(0x43, 0xB6);
        _ports.WriteByte(0x42, (byte)(divisor & 0xFF));
        _ports.WriteByte(0x42, (byte)(divisor >> 8));
        _ports.WriteByte(0x61, (byte)(_ports.ReadByte(0x61) | 0x03));
    }

    private List<float> Play(int milliseconds) {
        List<float> samples = [];
        for (int i = 0; i < milliseconds; i++) {
            _nowMs++;
            _scheduler.ProcessEvents();
            float[] made = new float[_speaker.OutputQueue.Size];
            if (made.Length > 0) {
                _speaker.OutputQueue.BulkDequeue(made, made.Length);
                samples.AddRange(made);
            }
        }
        return samples;
    }

    /// <summary>Counts the rises from the lower quarter to the upper quarter of the sample range, so that
    /// ripples near an edge do not count.</summary>
    private static int CountRisingEdges(List<float> samples) {
        if (samples.Count == 0) {
            return 0;
        }
        float min = samples.Min();
        float range = samples.Max() - min;
        if (range < 1) {
            return 0;
        }
        bool isLow = false;
        int edges = 0;
        foreach (float sample in samples) {
            if (sample < min + range / 4) {
                isLow = true;
            } else if (isLow && sample > min + range * 3 / 4) {
                isLow = false;
                edges++;
            }
        }
        return edges;
    }
}
