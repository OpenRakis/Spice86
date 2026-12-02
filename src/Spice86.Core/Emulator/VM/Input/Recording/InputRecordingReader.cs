namespace Spice86.Core.Emulator.VM.Input.Recording;

using Spice86.Shared.Emulator.Errors;

using System.IO;
using System.Text.Json;

internal static class InputRecordingReader {
    internal static IReadOnlyList<RecordedInputEvent> Read(string path) {
        List<RecordedInputEvent> events = [];
        int lineNumber = 0;
        foreach (string line in File.ReadLines(path)) {
            lineNumber++;
            if (!string.IsNullOrWhiteSpace(line)) {
                events.Add(Parse(path, lineNumber, line));
            }
        }
        return events;
    }

    private static RecordedInputEvent Parse(string path, int lineNumber, string line) {
        try {
            RecordedInputEvent? recorded = JsonSerializer.Deserialize<RecordedInputEvent>(line, InputEventSerialization.Options);
            if (recorded?.Event is null) {
                throw new JsonException("The line holds no event.");
            }
            return recorded;
        } catch (JsonException exception) {
            throw new UnrecoverableException($"Invalid input recording {path} at line {lineNumber}: {exception.Message}", exception);
        }
    }
}
