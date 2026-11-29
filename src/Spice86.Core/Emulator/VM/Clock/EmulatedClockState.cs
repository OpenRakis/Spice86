namespace Spice86.Core.Emulator.VM.Clock;

/// <summary>
///     Date and time of the emulated clock, as captured from <see cref="IEmulatedClock" />.
///     The date is kept as an anchor plus the emulated time elapsed since the anchor instead of one start
///     time because a date set by the program must stay comparable between two runs that reach the set
///     after different numbers of cycles: save states of interpreted and generated runs of the same
///     program are compared field by field. One start time would mix the set date with the elapsed time
///     at the set, which differs between the two runs and makes every captured date incomparable.
/// </summary>
/// <param name="AnchorDateTime">The configured start date, or the date the program last set.</param>
/// <param name="ElapsedSinceAnchorMs">Emulated milliseconds from the anchor to the capture, without jitter.</param>
/// <param name="JitterState">
///     State of the clock's jitter generator, or <see langword="null" /> when the clock has no jitter.
/// </param>
public readonly record struct EmulatedClockState(
    DateTimeOffset AnchorDateTime,
    double ElapsedSinceAnchorMs,
    ulong? JitterState);
