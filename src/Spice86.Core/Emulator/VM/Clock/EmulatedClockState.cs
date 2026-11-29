namespace Spice86.Core.Emulator.VM.Clock;

/// <summary>
///     Date and time of the emulated clock, as captured from <see cref="IEmulatedClock" />.
/// </summary>
/// <param name="StartTime">Date and time the units are added to.</param>
/// <param name="ElapsedUnits">Clock units from <paramref name="StartTime" /> to the capture.</param>
/// <param name="UnitsPerSecond">
///     Number of clock units in a second: the cycles per second of a <see cref="CyclesClock" />, or
///     <see cref="TimeSpan.TicksPerSecond" /> for an <see cref="EmulatedClock" />.
/// </param>
/// <param name="JitterState">
///     State of the clock's jitter generator, or <see langword="null" /> when the clock has no jitter.
/// </param>
public readonly record struct EmulatedClockState(
    DateTimeOffset StartTime,
    long ElapsedUnits,
    long UnitsPerSecond,
    ulong? JitterState);
