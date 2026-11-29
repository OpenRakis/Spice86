namespace Spice86.Core.Emulator.VM.Clock;

using Spice86.Core.Emulator.Devices;

/// <summary>
/// Represents a source of time within the emulation, abstracting away the underlying mechanism.
/// </summary>
/// <remarks>
/// <see cref="IStatefulDevice{TState}.RestoreState"/> puts back <see cref="CurrentDateTime"/> and the jitter
/// generator. It does not change <see cref="ElapsedTimeMs"/>, which the device scheduler and the devices measure
/// their times with, so no scheduled event moves. The clock stays paused or running as it was, and goes on from
/// the restored date at its usual speed. A clock refuses a state captured from a clock with another number of
/// units per second, or from one with jitter when it has none and the opposite: it throws
/// <see cref="InvalidOperationException"/> and changes nothing.
/// </remarks>
public interface IEmulatedClock : IStatefulDevice<EmulatedClockState>, IDisposable {
    /// <summary>
    /// Gets the elapsed time in milliseconds since the clock started. Restoring a state does not change it.
    /// </summary>
    double ElapsedTimeMs { get; }

    /// <summary>
    /// Gets or sets the start time for the emulated clock.
    /// This represents the initial date/time from which CurrentDateTime is calculated.
    /// </summary>
    DateTimeOffset StartTime { get; set; }

    /// <summary>
    /// Gets the current date and time: StartTime plus the time elapsed since the clock started. After a restore,
    /// it is the date and time of the capture plus the time elapsed since the restore.
    /// </summary>
    DateTimeOffset CurrentDateTime { get; }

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
