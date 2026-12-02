namespace Spice86.Core.Emulator.VM.Clock;

/// <summary>
/// Base class for clock jitter sources.
/// The dotnet JIT can devirtualize calls to sealed subclasses, making the no-op path branch-free at runtime.
/// Use <see cref="Create"/> to obtain the appropriate instance.
/// </summary>
internal abstract class ClockJitter {
    /// <summary>
    /// Returns a <see cref="NoOpClockJitter"/> when <paramref name="seed"/> is <c>null</c>,
    /// or a deterministic <see cref="RandomClockJitter"/> otherwise.
    /// </summary>
    internal static ClockJitter Create(int? seed) =>
        seed.HasValue ? new RandomClockJitter(seed.Value) : new NoOpClockJitter();

    /// <summary>Returns the jitter offset in milliseconds for an emulated time without jitter.</summary>
    internal abstract double OffsetMs(double elapsedMs);

    /// <summary>Jitter implementation that always returns zero; used when no seed is configured.</summary>
    private sealed class NoOpClockJitter : ClockJitter {
        internal override double OffsetMs(double elapsedMs) => 0.0;
    }

    /// <summary>
    /// Jitter implementation that returns a bounded, continuous offset in [<c>0</c>, <c>MaxJitterMs</c>)
    /// as a pure function of the emulated time and the seed.
    /// </summary>
    private sealed class RandomClockJitter : ClockJitter {
        private const double MaxJitterMs = 0.01;
        private const double PeriodMs = 1.0;
        private const ulong GoldenRatio64 = 0x9E3779B97F4A7C15UL;
        private const double High53BitsToDoubleFactor = 1.0 / (1UL << 53);

        private readonly ulong _seed;

        internal RandomClockJitter(int seed) {
            ulong s = (uint)seed;
            _seed = s ^ (s << 32) ^ GoldenRatio64;
        }

        internal override double OffsetMs(double elapsedMs) {
            double periods = elapsedMs / PeriodMs;
            double index = Math.Floor(periods);
            long period = (long)index;
            double start = UnitValue(period);
            double end = UnitValue(period + 1);
            return MaxJitterMs * (start + (end - start) * (periods - index));
        }

        /// <summary>A value in [0, 1) that depends only on the seed and the period (splitmix64 finalizer).</summary>
        private double UnitValue(long period) {
            ulong z = _seed + (ulong)period * GoldenRatio64;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (z >> 11) * High53BitsToDoubleFactor;
        }
    }
}
