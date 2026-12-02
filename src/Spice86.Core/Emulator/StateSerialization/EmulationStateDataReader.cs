namespace Spice86.Core.Emulator.StateSerialization;

using Microsoft.Extensions.Logging;

using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.StateSerialization.CfgReload;
using Spice86.Core.Emulator.VM.Input.Recording;
using Spice86.Shared.Emulator.VM.Breakpoint.Serializable;

using System.Text.Json;

/// <summary>
/// A class that provides methods for reading recorded data from files.
/// </summary>
public class EmulationStateDataReader : EmulationStateDataIoHandler {
    /// <summary>
    /// Initializes a new instance of the <see cref="EmulationStateDataReader"/> class.
    /// </summary>
    /// <param name="emulatorStateSerializationFolder">Where to read the data from.</param>
    /// <param name="loggerService">The logger service implementation.</param>
    public EmulationStateDataReader(EmulatorStateSerializationFolder emulatorStateSerializationFolder, ILogger loggerService) : base(emulatorStateSerializationFolder, loggerService) {
    }

    /// <summary>
    /// Reads the execution flow recorder data from a file or creates a new one if the file does not exist.
    /// </summary>
    /// <returns>The execution data  read from the file, or a new instance if the file does not exist.</returns>
    public ExecutionAddresses ReadExecutionDataFromFileOrCreate() {
        return new ExecutionAddressesExporter(LoggerService)
             .ReadFromFileOrCreate(ExecutionFlowFile);
    }

    /// <summary>
    /// Reads the Ghidra symbols data from a file or creates a new one if the file does not exist.
    /// </summary>
    /// <returns>A list of function information, read from the file or a new instance if the file does not exist.</returns>
    public IEnumerable<FunctionInformation> ReadGhidraSymbolsFromFileOrCreate() {
        return new GhidraSymbolsExporter(LoggerService).ReadFromFileOrCreate(SymbolsFile);
    }

    /// <summary>Reads the recorded input events to replay, or none when no replay file is given.</summary>
    internal IReadOnlyList<RecordedInputEvent> ReadInputRecordingOrEmpty(string? path) {
        return path is null ? [] : InputRecordingReader.Read(path);
    }

    public SerializableUserBreakpointCollection ReadBreakpointsFromFileOrCreate() {
        if (!File.Exists(BreakpointsFile) || new FileInfo(BreakpointsFile).Length == 0) {
            return new();
        }

        string jsonString = File.ReadAllText(BreakpointsFile);

        if (string.IsNullOrWhiteSpace(jsonString)) {
            return new();
        }

        SerializableUserBreakpointCollection? res = JsonSerializer.Deserialize<SerializableUserBreakpointCollection>(jsonString);

        if (res == null) {
            return new();
        }

        if (LoggerService.IsEnabled(LogLevel.Information)) {
            LoggerService.LogInformation("Loaded {Count} breakpoints", res.Breakpoints.Count);
        }

        return res;
    }

    /// <summary>
    /// Reads the machine-oriented CFG reload dump from a file, or returns <c>null</c> if the file does
    /// not exist or is empty.
    /// </summary>
    internal CfgReloadDump? ReadCfgReloadFromFileOrNull() {
        if (!File.Exists(CfgReloadFile) || new FileInfo(CfgReloadFile).Length == 0) {
            return null;
        }

        string jsonString = File.ReadAllText(CfgReloadFile);
        if (string.IsNullOrWhiteSpace(jsonString)) {
            return null;
        }

        CfgReloadDump? dump = JsonSerializer.Deserialize<CfgReloadDump>(jsonString, CfgReloadSerialization.Options);
        if (dump != null && LoggerService.IsEnabled(LogLevel.Information)) {
            LoggerService.LogInformation("Loaded CFG reload dump with {Count} nodes", dump.Nodes.Length);
        }

        return dump;
    }
}
