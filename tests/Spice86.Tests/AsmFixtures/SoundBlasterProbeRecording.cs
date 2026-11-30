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
    private static readonly int[] OutputSelectIndexes = [6, 7];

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

    /// <summary>Compares this run with both references. Two answers are compared only with DOSBox Staging,
    /// because the references differ: command E3h before the SB16, and mixer register 0Eh.</summary>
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
                    // Known wrong (https://github.com/OpenRakis/Spice86/issues/2569): the zero byte
                    // that ends the string is missing. After the fix, compare with all of stagingAnswers.
                    stagingAnswers[^1].Should().Be(0);
                    answers.Should().Equal(stagingAnswers[..^1], because);
                    break;
                case MixerSection:
                    answers.Should().Equal(stagingAnswers, because);
                    WithoutOutputSelect(answers).Should().Equal(WithoutOutputSelect(dosboxXAnswers), because);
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

    private static IEnumerable<byte> WithoutOutputSelect(byte[] answers) =>
        answers.Where((_, index) => !OutputSelectIndexes.Contains(index));
}
