namespace Spice86.Tests.Emulator.Devices.Sound;

using FluentAssertions;

using Spice86.Audio.Common;
using Spice86.Core.Emulator.Devices.Sound.Blaster;

using System.Buffers.Binary;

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
    private const int WavHeaderBytes = 44;
    private const int GoldenSamplesPerCardFrame = 6;
    private const int PlaybackTimeoutMs = 1000;

    /// <summary>The test data is like itself at other positions, so wrong decoding also correlates well: 8-bit
    /// data with swapped nibbles reaches 0.979, and 4-bit ADPCM without its reference byte reaches 0.984.</summary>
    private const double MinimumCorrelation = 0.985;

    /// <summary>Whether the clock follows host time.</summary>
    public static TheoryData<bool> Clocks => [true, false];

    /// <summary>Each format, with its DMA command and the frames that 1024 bytes decode to, on both clocks.</summary>
    public static TheoryData<char, byte, int, bool> Formats {
        get {
            TheoryData<char, byte, int, bool> data = [];
            foreach (bool followsHostTime in new[] { true, false }) {
                data.Add('8', 0x14, 1024, followsHostTime);
                data.Add('4', 0x75, 2046, followsHostTime);
                data.Add('3', 0x77, 3069, followsHostTime);
                data.Add('2', 0x17, 4092, followsHostTime);
            }
            return data;
        }
    }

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

    /// <summary>The recordings are the audio that sb_play.com plays in DOSBox-X 2026.10.01, run as a black
    /// box. The resamplers differ, so the test compares the shape of the sound and not its samples.</summary>
    [Theory]
    [MemberData(nameof(Formats))]
    public void DecodedSamplesMatchTheRecording(char format, byte command, int minimumFrames,
        bool followsHostTime) {
        // Arrange
        using SoundStackRig rig = new(SbType.Sb16, followsHostTime);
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
        played.Should().HaveCountGreaterThanOrEqualTo(minimumFrames);
        float[] decoded = [.. played.Take(minimumFrames)];
        BestCorrelation(decoded, LoadGolden(format)).Should().BeGreaterThan(MinimumCorrelation);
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

    private static float[] LoadGolden(char format) {
        byte[] wav = File.ReadAllBytes(Path.Join(AppContext.BaseDirectory, "Resources", "Sound", "Golden",
            $"sb_play.{format}.dosbox-x.wav"));
        float[] samples = new float[(wav.Length - WavHeaderBytes) / sizeof(short)];
        for (int i = 0; i < samples.Length; i++) {
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(WavHeaderBytes + i * sizeof(short)));
        }
        return samples;
    }

    /// <summary>The highest correlation over all the positions of the sound in the recording.</summary>
    private static double BestCorrelation(float[] decoded, float[] golden) {
        double best = -1;
        for (int lag = 0; lag + decoded.Length * GoldenSamplesPerCardFrame <= golden.Length; lag++) {
            int start = lag;
            float[] candidate = [.. Enumerable.Range(0, decoded.Length)
                .Select(i => golden[start + i * GoldenSamplesPerCardFrame])];
            best = Math.Max(best, Correlation(decoded, candidate));
        }
        return best;
    }

    private static double Correlation(float[] first, float[] second) {
        double firstMean = first.Average();
        double secondMean = second.Average();
        double product = 0;
        double firstPower = 0;
        double secondPower = 0;
        for (int i = 0; i < first.Length; i++) {
            double a = first[i] - firstMean;
            double b = second[i] - secondMean;
            product += a * b;
            firstPower += a * a;
            secondPower += b * b;
        }
        return firstPower > 0 && secondPower > 0 ? product / Math.Sqrt(firstPower * secondPower) : 0;
    }
}
