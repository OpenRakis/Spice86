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
    /// Gets or sets the date and time at <see cref="ElapsedTimeMs"/> 0, from which <see cref="CurrentDateTime"/>
    /// is calculated. <see cref="SetCurrentDateTime"/> moves it.
    /// </summary>
    DateTimeOffset StartTime { get; set; }

    /// <summary>
    /// Gets the current date and time: StartTime plus the time elapsed since the clock started. After a restore,
    /// it is the date and time of the capture plus the time elapsed since the restore.
    /// </summary>
    DateTimeOffset CurrentDateTime { get; }

    /// <summary>
    /// Checks that this clock can restore a state, and changes nothing.
    /// </summary>
    /// <param name="state">State to check.</param>
    /// <exception cref="InvalidOperationException">
    /// The state comes from a clock with another number of units per second, or only one of the clocks has jitter.
    /// </exception>
    void EnsureCanRestore(EmulatedClockState state);

    /// <summary>
    /// Sets the current date and time so that <see cref="CurrentDateTime"/> returns
    /// <paramref name="value"/> at once (within jitter), by moving <see cref="StartTime"/>.
    /// <see cref="ElapsedTimeMs"/> does not change.
    /// </summary>
    /// <param name="value">The date and time the clock reports from now on.</param>
    void SetCurrentDateTime(DateTimeOffset value);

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
}
