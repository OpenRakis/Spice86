namespace Spice86.Core.Emulator.VM;

using Microsoft.Extensions.Logging;

using System.Diagnostics;

/// <summary>
/// Provides functionality to handle pausing of the emulator.
/// </summary>
/// <remarks>
/// A pause is a two-phase handshake: a requester publishes one <see cref="PauseRequest"/> and
/// the execution thread acknowledges it when it reaches <see cref="WaitIfPaused"/>. When no
/// execution thread is registered (before the emulation starts, after it stops, or in tests
/// without one), the pause is acknowledged at publication time. Clearing the request (resume,
/// end of execution, disposal or timeout withdrawal) supersedes it: waiters still referencing
/// it fail instead of observing a stale state. Event transitions are not invoked under the
/// pause lock: they are enqueued in one ordered FIFO and drained by a single owner at a time,
/// so subscribers always observe Pausing before Paused before Resumed, even when callbacks
/// reenter the handler.
/// </remarks>
public class PauseHandler : IPauseHandler {
    private static readonly TimeSpan PauseAcknowledgementTimeout = TimeSpan.FromSeconds(2);

    private enum PausePhase {
        Requested,
        Published,
        Acknowledged,
        Notified
    }

    private sealed class PauseRequest {
        public volatile PausePhase Phase;
        public bool Acknowledged => Phase is PausePhase.Acknowledged or PausePhase.Notified;
        public List<Action<bool>>? Completions { get; set; }

        public void RegisterCompletion(Action<bool> completion) {
            Completions ??= [];
            if (!Completions.Contains(completion)) {
                Completions.Add(completion);
            }
        }
    }

    private readonly ILogger _loggerService;
    private readonly object _pauseLock = new();
    private readonly Queue<Action> _notifications = new();
    private volatile PauseRequest? _request;
    private bool _notifying;
    private bool _stopping;
    private bool _disposed;
    private Thread? _executionThread;

    /// <summary>
    /// Initializes a new instance of the <see cref="PauseHandler"/> class with the specified logger service.
    /// </summary>
    /// <param name="loggerService">The logger service to use for logging.</param>
    public PauseHandler(ILogger loggerService) {
        _loggerService = loggerService;
    }

    /// <inheritdoc />
    public bool IsPaused => _request?.Acknowledged == true;

    /// <inheritdoc />
    public bool IsPauseRequested => _request != null;

    /// <inheritdoc />
    public event Action? Pausing;

    /// <inheritdoc/>
    public event Action? Paused;

    /// <inheritdoc />
    public event Action? Resumed;

    /// <inheritdoc />
    public void RequestPause(string? reason = null, Action<bool>? onCompleted = null) => RequestPauseCore(reason, wait: false, onCompleted);

    /// <inheritdoc />
    public bool RequestPauseAndWait(string? reason = null) => RequestPauseCore(reason, wait: true, onCompleted: null);

    private bool RequestPauseCore(string? reason, bool wait, Action<bool>? onCompleted) {
        PauseRequest? request = null;
        bool initiated = false;
        lock (_pauseLock) {
            if (wait && Thread.CurrentThread == _executionThread) {
                throw new InvalidOperationException("The emulation thread cannot wait for its own pause request.");
            }
            if (wait && (_disposed || _stopping)) {
                throw new InvalidOperationException("Cannot pause: the pause handler is stopped or disposed.");
            }
            if (_disposed || _stopping || _request?.Acknowledged == true) {
                // Rejected, or the pause pre-dates this caller and is already effective; in
                // particular a Paused subscriber invoking this reentrantly must not wait for
                // the notification it is itself part of.
                bool acknowledged = !_disposed && !_stopping;
                if (onCompleted != null) {
                    _notifications.Enqueue(() => onCompleted(acknowledged));
                }
            } else {
                initiated = _request == null;
                request = _request ??= new PauseRequest();
                // Multiple hits of the same breakpoint in one instruction must not register
                // the same delegate twice.
                if (onCompleted != null) {
                    request.RegisterCompletion(onCompleted);
                }
                if (initiated) {
                    _notifications.Enqueue(() => Initiate(request, reason));
                }
            }
        }
        DrainNotifications();
        return wait && request != null && WaitForAcknowledgement(request, initiated);
    }

