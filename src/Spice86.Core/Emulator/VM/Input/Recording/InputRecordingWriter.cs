namespace Spice86.Core.Emulator.VM.Input.Recording;

using System.IO;
using System.Linq;
using System.Text.Json;

/// <summary>
/// Writes recorded host input events as JSON Lines, the counterpart of <see cref="InputRecordingReader"/>.
/// </summary>
internal static class InputRecordingWriter {
    internal static void Write(string path, IReadOnlyList<RecordedInputEvent> events) {
        File.WriteAllLines(path, events.Select(e => JsonSerializer.Serialize(e, InputEventSerialization.Options)));
    }
}
