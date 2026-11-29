namespace Spice86.Core.Emulator.VM.Clock;

using Microsoft.Extensions.Logging;

/// <summary>
/// Base class for emulated clock implementations, handling pause, resume, and dispose state.
/// </summary>
public abstract class ClockBase : IEmulatedClock {
    private volatile bool _isPaused;
    private volatile bool _isDisposed;
    private long _unitsAtStartTime;

    /// <summary>
    /// The clock parameters, replaced as a whole on each change so that a reader on another thread never
    /// sees a mix of old and new values. <c>ElapsedTimeMs = BaseMs + (RawMs - BaseRaw) * Multiplier</c>
    /// and <c>CurrentDateTime = StartTime + ElapsedTimeMs</c>.
    /// </summary>
    /// <param name="BaseMs">Emulated milliseconds already elapsed when <see cref="Multiplier"/> last changed.</param>
    /// <param name="BaseRaw">Value of <see cref="RawMs"/> when <see cref="Multiplier"/> last changed.</param>
    /// <param name="Multiplier">Emulated milliseconds per raw millisecond; 0 stops emulated time.</param>
    /// <param name="StartTime">Date and time at <see cref="ElapsedTimeMs"/> 0; a date or time set by the program moves it.</param>
    private sealed record ClockState(double BaseMs, double BaseRaw, double Multiplier, DateTimeOffset StartTime);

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
        _state = new(0, 0, 1, startTime);
        _logger = logger;
    }

    /// <summary>
    /// The raw time source in milliseconds, before the multiplier is applied: the stopwatch for
    /// <see cref="EmulatedClock"/>, the CPU cycle count for <see cref="CyclesClock"/>.
    /// </summary>
    protected abstract double RawMs { get; }

    /// <inheritdoc/>
    public double ElapsedTimeMs => ElapsedTimeMsWithJitter(Volatile.Read(ref _state));

    private double ElapsedTimeMsWithJitter(ClockState state) {
        double value = ComputeMs(state);
        // A frozen clock reports a constant time, without jitter.
        return state.Multiplier != 0 ? value + _jitter.Advance() : value;
    }

    private double ComputeMs(ClockState state) => state.BaseMs + (RawMs - state.BaseRaw) * state.Multiplier;

    /// <inheritdoc/>
    public DateTimeOffset StartTime {
        get => Volatile.Read(ref _state).StartTime;
        set {
            lock (_stateLock) {
                Volatile.Write(ref _state, Volatile.Read(ref _state) with { StartTime = value });
            }
        }
    }

    /// <inheritdoc/>
    public DateTimeOffset CurrentDateTime {
        get {
            ClockState state = Volatile.Read(ref _state);
            return state.StartTime + TimeSpan.FromMilliseconds(ElapsedTimeMsWithJitter(state));
        }
    }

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
            ClockState state = Volatile.Read(ref _state);
            DateTimeOffset startTime = value - TimeSpan.FromMilliseconds(ComputeMs(state));
            Volatile.Write(ref _state, state with { StartTime = startTime });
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
            Volatile.Write(ref _state, new ClockState(baseMs, raw, value, state.StartTime));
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
