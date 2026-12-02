namespace Spice86.Core.Emulator.VM.Clock;

using Microsoft.Extensions.Logging;

/// <summary>
/// Base class for emulated clock implementations, handling pause, resume, and dispose state.
/// </summary>
public abstract class ClockBase : IEmulatedClock {
    private const double MultiplierRoundingTolerance = 1e-9;

    private volatile bool _isPaused;
    private volatile bool _isDisposed;
    private int _hostWorkDepth;

    /// <summary>
    /// The clock parameters, replaced as a whole on each change so that a reader on another thread never
    /// sees a mix of old and new values. <c>ElapsedTimeMs = BaseMs + (RawMs - BaseRaw) * Multiplier</c>
    /// and <c>CurrentDateTime = AnchorDateTime + (ElapsedTimeMs - AnchorMs)</c>.
    /// The date is kept as an anchor plus the emulated time elapsed since the anchor instead of one start
    /// time because a date set by the program must stay comparable between two runs that reach the set
    /// after different numbers of cycles: save states of interpreted and generated runs of the same
    /// program are compared field by field. One start time would mix the set date with the elapsed time
    /// at the set, which differs between the two runs and makes every captured date incomparable.
    /// </summary>
    /// <param name="BaseMs">Emulated milliseconds already elapsed when <see cref="Multiplier"/> last changed.</param>
    /// <param name="BaseRaw">Value of <see cref="RawMs"/> when <see cref="Multiplier"/> last changed.</param>
    /// <param name="Multiplier">Emulated milliseconds per raw millisecond; 0 stops emulated time.</param>
    /// <param name="AnchorDateTime">The configured start date, or the date the program last set.</param>
    /// <param name="AnchorMs">Emulated milliseconds, without jitter, when <see cref="AnchorDateTime"/> was set; 0 at construction.</param>
    private sealed record ClockState(double BaseMs, double BaseRaw, double Multiplier, DateTimeOffset AnchorDateTime, double AnchorMs);

    private readonly System.Threading.Lock _stateLock = new();
    private ClockState _state;

    private readonly ILogger _logger;

    /// <summary>The jitter source for this clock instance.</summary>
    private protected readonly ClockJitter _jitter;

    /// <summary>
    /// Initialises the clock with the given jitter source, start time and logger.
    /// </summary>
    private protected ClockBase(ClockJitter jitter, DateTimeOffset startTime, ILogger logger) {
        _jitter = jitter;
        _state = new(0, 0, 1, startTime, 0);
        _logger = logger;
    }

    /// <summary>
    /// The raw time source in milliseconds, before the multiplier is applied: the stopwatch for
    /// <see cref="EmulatedClock"/>, the CPU cycle count for <see cref="CyclesClock"/>.
    /// </summary>
    protected abstract double RawMs { get; }

    /// <summary>
    /// Whether <see cref="RawMs"/> is host time.
    /// </summary>
    protected virtual bool RawMsIsHostTime => false;

    /// <inheritdoc/>
    public bool FollowsHostTime =>
        RawMsIsHostTime && Math.Abs(Volatile.Read(ref _state).Multiplier - 1) <= MultiplierRoundingTolerance;

    /// <inheritdoc/>
    public double ElapsedTimeMs => ElapsedTimeMsWithJitter(Volatile.Read(ref _state));

    private double ElapsedTimeMsWithJitter(ClockState state) {
        double value = ComputeMs(state);
        // A frozen clock reports a constant time, without jitter.
        return state.Multiplier > 0 ? value + _jitter.Advance() : value;
    }

    private double ComputeMs(ClockState state) => state.BaseMs + (RawMs - state.BaseRaw) * state.Multiplier;

    /// <inheritdoc/>
    public DateTimeOffset AnchorDateTime => Volatile.Read(ref _state).AnchorDateTime;

    /// <inheritdoc/>
    public DateTimeOffset CurrentDateTime {
        get {
            ClockState state = Volatile.Read(ref _state);
            double elapsedSinceAnchorMs = ElapsedTimeMsWithJitter(state) - state.AnchorMs;
            // Round to the nearest tick, do not truncate: double rounding noise in the anchor arithmetic
            // must not move a date that lands exactly on a tick down by one tick. A date about halfway
            // between two ticks can still differ by one tick after a restore, which is accepted.
            return state.AnchorDateTime + TimeSpan.FromTicks((long)Math.Round(elapsedSinceAnchorMs * TimeSpan.TicksPerMillisecond));
        }
    }

