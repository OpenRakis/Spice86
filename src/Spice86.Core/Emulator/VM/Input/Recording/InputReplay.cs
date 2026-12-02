namespace Spice86.Core.Emulator.VM.Input.Recording;

/// <summary>
/// Holds the ordered stream of recorded input events being replayed.
/// </summary>
public sealed class InputReplay {
    private readonly IReadOnlyList<RecordedInputEvent> _events;
    private int _index;

    /// <summary>
    /// Initializes a new instance of the <see cref="InputReplay"/> class.
    /// </summary>
    public InputReplay(IReadOnlyList<RecordedInputEvent> events) {
        _events = events;
    }

    /// <summary>Gets a value indicating whether recorded events remain to be replayed.</summary>
    public bool IsReplaying => _index < _events.Count;

    /// <summary>Gets the next recorded event to be applied.</summary>
    public RecordedInputEvent Next => _events[_index];

    /// <summary>Consumes and returns the next recorded event.</summary>
    public RecordedInputEvent TakeNext() => _events[_index++];
}
