namespace Spice86.Tests.AsmFixtures;

using FluentAssertions;

/// <summary>
/// The answers that sb_probe.com recorded, by section. The references under Resources/Sound/Golden are the
/// RESULT.BIN files that the same binary wrote in DOSBox-X 2026.10.01 and DOSBox Staging 0.83.1, which
/// were run only as black boxes to validate the outcome.
/// </summary>
internal sealed class SoundBlasterProbeRecording {
    private const byte CopyrightSection = 0x02;
    private const byte MixerSection = 0x04;
    private const byte PlaybackTicksSection = 0x06;
    private const string SbPro1 = "sbpro1";
    private const string SbPro2 = "sbpro2";
    private const string Sb16 = "sb16";
    private const byte StereoBit = 0x02;
    private const byte FilterOffBit = 0x20;
    private const int StereoWriteIndex = 6;
    private const int FilterOffWriteIndex = 7;

    private readonly SortedDictionary<byte, byte[]> _sections;

    private SoundBlasterProbeRecording(SortedDictionary<byte, byte[]> sections) {
        _sections = sections;
    }

    public static SoundBlasterProbeRecording Load(string path) {
        byte[] data = File.ReadAllBytes(path);
        SortedDictionary<byte, byte[]> sections = new();
        int position = 0;
        while (position < data.Length) {
            byte section = data[position];
            int length = data[position + 1];
            sections.Add(section, data[(position + 2)..(position + 2 + length)]);
            position += 2 + length;
        }
        return new SoundBlasterProbeRecording(sections);
    }

    /// <summary>Compares this run with both references. No reference decides where they differ: the Creative
    /// hardware programming guide does (mixer register 0Eh of the Sound Blaster Pro), and what it does not
    /// describe is not compared (register 0Eh of the SB16, and command E3h before the SB16).</summary>
    /// <param name="card">Name of the card in the reference file names.</param>
    public void ShouldMatchReferences(string card) {
        SoundBlasterProbeRecording staging = LoadReference(card, "dosbox-staging");
        SoundBlasterProbeRecording dosboxX = LoadReference(card, "dosbox-x");
        _sections.Keys.Should().Equal(staging._sections.Keys);
        foreach ((byte section, byte[] answers) in _sections) {
            string because = $"section {section:X2} is what the same program records on {card}";
            byte[] stagingAnswers = staging._sections[section];
            byte[] dosboxXAnswers = dosboxX._sections[section];
            switch (section) {
                case CopyrightSection:
                    if (card == Sb16) {
                        // Known wrong (https://github.com/OpenRakis/Spice86/issues/2569): the zero byte that
                        // ends the string is missing. After the fix, compare with all of the bytes.
                        dosboxXAnswers.Should().Equal(stagingAnswers);
                        stagingAnswers[^1].Should().Be(0);
                        answers.Should().Equal(stagingAnswers[..^1], because);
                    }
                    break;
                case MixerSection:
                    WithoutOutputSelect(answers).Should().Equal(WithoutOutputSelect(stagingAnswers), because);
                    WithoutOutputSelect(answers).Should().Equal(WithoutOutputSelect(dosboxXAnswers), because);
                    if (card is SbPro1 or SbPro2) {
                        CheckOutputSelect(card, answers);
                    } else if (card != Sb16) {
                        answers.Should().Equal(stagingAnswers, because);
                        answers.Should().Equal(dosboxXAnswers, because);
                    }
                    break;
                case PlaybackTicksSection:
                    ((int)answers[0]).Should().BeInRange(stagingAnswers[0] - 1, stagingAnswers[0] + 1, because);
                    ((int)answers[0]).Should().BeInRange(dosboxXAnswers[0] - 1, dosboxXAnswers[0] + 1, because);
                    break;
                default:
                    answers.Should().Equal(stagingAnswers, because);
                    answers.Should().Equal(dosboxXAnswers, because);
                    break;
            }
        }
    }

    private static SoundBlasterProbeRecording LoadReference(string card, string emulator) => Load(
        Path.Join(AppContext.BaseDirectory, "Resources", "Sound", "Golden", $"sb_probe.{card}.{emulator}.bin"));

    /// <summary>Register 0Eh of the CT1345: the program wrote the stereo bit, then the filter off bit. The
    /// other bits are reserved, and the guide says to mask them out.</summary>
    private static void CheckOutputSelect(string card, byte[] answers) {
        const byte definedBits = StereoBit | FilterOffBit;
        (answers[StereoWriteIndex] & definedBits).Should().Be(StereoBit);
        // Known wrong (https://github.com/OpenRakis/Spice86/issues/2572): the Sound Blaster Pro 1 loses the filter
        // off bit. After the fix, expect FilterOffBit for both cards.
        int expected = card == SbPro1 ? 0 : FilterOffBit;
        (answers[FilterOffWriteIndex] & definedBits).Should().Be(expected);
    }

    private static IEnumerable<byte> WithoutOutputSelect(byte[] answers) =>
        answers.Where((_, index) => index is not (StereoWriteIndex or FilterOffWriteIndex));
}
