namespace Spice86.Tests.AsmFixtures;

using FluentAssertions;

using System.Buffers.Binary;

/// <summary>
/// The recordings under Resources/Sound/Golden of the audio that sb_play.com plays in DOSBox-X 2026.10.01,
/// run as a black box. The resamplers differ, so a playback is compared with the shape of the sound and not
/// with its samples.
/// </summary>
internal static class SoundBlasterPlaybackRecording {
    private const int WavHeaderBytes = 44;
    private const int GoldenSamplesPerCardFrame = 6;

    /// <summary>The test data is like itself at other positions, so wrong decoding also correlates well: 8-bit
    /// data with swapped nibbles reaches 0.979, and 4-bit ADPCM without its reference byte reaches 0.984.</summary>
    private const double MinimumCorrelation = 0.985;

    /// <summary>The frames that the 1024 bytes of sb_play.com decode to, by format character.</summary>
    public static IReadOnlyDictionary<char, int> FramesByFormat { get; } = new Dictionary<char, int> {
        ['8'] = 1024, ['4'] = 2046, ['3'] = 3069, ['2'] = 4092
    };

    /// <summary>Checks that the frames of one block, at the card's rate of 8000 Hz, sound like the recording
    /// of the same format.</summary>
    /// <param name="played">The left channel of the frames, from the first frame of the block.</param>
    /// <param name="format">The format character that sb_play.com takes on its command line.</param>
    public static void ShouldMatch(IReadOnlyList<float> played, char format) {
        int frames = FramesByFormat[format];
        played.Should().HaveCountGreaterThanOrEqualTo(frames);
        float[] decoded = [.. played.Take(frames)];
        BestCorrelation(decoded, LoadGolden(format)).Should().BeGreaterThan(MinimumCorrelation);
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
