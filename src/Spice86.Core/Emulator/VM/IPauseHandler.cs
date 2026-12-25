namespace Spice86.Core.Emulator.VM;

/// <summary>
/// Interface for handling pausing and resuming the emulator.
/// </summary>
public interface IPauseHandler : IDisposable {
    /// <summary>
    /// Gets a value indicating whether the emulator is currently paused and the execution
    /// thread has acknowledged the pause. When no execution thread is registered, a requested
    /// pause is acknowledged immediately.
    /// </summary>
    bool IsPaused { get; }

    /// <summary>
    /// Gets a value indicating whether a pause has been requested, even if the execution
    /// thread has not acknowledged it yet.
    /// </summary>
    bool IsPauseRequested { get; }

    /// <summary>
    /// Event triggered when a pause is requested on the emulator.
    /// This allows other parts of the application to stop their work.
    /// </summary>
    event Action? Pausing;

    /// <summary>
    /// Event triggered when a pause has taken effect.
    /// This allows other parts of the application to react to pauses,
    /// such as updating UI elements.
    /// </summary>
    event Action? Paused;

    /// <summary>
    /// Event triggered when a resume is requested on the emulator.
    /// </summary>
    event Action? Resumed;

    /// <summary>
    /// Requests to pause the emulator. Returns immediately; the pause takes effect once the
    /// execution thread reaches a pause checkpoint.
    /// </summary>
    /// <param name="reason">The reason for the pause, for logging.</param>
    /// <param name="onCompleted">
    /// Optional completion callback invoked once with <c>true</c> when the pause is acknowledged,
    /// or with <c>false</c> when the request is cancelled before acknowledgement.
    /// </param>
    void RequestPause(string? reason = null, Action<bool>? onCompleted = null);

    /// <summary>
    /// Requests to pause the emulator and waits until the execution thread acknowledges the
    /// pause, or immediately when no execution thread is running.
    /// </summary>
    /// <param name="reason">The reason for the pause, for logging.</param>
    /// <returns>
    /// <c>true</c> when this call initiated the pause; <c>false</c> when the pause was already
    /// requested.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the wait times out, is interrupted by a resume, a disposal or the end of
    /// execution, or when called from the execution thread itself.
    /// </exception>
    bool RequestPauseAndWait(string? reason = null);

    /// <summary>
    /// Runs <paramref name="action"/> when the emulator is paused, and keeps it paused until the action
    /// returns: a resume from another thread waits for it.
    /// </summary>
    /// <param name="action">A short action. It must not wait for another thread.</param>
    /// <returns><c>false</c> when the emulator is not paused. The action did not run then.</returns>
    bool TryRunWhilePaused(Action action);

    /// <summary>
    /// Registers the calling thread as the execution thread and waits before executing when a
    /// pause is already requested. Called by the emulation loop before it starts executing.
    /// </summary>
    void BeginExecution();

    /// <summary>
    /// Unregisters the execution thread, clears outstanding pauses and releases pending
    /// waiters, which fail as interrupted. Called by the emulation loop when it stops.
    /// </summary>
    void EndExecution();

    /// <summary>
    /// Requests to resume the emulator.
    /// </summary>
    void Resume();

    /// <summary>
    /// Resumes the emulator and rejects any further pause request permanently. Used when the
    /// emulation shuts down so waiters and device threads are released for good.
    /// </summary>
    void Stop();

    /// <summary>
    /// Waits if the emulator is paused.
    /// </summary>
    void WaitIfPaused();
}
