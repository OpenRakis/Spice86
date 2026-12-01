namespace Spice86.Tests.Emulator.Devices.Sound;

using FluentAssertions;

using Spice86.Audio.Common;
using Spice86.Core.Emulator.Devices.Sound.Blaster;
using Spice86.Tests.AsmFixtures;

using Xunit;

/// <summary>
/// Sound Blaster playback through its ports, as the Sound Blaster Series Hardware Programming Guide
/// describes it: DMA progress, interrupts and their acknowledgement, and the samples that the card makes.
/// The card has one code path for a clock that follows host time and one for other clocks, so each test
/// runs on both, and a program must see the same behaviour on both.
/// </summary>
[Trait("Category", "Sound")]
public sealed class SoundBlasterPlaybackTests {
    private const byte TimeConstantFor10000Hz = 156;
    private const byte TimeConstantFor8000Hz = 131;
    private const byte TimeConstantFor22222Hz = 211;
    private const byte InterruptStatusRegister = 0x82;
    private const byte Irq8BitStatus = 0x01;
    private const byte Irq16BitStatus = 0x02;
    private const int PlaybackTimeoutMs = 1000;

    /// <summary>Whether the clock follows host time.</summary>
    public static TheoryData<bool> Clocks => [true, false];

    /// <summary>Each format of sb_play.com, with its DMA command.</summary>
    public static TheoryData<char, byte> Formats => new() {
        { '8', 0x14 }, { '4', 0x75 }, { '3', 0x77 }, { '2', 0x17 }
    };

    [Theory]
    [MemberData(nameof(Clocks))]
    public void SingleCycleRaisesOneIrqAtTheEndOfTheBlock(bool followsHostTime) {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16, followsHostTime);
        rig.ProgramDma8(new byte[1000]);
        rig.SetRate(TimeConstantFor10000Hz);

        // Act: 1000 bytes at 10000 Hz
        rig.WriteDsp(0x14, 0xE7, 0x03);
        rig.UnmaskDma8();
        double irqMs = rig.AdvanceUntilIrq(200);
        byte status = rig.ReadMixer(InterruptStatusRegister);
        rig.Acknowledge8BitIrq();
        rig.Advance(200);

