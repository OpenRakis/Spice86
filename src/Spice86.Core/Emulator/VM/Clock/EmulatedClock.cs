namespace Spice86.Core.Emulator.VM.Clock;

using Microsoft.Extensions.Logging;

using System.Diagnostics;

/// <summary>
/// A real-time clock based on the system's Stopwatch, independent of CPU cycles for its progression.
/// </summary>
public class EmulatedClock : ClockBase {
    private readonly Stopwatch _stopwatch = new();

    public EmulatedClock(int? jitterSeed, DateTimeOffset startTime, ILogger logger)
        : base(ClockJitter.Create(jitterSeed), startTime, logger) {
        _stopwatch.Start();
    }

    /// <inheritdoc/>
    protected override double RawMs => _stopwatch.Elapsed.TotalMilliseconds;

    /// <inheritdoc/>
    private protected override long Units => _stopwatch.Elapsed.Ticks;

    /// <inheritdoc/>
    private protected override long UnitsPerSecond => TimeSpan.TicksPerSecond;

    /// <inheritdoc/>
    protected override void OnPauseCore() => _stopwatch.Stop();

    /// <inheritdoc/>
    protected override void OnResumeCore() => _stopwatch.Start();

    /// <inheritdoc/>
    protected override void OnDisposeCore() => _stopwatch.Stop();
}
