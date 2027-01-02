namespace Spice86.Core.Emulator.Devices.CdRom;

using Spice86.Core.Emulator.VM.Clock;

/// <summary>
/// An audio playback whose position is computed from the emulated clock: playback advances at the Red
/// Book rate of 75 sectors per second of emulated time, so a program reads the same position at the same
/// emulated time on every run, whatever the host audio thread does.
/// </summary>
public sealed class CdAudioPlayback {
    /// <summary>The Red Book audio rate: exactly 75 sectors per second of emulated time.</summary>
    public const int SectorsPerSecond = 75;

    // The emulated time of an exact sector boundary is rarely a whole number of milliseconds
    // (75 sectors per second), and double arithmetic can land a hair below one. Without the
    // epsilon, a run can drop one sector at a boundary depending on the anchor history.
    private const double SectorFractionEpsilon = 1e-9;

    private readonly IEmulatedClock _clock;
    private double _anchorElapsedMs;
    private int _anchorLba;
    private int _frozenLba;
    private CdAudioStatus _status = CdAudioStatus.Stopped;

    /// <summary>Gets the logical block address where playback started.</summary>
    public int StartLba { get; }

    /// <summary>Gets the logical block address where playback ends (exclusive).</summary>
    public int EndLba { get; }

    /// <summary>Gets the current read position as a logical block address.</summary>
    public int CurrentLba {
        get {
            if (_status != CdAudioStatus.Playing) {
                return _frozenLba;
            }
            double elapsedMs = _clock.ElapsedTimeMsWithoutJitter - _anchorElapsedMs;
            if (elapsedMs <= 0) {
                return _anchorLba;
            }
            return Math.Clamp(_anchorLba + (int)(elapsedMs * SectorsPerSecond / 1000 + SectorFractionEpsilon),
                StartLba, EndLba);
        }
    }

    /// <summary>Gets the playback status; a playing session reports <see cref="CdAudioStatus.Stopped"/> once the emulated time reached its end.</summary>
    public CdAudioStatus Status {
        get {
            if (_status == CdAudioStatus.Playing && CurrentLba >= EndLba) {
                return CdAudioStatus.Stopped;
            }
            return _status;
        }
    }

    /// <summary>Initialises a new <see cref="CdAudioPlayback"/> for the given LBA range.</summary>
    /// <param name="clock">The emulated clock the position is computed from.</param>
    /// <param name="startLba">The logical block address where playback begins.</param>
    /// <param name="endLba">The logical block address where playback ends (exclusive).</param>
    public CdAudioPlayback(IEmulatedClock clock, int startLba, int endLba) {
        _clock = clock;
        StartLba = startLba;
        // A guest can pass a sector count that overflows an int, so the end may arrive below the
        // start. An inverted range becomes an empty session instead of a throwing clamp.
        EndLba = endLba < startLba ? startLba : endLba;
        _anchorLba = startLba;
        _frozenLba = startLba;
        _anchorElapsedMs = clock.ElapsedTimeMsWithoutJitter;
    }

    /// <summary>Starts the session at <see cref="StartLba"/>; emulated time moves the position from now on.</summary>
    internal void Begin() {
        _anchorLba = StartLba;
        _frozenLba = StartLba;
        _anchorElapsedMs = _clock.ElapsedTimeMsWithoutJitter;
        _status = CdAudioStatus.Playing;
    }

    /// <summary>Freezes the position where the derived position is now and marks the session paused.</summary>
    internal void Pause() {
        _frozenLba = CurrentLba;
        _status = CdAudioStatus.Paused;
    }

    /// <summary>Restarts the position from the paused one; emulated time moves it from now on.</summary>
    internal void Resume() {
        _anchorLba = _frozenLba;
        _anchorElapsedMs = _clock.ElapsedTimeMsWithoutJitter;
        _status = CdAudioStatus.Playing;
    }

    /// <summary>Freezes the position where the derived position is now and marks the session stopped.</summary>
    internal void Stop() {
        _frozenLba = CurrentLba;
        _status = CdAudioStatus.Stopped;
    }

    /// <summary>Rebuilds the session from a captured state; a playing session goes on from the captured position.</summary>
    internal void RestoreFrom(CdAudioPlaybackState state) {
        _anchorLba = state.CurrentLba;
        _frozenLba = state.CurrentLba;
        _anchorElapsedMs = _clock.ElapsedTimeMsWithoutJitter;
        _status = state.Status;
    }
}
