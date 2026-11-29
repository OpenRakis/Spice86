namespace Spice86.Core.Emulator.VM.Clock;

/// <summary>
///     Date and time of the emulated clock, as captured from <see cref="IEmulatedClock" />.
/// </summary>
/// <param name="DateTime">The clock's date and time at the capture, without jitter.</param>
/// <param name="JitterState">
///     State of the clock's jitter generator, or <see langword="null" /> when the clock has no jitter.
/// </param>
public readonly record struct EmulatedClockState(
    DateTimeOffset DateTime,
    ulong? JitterState);