    /// <inheritdoc/>
    public void SetCurrentDateTime(DateTimeOffset value) {
        lock (_stateLock) {
            ClockState state = Volatile.Read(ref _state);
            Volatile.Write(ref _state, state with { AnchorDateTime = value, AnchorMs = ComputeMs(state) });
        }
    }

    /// <inheritdoc/>
    public void SetTimeMultiplier(double value) {
        if (value < 0 || double.IsNaN(value) || double.IsInfinity(value)) {
            _logger.LogWarning("Requested time multiplier {Multiplier} is invalid; keeping the current value.", value);
            return;
        }

        lock (_stateLock) {
            ClockState state = Volatile.Read(ref _state);
            // Fold the time elapsed so far into the base, without jitter, so the time does not
            // jump when the multiplier changes.
            double raw = RawMs;
            double baseMs = state.BaseMs + (raw - state.BaseRaw) * state.Multiplier;
            Volatile.Write(ref _state, state with { BaseMs = baseMs, BaseRaw = raw, Multiplier = value });
        }
    }

    /// <inheritdoc/>
    public bool IsPaused => _isPaused || _isDisposed;

    /// <inheritdoc/>
    public void OnPause() {
        lock (_stateLock) {
            _isPaused = true;
            OnPauseCore();
        }
    }

    /// <inheritdoc/>
    public void OnResume() {
        lock (_stateLock) {
            if (!_isDisposed) {
                _isPaused = false;
                if (_hostWorkDepth == 0) {
                    OnResumeCore();
                }
            }
        }
    }

    /// <inheritdoc/>
    public void BeginHostWork() {
        if (!RawMsIsHostTime) {
            return;
        }
        lock (_stateLock) {
            if (_hostWorkDepth++ == 0) {
                OnPauseCore();
            }
        }
    }

    /// <inheritdoc/>
    public void EndHostWork() {
        if (!RawMsIsHostTime) {
            return;
        }
        lock (_stateLock) {
            if (_hostWorkDepth == 0) {
                throw new InvalidOperationException("No host bookkeeping interval is active.");
            }
            if (--_hostWorkDepth == 0 && !IsPaused) {
                OnResumeCore();
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose() {
        lock (_stateLock) {
            _isDisposed = true;
            OnDisposeCore();
        }
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public EmulatedClockState CaptureState() {
        ClockState state = Volatile.Read(ref _state);
        return new(state.AnchorDateTime, ComputeMs(state) - state.AnchorMs, _jitter.CaptureState());
    }

    /// <inheritdoc/>
    public void EnsureCanRestore(EmulatedClockState state) {
        if (state.JitterState.HasValue != _jitter.CaptureState().HasValue) {
            throw new InvalidOperationException("Only one of the state and this clock has clock jitter.");
        }
    }

    /// <inheritdoc/>
    public void RestoreState(EmulatedClockState state) {
        EnsureCanRestore(state);
        if (state.JitterState is { } jitterState) {
            _jitter.RestoreState(jitterState);
        }
        lock (_stateLock) {
            ClockState current = Volatile.Read(ref _state);
            Volatile.Write(ref _state, current with {
                AnchorDateTime = state.AnchorDateTime,
                AnchorMs = ComputeMs(current) - state.ElapsedSinceAnchorMs
            });
        }
    }

    /// <summary>
    /// Called by <see cref="OnPause"/> after the paused state is set. Override to perform additional pause logic.
    /// </summary>
    protected virtual void OnPauseCore() { }

    /// <summary>
    /// Called by <see cref="OnResume"/> after the paused state is cleared. Override to perform additional resume logic.
    /// </summary>
    protected virtual void OnResumeCore() { }

    /// <summary>
    /// Called by <see cref="Dispose"/> before finalization is suppressed. Override to release additional resources.
    /// </summary>
    protected virtual void OnDisposeCore() { }
}
