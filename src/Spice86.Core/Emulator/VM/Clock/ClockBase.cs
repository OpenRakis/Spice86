namespace Spice86.Core.Emulator.VM.Clock;

/// <summary>
/// Base class for emulated clock implementations, handling pause, resume, and dispose state.
/// </summary>
public abstract class ClockBase : IEmulatedClock {
    private volatile bool _isPaused;
    private volatile bool _isDisposed;
    private DateTimeOffset _startTime;
    private long _unitsAtStartTime;

    private sealed record ClockState(TimeSpan DateOffset);

    private readonly System.Threading.Lock _stateLock = new();
    private ClockState _state = new(TimeSpan.Zero);

    /// <summary>The jitter source for this clock instance.</summary>
    private protected readonly ClockJitter _jitter;

    /// <summary>
    /// Initialises the clock with the given jitter source and start time.
    /// </summary>
    private protected ClockBase(ClockJitter jitter, DateTimeOffset startTime) {
        _jitter = jitter;
        StartTime = startTime;
    }

    /// <inheritdoc/>
    public abstract double ElapsedTimeMs { get; }

    /// <inheritdoc/>
    public DateTimeOffset StartTime {
        get => _startTime;
        set {
            _startTime = value;
            _unitsAtStartTime = 0;
        }
    }

    /// <inheritdoc/>
    public DateTimeOffset CurrentDateTime =>
        StartTime + Volatile.Read(ref _state).DateOffset + TimeSpan.FromMilliseconds(ElapsedTimeMs);

    /// <summary>
    /// Gets the whole number of units counted by the time source <see cref="ElapsedTimeMs"/> is computed from.
    /// </summary>
    private protected abstract long Units { get; }

    private protected abstract long UnitsPerSecond { get; }

    /// <summary>
    /// Converts clock units to milliseconds and adds the next jitter offset.
    /// </summary>
    private protected double ToJitteredMs(long units, long unitsPerSecond) =>
        (double)units * 1000 / unitsPerSecond + _jitter.Advance();

    /// <inheritdoc/>
    public void SetCurrentDateTime(DateTimeOffset value) {
        lock (_stateLock) {
            TimeSpan dateOffset = value - StartTime - TimeSpan.FromMilliseconds(ElapsedTimeMs);
            Volatile.Write(ref _state, new ClockState(dateOffset));
        }
    }

    /// <inheritdoc/>
    public bool IsPaused => _isPaused || _isDisposed;

    /// <inheritdoc/>
    public void OnPause() {
        _isPaused = true;
        OnPauseCore();
    }

    /// <inheritdoc/>
    public void OnResume() {
        if (!_isDisposed) {
            _isPaused = false;
            OnResumeCore();
        }
    }

    /// <inheritdoc/>
    public void Dispose() {
        _isDisposed = true;
        OnDisposeCore();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public EmulatedClockState CaptureState() =>
        new(StartTime, Units - _unitsAtStartTime, UnitsPerSecond, _jitter.CaptureState());

    /// <inheritdoc/>
    public void EnsureCanRestore(EmulatedClockState state) {
        if (state.UnitsPerSecond != UnitsPerSecond) {
            throw new InvalidOperationException($"The state was captured from a clock with {state.UnitsPerSecond} "
                + $"units per second and this clock has {UnitsPerSecond}.");
        }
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
        StartTime = state.StartTime;
        _unitsAtStartTime = Units - state.ElapsedUnits;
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
