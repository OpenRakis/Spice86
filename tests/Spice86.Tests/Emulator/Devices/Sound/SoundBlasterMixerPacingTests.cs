namespace Spice86.Tests.Emulator.Devices.Sound;

using FluentAssertions;

using Spice86.Audio.Common;
using Spice86.Core.Emulator.Devices.Sound.Blaster;

using Xunit;

/// <summary>
/// The contract between the Sound Blaster and the mixer thread when the emulated clock
/// follows host time: the frames a pull does not find in the queue are made on the next callback, so a late
/// emulation thread does not starve the audio device, and a sleeping channel stops the callbacks.
/// </summary>
[Trait("Category", "Sound")]
public sealed class SoundBlasterMixerPacingTests {
    private const byte TimeConstantFor22222Hz = 211;
    private const int BlockBytes = 0x4000;

    [Fact]
    public void NextTickMakesTheFramesThatThePullDidNotFind() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        StartAutoInitPlayback(rig);
        rig.TakeCardFrames();

        // Act
        rig.PullMixerBlock();
        uint leftBefore = rig.DmaLeft;
        rig.Advance(1);

        // Assert: a block of 1024 frames at 48000 Hz is 475 frames at 22222 Hz (1024 * 22222 / 48000, rounded up)
        rig.Card.OutputQueue.Size.Should().BeInRange(474, 476);
        (leftBefore - rig.DmaLeft).Should().Be((uint)rig.Card.OutputQueue.Size,
            "each missing mono frame is one byte read by DMA");
    }

    [Fact]
    public void TheMissingFramesAreMadeOnlyOnce() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        StartAutoInitPlayback(rig);
        rig.TakeCardFrames();
        rig.PullMixerBlock();
        rig.Advance(1);
        uint leftAfterRefill = rig.DmaLeft;

        // Act
        rig.Advance(10);

        // Assert: 10 ms at 22222 Hz
        (leftAfterRefill - rig.DmaLeft).Should().BeInRange(221, 224);
    }

    [Fact]
    public void APullThatFindsAllItsFramesDoesNotSpeedUpDma() {
        // Arrange: 30 ms of frames, more than the 21.3 ms of a block
        using SoundStackRig rig = new(SbType.Sb16);
        StartAutoInitPlayback(rig);
        rig.TakeCardFrames();
        rig.Advance(30);

        // Act
        rig.PullMixerBlock();
        uint leftBefore = rig.DmaLeft;
        rig.Advance(10);

        // Assert
        (leftBefore - rig.DmaLeft).Should().BeInRange(221, 224);
    }

    /// <summary>After a host stall, the late events already make the missing frames. Making them twice moves
    /// DMA ahead of the clock and can fill the output queue.</summary>
    [Theory]
    [InlineData(1, 475)]
    [InlineData(10, 475)]
    [InlineData(40, 888)]
    public void LateTicksCountTowardsTheMissingFrames(int stallMs, int expectedBytes) {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        StartAutoInitPlayback(rig);
        rig.Advance(5);
        rig.TakeCardFrames();
        rig.PullMixerBlock();
        uint leftBefore = rig.DmaLeft;

        // Act: the clock moves by the whole stall before the scheduler runs
        rig.Advance(stallMs, stallMs);

        // Assert: the frames of the stall at 22222 Hz, or the 475 missing frames if that is more
        (leftBefore - rig.DmaLeft).Should().BeInRange((uint)expectedBytes - 24, (uint)expectedBytes + 24);
    }

    [Fact]
    public void PerFrameOutputRepeatsTheDirectDacSampleForTheMissingFrames() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        rig.WriteDsp(0x10, 0xC0);
        rig.Advance(1, 0.05);
        rig.TakeCardFrames();

        // Act: less than two frames of time at the DAC rate
        rig.PullMixerBlock();
        rig.Advance(0.2, 0.05);

        // Assert
        AudioFrame[] frames = rig.TakeCardFrames();
        frames.Should().HaveCountGreaterThan(100, "the frames the pull did not find are made at once");
        frames.Select(frame => frame.Left).Distinct().Should().ContainSingle();
    }

    /// <summary>The mixer thread blocks inside its pull and holds up every other channel until the frames
    /// arrive. A few ticks must release it, because a block lasts 21 ms at the normal pace.</summary>
    [Fact]
    public void AFewTicksReleaseAMixerThreadThatWaitsForABlock() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        StartAutoInitPlayback(rig);
        rig.TakeCardFrames();
        Thread mixerThread = new(() => rig.Card.DacChannel.Mix(SoundStackRig.MixerBlockFrames)) {
            IsBackground = true
        };
        bool waited;
        bool released;

        // Act
        mixerThread.Start();
        try {
            waited = SpinWait.SpinUntil(() => mixerThread.ThreadState.HasFlag(ThreadState.WaitSleepJoin),
                TimeSpan.FromSeconds(10));
            rig.Advance(5);
            released = mixerThread.Join(TimeSpan.FromSeconds(10));
        } finally {
            rig.Card.OutputQueue.Stop();
            mixerThread.Join(TimeSpan.FromSeconds(10));
        }

        // Assert
        waited.Should().BeTrue("the queue is empty, so the pull must wait");
        released.Should().BeTrue();
    }

    /// <summary>The audio clock of the host and the emulated clock never run at the same rate. A host that
    /// plays a little faster must not run out of frames. The device buffer holds two blocks. The mixer starts
    /// a pull when one block fits, and a short pull blocks until the card made the missing frames, so the
    /// delay of each pull adds up in the device buffer unless the card can catch up.</summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.005)]
    public void AFasterAudioDeviceDoesNotStarveDuringLongPlayback(double deviceSpeed) {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        StartAutoInitPlayback(rig);
        double framesPerMs = SoundStackRig.MixerRateHz / 1000.0 * deviceSpeed;
        double deviceFrames = 0;
        int missingFrames = 0;
        bool isPulling = false;
        int starvedMs = 0;

        // Act
        for (int ms = 0; ms < 20000; ms++) {
            rig.Advance(1);
            if (isPulling) {
                missingFrames -= rig.TakeCardFrames(missingFrames).Length;
            }
            if (!isPulling && deviceFrames <= SoundStackRig.MixerBlockFrames) {
                missingFrames = rig.StartMixerPull();
                isPulling = true;
            }
            if (isPulling && missingFrames == 0) {
                deviceFrames += SoundStackRig.MixerBlockFrames;
                isPulling = false;
            }
            deviceFrames -= framesPerMs;
            if (deviceFrames < 0) {
                deviceFrames = 0;
                if (ms > 100) {
                    starvedMs++;
                }
            }
        }

        // Assert
        starvedMs.Should().Be(0, "after the start, the device always has frames to play");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASleepingChannelStopsTheCallbacks(bool directDac) {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        if (directDac) {
            rig.WriteDsp(0x10, 0x80);
        } else {
            PlayShortSingleCycle(rig);
        }
        rig.Advance(50);
        rig.Scheduler.NextEventTime.Should().NotBeNull("the card makes silence until the channel sleeps");

        // Act: what the mixer does when the channel was silent for 500 ms
        rig.Card.DacChannel.Enable(false);
        rig.Advance(5);
        rig.TakeCardFrames();
        rig.Advance(100);

        // Assert
        rig.Scheduler.NextEventTime.Should().BeNull("a sleeping channel costs the emulation thread nothing");
        rig.Card.OutputQueue.Size.Should().Be(0,
            "silence made during the sleep would delay the next sound by up to two blocks");
    }

    [Fact]
    public void PlaybackWakesTheChannelAndRunsAgainAfterASleep() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        PlayShortSingleCycle(rig);
        rig.Advance(50);
        rig.Acknowledge8BitIrq();
        rig.Card.DacChannel.Enable(false);
        rig.Advance(5);

        // Act
        PlayShortSingleCycle(rig);
        double irqMs = rig.AdvanceUntilIrq(100);

        // Assert: 256 bytes at 22222 Hz
        rig.Card.DacChannel.IsEnabled.Should().BeTrue();
        irqMs.Should().BeInRange(9, 13);
    }

    [Fact]
    public void DirectDacRunsAgainAfterASleep() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        rig.WriteDsp(0x10, 0x80);
        rig.Advance(50);
        rig.Card.DacChannel.Enable(false);
        rig.Advance(5);
        rig.TakeCardFrames();

        // Act
        rig.WriteDsp(0x10, 0xC0);
        rig.Advance(5, 0.05);

        // Assert
        rig.Card.DacChannel.IsEnabled.Should().BeTrue();
        rig.TakeCardFrames().Should().NotBeEmpty();
    }

    /// <summary>A mute in the UI or a mixer sleep during playback must not stop the program's DMA.</summary>
    [Fact]
    public void DisablingTheChannelDuringDmaPlaybackDoesNotStopDma() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        StartAutoInitPlayback(rig);
        rig.Advance(50);
        uint leftBefore = rig.DmaLeft;

        // Act
        rig.Card.DacChannel.Enable(false);
        rig.Advance(100);

        // Assert: 100 ms at 22222 Hz
        (leftBefore - rig.DmaLeft).Should().BeInRange(2200, 2250);
    }

    /// <summary>A pause and resume starts the queue again. If the UI then enables the sleeping channel, a pull
    /// must not wait for frames that nothing makes, because it holds up every other channel.</summary>
    [Fact]
    public void APullDoesNotWaitWhenTheCardMakesNoFrames() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        PlayShortSingleCycle(rig);
        rig.Advance(50);
        rig.Card.DacChannel.Enable(false);
        rig.Advance(5);
        rig.Card.NotifyLockMixer();
        rig.Card.NotifyUnlockMixer();
        rig.TakeCardFrames();
        rig.Card.DacChannel.Enable(true);
        Thread mixerThread = new(() => rig.Card.DacChannel.Mix(SoundStackRig.MixerBlockFrames)) {
            IsBackground = true
        };
        bool released;

        // Act
        mixerThread.Start();
        try {
            rig.Advance(50);
            released = mixerThread.Join(TimeSpan.FromSeconds(10));
        } finally {
            rig.Card.OutputQueue.Stop();
            mixerThread.Join(TimeSpan.FromSeconds(10));
        }

        // Assert
        released.Should().BeTrue();
    }

    /// <summary>When the clock does not follow host time, the mixer's pulls and its sleep do not change what
    /// the program sees.</summary>
    [Fact]
    public void TheMixerDoesNotChangeDmaWhenTheClockDoesNotFollowHostTime() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16, followsHostTime: false);
        StartAutoInitPlayback(rig);
        rig.TakeCardFrames();
        rig.PullMixerBlock();
        rig.Card.DacChannel.Enable(false);
        uint leftBefore = rig.DmaLeft;

        // Act
        rig.Advance(10);

        // Assert: 10 ms at 22222 Hz
        (leftBefore - rig.DmaLeft).Should().BeInRange(221, 224);
    }

    [Fact]
    public void AShortageIsDroppedWhenTheClockStopsFollowingHostTime() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        StartAutoInitPlayback(rig);
        rig.TakeCardFrames();
        rig.PullMixerBlock();
        uint leftBefore = rig.DmaLeft;

        // Act
        rig.FollowsHostTime = false;
        rig.Advance(10);

        // Assert: 10 ms at 22222 Hz
        (leftBefore - rig.DmaLeft).Should().BeInRange(221, 224);
    }

    /// <summary>The UI can enable the channel while the card makes no frames. The pull then gets silence, so
    /// its frames must not be made when the program plays sound later.</summary>
    [Fact]
    public void AShortageFromAPullWithoutGenerationDoesNotSpeedUpTheNextPlayback() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        PullWithoutGeneration(rig);

        // Act
        PlayShortSingleCycle(rig);
        double irqMs = rig.AdvanceUntilIrq(100);

        // Assert: 256 bytes at 22222 Hz
        irqMs.Should().BeInRange(9, 13);
    }

    [Fact]
    public void AShortageFromAPullWithoutGenerationDoesNotSpeedUpARestoredPlayback() {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16);
        StartAutoInitPlayback(rig);
        SoundBlasterState playing = rig.Card.CaptureState();
        // Halt the transfer instead of resetting the DSP, because a reset changes the channel rate
        rig.WriteDsp(0xD0);
        PullWithoutGeneration(rig);

        // Act
        rig.Card.RestoreState(playing);
        uint leftBefore = rig.DmaLeft;
        rig.Advance(10);

        // Assert: 10 ms at 22222 Hz
        (leftBefore - rig.DmaLeft).Should().BeInRange(221, 224);
    }

    [Fact]
    public async Task AStoppedQueueDoesNotHangTheEmulationThread() {
        // Arrange: closing the audio device stops the queue while the emulation thread still runs
        Task<bool> run = Task.Run(() => {
            using SoundStackRig rig = new(SbType.Sb16);
            StartAutoInitPlayback(rig);
            rig.Card.DacChannel.Enable(true);
            rig.Card.OutputQueue.Stop();

            // Act
            rig.Advance(20);
            return true;
        });

        // Assert
        Task finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        finished.Should().BeSameAs(run, "the callbacks must return");
        (await run).Should().BeTrue();
    }

    private static void StartAutoInitPlayback(SoundStackRig rig) {
        byte[] data = new byte[BlockBytes];
        for (int i = 0; i < data.Length; i++) {
            data[i] = (byte)(i * 7);
        }
        rig.ProgramDma8(data, autoInit: true);
        rig.SetRate(TimeConstantFor22222Hz);
        rig.WriteDsp(0x48, (BlockBytes - 1) & 0xFF, (BlockBytes - 1) >> 8);
        rig.WriteDsp(0x1C);
        rig.UnmaskDma8();
    }

    private static void PullWithoutGeneration(SoundStackRig rig) {
        rig.Card.DacChannel.Enable(false);
        rig.Advance(5);
        rig.TakeCardFrames();
        rig.Card.DacChannel.Enable(true);
        rig.PullMixerBlock();
        rig.Card.DacChannel.Enable(false);
    }

    private static void PlayShortSingleCycle(SoundStackRig rig) {
        rig.ProgramDma8(new byte[256]);
        rig.SetRate(TimeConstantFor22222Hz);
        rig.WriteDsp(0x14, 0xFF, 0x00);
        rig.UnmaskDma8();
    }
}
