namespace Spice86.Core.Emulator.VM.Input.Recording;

using System.Linq;

/// <summary>
/// Collects the host input events applied during a reproducible run, for the dump to write.
/// </summary>
public sealed class InputRecording {
    private readonly List<RecordedInputEvent> _events = [];
    private readonly Lock _lock = new();

    /// <summary>
    /// Creates a recording; a disabled one ignores every event and is not dumped.
    /// </summary>
    public InputRecording(bool isEnabled) {
        IsEnabled = isEnabled;
    }

    /// <summary>
    /// Whether events are collected and dumped (set by --ReproducibleRun).
    /// </summary>
    public bool IsEnabled { get; }

    /// <summary>
    /// Adds an applied event; does nothing when the recording is disabled.
    /// </summary>
    public void Add(RecordedInputEvent recordedEvent) {
        if (!IsEnabled) {
            return;
        }
        lock (_lock) {
            _events.Add(recordedEvent);
        }
    }

    /// <summary>
    /// Copy of the events recorded so far, safe to take while emulation runs.
    /// </summary>
    public IReadOnlyList<RecordedInputEvent> Snapshot() {
        lock (_lock) {
            return _events.ToList();
        }
    }
}