    // Runs as a queued notification, outside the pause lock.
    private void Initiate(PauseRequest request, string? reason) {
        lock (_pauseLock) {
            if (!ReferenceEquals(_request, request)) {
                return;
            }
        }
        if (_loggerService.IsEnabled(LogLevel.Information)) {
            _loggerService.LogInformation("Pause requested by thread '{Thread}': {Reason}",
                Thread.CurrentThread.Name ?? Environment.CurrentManagedThreadId.ToString(), reason);
        }
        try {
            // Pausing is invoked before the request is published, so nothing can acknowledge
            // it in the meantime.
            Pausing?.Invoke();
            lock (_pauseLock) {
                // A resume or a new request during the Pausing callback supersedes this one:
                // it must not overwrite the current request.
                if (ReferenceEquals(_request, request)) {
                    request.Phase = PausePhase.Published;
                    if (_executionThread == null) {
                        // Quiescent state: no execution thread can acknowledge, so the pause
                        // takes effect immediately and BeginExecution will wait instead.
                        AcknowledgeLocked(request);
                    }
                    Monitor.PulseAll(_pauseLock);
                }
            }
        } finally {
            lock (_pauseLock) {
                if (request.Phase == PausePhase.Requested && ReferenceEquals(_request, request)) {
                    ClearRequestLocked();
                }
            }
        }
    }

    // Must be called with _pauseLock held. The completion callbacks are captured so each is
    // invoked exactly once, before the general Paused notification.
    private void AcknowledgeLocked(PauseRequest request) {
        request.Phase = PausePhase.Acknowledged;
        QueueCompletionsLocked(request, true);
        _notifications.Enqueue(() => NotifyPaused(request));
    }

    // Must be called with _pauseLock held. Each completion is a separate notification so one
    // throwing subscriber cannot suppress the others or the transition notifications.
    private void QueueCompletionsLocked(PauseRequest request, bool acknowledged) {
        List<Action<bool>>? completions = request.Completions;
        if (completions == null) {
            return;
        }
        request.Completions = null;
        foreach (Action<bool> completion in completions) {
            _notifications.Enqueue(() => completion(acknowledged));
        }
    }

    // Runs as a queued notification, outside the pause lock.
    private void NotifyPaused(PauseRequest request) {
        try {
            Paused?.Invoke();
        } finally {
            lock (_pauseLock) {
                request.Phase = PausePhase.Notified;
                Monitor.PulseAll(_pauseLock);
            }
        }
    }

    private bool WaitForAcknowledgement(PauseRequest request, bool initiated) {
        long startTimestamp = Stopwatch.GetTimestamp();
        lock (_pauseLock) {
            while (true) {
                if (!ReferenceEquals(_request, request)) {
                    throw new InvalidOperationException("Pause wait interrupted: the pause was resumed, execution ended or the handler was disposed before acknowledgement.");
                }
                if (request.Phase == PausePhase.Notified) {
                    return initiated;
                }
                if (request.Acknowledged) {
                    // The pause is effective; only its notification is still in flight. A
                    // timeout must not withdraw an acknowledged request.
                    Monitor.Wait(_pauseLock);
                    continue;
                }
                TimeSpan remaining = PauseAcknowledgementTimeout - Stopwatch.GetElapsedTime(startTimestamp);
                if (remaining <= TimeSpan.Zero) {
                    // Withdraw our own still-pending request so the emulator is not left
                    // paused by a caller that gives up. A pre-existing request is left untouched.
                    if (initiated) {
                        ClearRequestLocked();
                    }
                    break;
                }
                Monitor.Wait(_pauseLock, remaining);
            }
        }
        DrainNotifications();
        throw new InvalidOperationException("Timed out waiting for the emulator to acknowledge the pause.");
    }

