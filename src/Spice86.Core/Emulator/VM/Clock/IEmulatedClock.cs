namespace Spice86.Core.Emulator.VM.Clock;

using Spice86.Core.Emulator.Devices;
using Spice86.Shared.Interfaces;

/// <summary>
/// Represents a source of time within the emulation, abstracting away the underlying mechanism.
/// </summary>
/// <remarks>
/// Restoring a state puts back <see cref="CurrentDateTime"/> and the jitter generator. The clock stays paused or
/// running as it was.
/// </remarks>
public interface IEmulatedClock : IStatefulDevice<EmulatedClockState>, IDisposable, ITimeMultiplier {
    /// <summary>
    /// Gets the elapsed time in milliseconds since the clock started. Restoring a state does not change it.
    /// </summary>
    double ElapsedTimeMs { get; }

    /// <summary>
    /// Gets the configured start date, or the date the program last set. <see cref="CurrentDateTime"/>
    /// counts from it; <see cref="SetCurrentDateTime"/> replaces it.
    /// </summary>
    DateTimeOffset AnchorDateTime { get; }

    /// <summary>
    /// Gets the current date and time: <see cref="AnchorDateTime"/> plus the time elapsed since the anchor.
    /// After a restore, it is the date and time of the capture plus the time elapsed since the restore.
    /// </summary>
    DateTimeOffset CurrentDateTime { get; }

    /// <summary>
    /// Checks that this clock can restore a state, and changes nothing.
    /// </summary>
    /// <param name="state">State to check.</param>
    /// <exception cref="InvalidOperationException">
    /// Only one of the state and this clock has clock jitter.
    /// </exception>
    void EnsureCanRestore(EmulatedClockState state);

    /// <summary>
    /// Sets the current date and time so that <see cref="CurrentDateTime"/> returns
    /// <paramref name="value"/> at once (within jitter), by moving the anchor to it.
    /// <see cref="ElapsedTimeMs"/> does not change.
    /// </summary>
    /// <param name="value">The date and time the clock reports from now on.</param>
    void SetCurrentDateTime(DateTimeOffset value);

    /// <summary>
    /// Gets a value indicating whether emulated time advances at the speed of host time: the time source is
    /// host time and the time multiplier is 1. The value can change at run time.
    /// </summary>
    bool FollowsHostTime { get; }

    /// <summary>
    /// Gets a value indicating whether the clock is currently paused or has been disposed.
    /// Once <see cref="IDisposable.Dispose"/> is called this returns <see langword="true"/> permanently,
    /// even if <see cref="OnResume"/> is subsequently called.
    /// </summary>
    bool IsPaused { get; }

    /// <summary>
    /// Called when the emulator is paused.
    /// </summary>
    void OnPause();

    /// <summary>
    /// Called when the emulator is resumed from pause.
    /// </summary>
    void OnResume();

    /// <summary>
    /// Excludes emulator bookkeeping from host-backed time without changing the user pause state.
    /// Calls can nest and must be balanced with <see cref="EndHostWork"/>.
    /// </summary>
    void BeginHostWork();

    /// <summary>Ends the matching bookkeeping interval, resuming host-backed time only when the emulator is running.</summary>
    void EndHostWork();
}