        // Assert
        irqMs.Should().BeInRange(98, 103);
        (status & (Irq8BitStatus | Irq16BitStatus)).Should().Be(Irq8BitStatus);
        (rig.ReadMixer(InterruptStatusRegister) & Irq8BitStatus).Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(Clocks))]
    public void AutoInitRaisesAnIrqForEachBlockUntilItIsExited(bool followsHostTime) {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16, followsHostTime);
        rig.ProgramDma8(new byte[1000], autoInit: true);
        rig.SetRate(TimeConstantFor10000Hz);
        rig.WriteDsp(0x48, 0xF3, 0x01);

        // Act: blocks of 500 bytes at 10000 Hz
        rig.WriteDsp(0x1C);
        rig.UnmaskDma8();
        int irqsWhilePlaying = CountIrqs(rig, 500);
        rig.WriteDsp(0xDA);
        int irqsAfterExit = CountIrqs(rig, 500);

        // Assert
        irqsWhilePlaying.Should().BeInRange(9, 10);
        irqsAfterExit.Should().Be(1, "the block in progress still ends with an IRQ");
    }

    [Theory]
    [MemberData(nameof(Clocks))]
    public void HaltStopsDmaAndContinueResumesIt(bool followsHostTime) {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16, followsHostTime);
        rig.ProgramDma8(new byte[4000]);
        rig.SetRate(TimeConstantFor10000Hz);
        rig.WriteDsp(0x14, 0x9F, 0x0F);
        rig.UnmaskDma8();
        rig.Advance(50);

        // Act
        rig.WriteDsp(0xD0);
        uint leftAtHalt = rig.DmaLeft;
        rig.Advance(100);
        uint leftAfterWait = rig.DmaLeft;
        rig.WriteDsp(0xD4);
        rig.Advance(50);

        // Assert: 50 ms at 10000 Hz
        leftAfterWait.Should().Be(leftAtHalt);
        (leftAtHalt - rig.DmaLeft).Should().BeInRange(480, 520);
    }

    [Theory]
    [MemberData(nameof(Clocks))]
    public void SixteenBitPlaybackHasItsOwnIrqStatusAndAcknowledgement(bool followsHostTime) {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16, followsHostTime);
        rig.ProgramDma16(new short[1000]);

        // Act: 1000 signed mono samples at 10000 Hz
        rig.WriteDsp(0x41, 0x27, 0x10, 0xB0, 0x10, 0xE7, 0x03);
        rig.UnmaskDma16();
        double irqMs = rig.AdvanceUntilIrq(200);
        byte status = rig.ReadMixer(InterruptStatusRegister);
        rig.Acknowledge8BitIrq();
        byte statusAfter8BitAcknowledge = rig.ReadMixer(InterruptStatusRegister);
        rig.Acknowledge16BitIrq();

        // Assert
        irqMs.Should().BeInRange(98, 103);
        (status & (Irq8BitStatus | Irq16BitStatus)).Should().Be(Irq16BitStatus);
        (statusAfter8BitAcknowledge & Irq16BitStatus).Should().Be(Irq16BitStatus);
        (rig.ReadMixer(InterruptStatusRegister) & Irq16BitStatus).Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(Clocks))]
    public void SilenceRaisesItsIrqAfterItsDuration(bool followsHostTime) {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16, followsHostTime);
        rig.SetRate(TimeConstantFor10000Hz);

        // Act: 500 samples of silence at 10000 Hz
        rig.WriteDsp(0x80, 0xF3, 0x01);
        double irqMs = rig.AdvanceUntilIrq(200);

        // Assert
        irqMs.Should().BeInRange(49, 52);
    }

    /// <summary>The sb_play scenarios of the ASM catalogue check the same playback on a clock that does not
    /// follow host time. The catalogue cannot run on a clock that follows host time, so this test does the
    /// program's work through the ports on that clock.</summary>
    [Theory]
    [MemberData(nameof(Formats))]
    public void DecodedSamplesMatchTheRecordingOnTheHostTimeClock(char format, byte command) {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16, followsHostTime: true);
        rig.EnableSpeaker();
        rig.Advance(200);
        rig.TakeCardFrames();
        rig.ProgramDma8(CreateTestData());
        rig.SetRate(TimeConstantFor8000Hz);
        List<float> played = [];

        // Act
        rig.WriteDsp(command, 0xFF, 0x03);
        rig.UnmaskDma8();
        for (int ms = 0; ms < PlaybackTimeoutMs && !rig.IrqRequested; ms++) {
            rig.Advance(1);
            played.AddRange(rig.TakeCardFrames().Select(frame => frame.Left));
        }

        // Assert
        SoundBlasterPlaybackRecording.ShouldMatch(played, format);
    }

    /// <summary>Known wrong behaviour. When a pull finds too few frames, the sound must fade out slowly
    /// from its last level to avoid a click, so the end of the block must still be loud. Today the missing
    /// frames are zeros. When this is fixed, expect more than half of the level before the gap.</summary>
    [Theory]
    [MemberData(nameof(Clocks))]
    [Trait("KnownBug", "#2570")]
    public void AShortPullDropsToSilenceAtOnce(bool followsHostTime) {
        // Arrange: a constant level, which fades by a small step per frame
        using SoundStackRig rig = new(SbType.Sb16, followsHostTime);
        rig.WriteDsp(0x10, 0xFF);
        rig.Advance(20, 0.05);
        rig.TakeCardFrames(rig.Card.OutputQueue.Size - 100);

        // Act
        AudioFrame[] block = rig.PullMixerBlock();

        // Assert
        float loudest = block.Max(frame => Math.Abs(frame.Left));
        loudest.Should().BeGreaterThan(1000);
        Math.Abs(block[^1].Left).Should().BeLessThan(loudest / 100);
    }

    /// <summary>Known wrong behaviour. Reading 22Fh must also withdraw the request from the PIC, as reading
    /// 22Eh does for the 8-bit IRQ. Today the request stays. When this is fixed, expect no request.</summary>
    [Theory]
    [MemberData(nameof(Clocks))]
    [Trait("KnownBug", "#2574")]
    public void The16BitAcknowledgementLeavesTheRequestInThePic(bool followsHostTime) {
        // Arrange: 1000 signed mono samples at 10000 Hz
        using SoundStackRig rig = new(SbType.Sb16, followsHostTime);
        rig.ProgramDma16(new short[1000]);
        rig.WriteDsp(0x41, 0x27, 0x10, 0xB0, 0x10, 0xE7, 0x03);
        rig.UnmaskDma16();
        rig.AdvanceUntilIrq(200);

        // Act
        rig.Acknowledge16BitIrq();

        // Assert
        (rig.ReadMixer(InterruptStatusRegister) & Irq16BitStatus).Should().Be(0);
        rig.IrqRequested.Should().BeTrue();
    }

    /// <summary>Known wrong behaviour. A restored playback must read DMA at the captured rate (22222 Hz, so
    /// about 2222 bytes in 100 ms). Today it keeps the rate that the DSP reset set (22050 Hz). When this is
    /// fixed, expect 2220 to 2224 bytes.</summary>
    [Theory]
    [MemberData(nameof(Clocks))]
    [Trait("KnownBug", "#2573")]
    public void ARestoredPlaybackKeepsTheRateFromBeforeTheRestore(bool followsHostTime) {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16, followsHostTime);
        rig.ProgramDma8(new byte[0x4000], autoInit: true);
        rig.SetRate(TimeConstantFor22222Hz);
        rig.WriteDsp(0x48, 0xFF, 0x3F, 0x1C);
        rig.UnmaskDma8();
        SoundBlasterState playing = rig.Card.CaptureState();
        rig.ResetDsp();

        // Act
        rig.Card.RestoreState(playing);
        uint leftBefore = rig.DmaLeft;
        rig.Advance(100);

        // Assert
        (leftBefore - rig.DmaLeft).Should().BeInRange(2203, 2207);
    }

    private static int CountIrqs(SoundStackRig rig, int milliseconds) {
        int irqs = 0;
        for (int i = 0; i < milliseconds; i++) {
            rig.Advance(1);
            if ((rig.ReadMixer(InterruptStatusRegister) & Irq8BitStatus) != 0) {
                irqs++;
                rig.Acknowledge8BitIrq();
            }
        }
        return irqs;
    }

    /// <summary>The same data as sb_play.asm: each low byte of a 16-bit LFSR, four times.</summary>
    private static byte[] CreateTestData() {
        byte[] data = new byte[1024];
        int lfsr = 0xACE1;
        for (int i = 0; i < data.Length; i += 4) {
            data.AsSpan(i, 4).Fill((byte)(lfsr & 0xFF));
            bool feedback = (lfsr & 1) != 0;
            lfsr >>= 1;
            if (feedback) {
                lfsr ^= 0xB400;
            }
        }
        return data;
    }
}
