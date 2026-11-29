namespace Spice86.Core.Emulator.VM.Clock;

using Microsoft.Extensions.Logging;

using Spice86.Core.Emulator.CPU;

/// <summary>
/// A clock based on CPU cycle count, advancing in proportion to a configured cycles-per-second rate.
/// </summary>
public class CyclesClock : ClockBase {
    private readonly State _cpuState;

    public CyclesClock(State cpuState, long cyclesPerSecond, int? jitterSeed, DateTimeOffset startTime, ILogger logger)
        : base(ClockJitter.Create(jitterSeed), startTime, logger) {
        _cpuState = cpuState;
        CyclesPerSecond = cyclesPerSecond;
    }

    /// <summary>Gets or sets the number of CPU cycles per second used to calculate elapsed time.</summary>
    public long CyclesPerSecond { get; set; }

    /// <inheritdoc/>
    protected override double RawMs => (double)_cpuState.Cycles * 1000 / CyclesPerSecond;

    /// <inheritdoc/>
    private protected override long Units => _cpuState.Cycles;

    /// <inheritdoc/>
    private protected override long UnitsPerSecond => CyclesPerSecond;
}