    /// <inheritdoc />
    public bool TryRunWhilePaused(Action action) {
        // Every resume needs the lock to clear the request, and the execution thread waits for that.
        lock (_pauseLock) {
            if (!IsPaused) {
                return false;
            }
            action();
            return true;
        }
    }

    /// <inheritdoc />
    public void BeginExecution() {
        lock (_pauseLock) {
            _executionThread = Thread.CurrentThread;
        }
        WaitIfPaused();
    }

    /// <inheritdoc />
    public void EndExecution() {
        lock (_pauseLock) {
            _executionThread = null;
            ClearRequestLocked();
        }
        DrainNotifications();
    }

    /// <inheritdoc />
    public void Resume() => ResumeCore(stopping: false);

    /// <inheritdoc />
    public void Stop() => ResumeCore(stopping: true);

    private void ResumeCore(bool stopping) {
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("Pause ended by thread {Thread}", Thread.CurrentThread.Name ?? Environment.CurrentManagedThreadId.ToString());
        }
        lock (_pauseLock) {
            _stopping |= stopping;
            ClearRequestLocked();
        }
        DrainNotifications();
    }

    // Must be called with _pauseLock held.
    private void ClearRequestLocked() {
        PauseRequest? cleared = _request;
        if (cleared == null) {
            return;
        }
        _request = null;
        QueueCompletionsLocked(cleared, false);
        _notifications.Enqueue(() => Resumed?.Invoke());
        Monitor.PulseAll(_pauseLock);
    }

    private void DrainNotifications() {
        lock (_pauseLock) {
            if (_notifying || _notifications.Count == 0) {
                return;
            }
            _notifying = true;
        }
        bool ownershipReleased = false;
        try {
            while (true) {
                Action notification;
                lock (_pauseLock) {
                    if (_notifications.Count == 0) {
                        _notifying = false;
                        ownershipReleased = true;
                        return;
                    }
                    notification = _notifications.Dequeue();
                }
                notification();
            }
        } finally {
            if (!ownershipReleased) {
                lock (_pauseLock) {
                    _notifying = false;
                }
                // A throwing notification must not strand the rest of the queue: waiters
                // still need the pending acknowledgement notifications to complete.
                DrainNotifications();
            }
        }
    }

    /// <inheritdoc />
    public void WaitIfPaused() {
        if (_request != null) {
            AcknowledgePauseAndWaitForResume();
        }
    }

    private void AcknowledgePauseAndWaitForResume() {
        PauseRequest? acknowledgedByMe = null;
        while (true) {
            lock (_pauseLock) {
                PauseRequest? request = _request;
                // A cleared request only releases the execution thread once its own
                // acknowledgement notification completed: it must not execute while the
                // Paused callbacks are still in flight on a draining thread.
                if (request == null && (acknowledgedByMe == null || acknowledgedByMe.Phase == PausePhase.Notified)) {
                    return;
                }
                if (request is not { Phase: PausePhase.Published } || Thread.CurrentThread != _executionThread) {
                    if (request != null && _loggerService.IsEnabled(LogLevel.Debug)) {
                        _loggerService.LogDebug("Thread {Thread} is taking a pause", Thread.CurrentThread.Name ?? Environment.CurrentManagedThreadId.ToString());
                    }
                    Monitor.Wait(_pauseLock);
                    continue;
                }
                AcknowledgeLocked(request);
                acknowledgedByMe = request;
            }
            DrainNotifications();
        }
    }

    /// <inheritdoc />
    public void Dispose() {
        lock (_pauseLock) {
            if (_disposed) {
                return;
            }
            _disposed = true;
            ClearRequestLocked();
        }
        DrainNotifications();
        GC.SuppressFinalize(this);
    }
}
