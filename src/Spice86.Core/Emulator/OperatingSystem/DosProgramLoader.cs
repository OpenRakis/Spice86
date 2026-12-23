namespace Spice86.Core.Emulator.OperatingSystem;

using Microsoft.Extensions.Logging;

using Spice86.Core.CLI.RuntimeOptions;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.InterruptHandlers.Dos;
using Spice86.Core.Emulator.LoadableFile.Dos;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.OperatingSystem.Batch;
using Spice86.Shared.Interfaces;

using System.IO;

internal sealed class DosProgramLoader : DosFileLoader {
    private readonly ProgramLoadOptions _options;
    private readonly DosProcessManager _processManager;
    private readonly DosFileManager _fileManager;

    public DosProgramLoader(ProgramLoadOptions options, IMemory memory,
        State state, DosInt21Handler int21Handler,
        ILogger loggerService)
        : base(memory, state, loggerService) {
        _options = options;
        _processManager = int21Handler.ProcessManager;
        _fileManager = int21Handler.FileManager;
    }

    public override byte[] LoadFile(string file, string? arguments) {
        // Ensure root COMMAND.COM PSP exists before loading any programs
        _processManager.CreateRootCommandComPsp();

        // Determine C drive base path
        string? cDrive = _options.CDrive;

        if (string.IsNullOrWhiteSpace(cDrive)) {
            cDrive = Path.GetDirectoryName(file) ?? "C:\\";
        }

        string? absoluteDosPath = TryGetDosPathOnCDrive(file, cDrive);
        if (absoluteDosPath is null) {
            FailStart(file, $"it is outside of the C: drive folder {cDrive}");
            return File.ReadAllBytes(file);
        }

        string commandTail = arguments ?? string.Empty;
        _processManager.BatchExecutionEngine.ConfigureHostStartupProgram(absoluteDosPath, commandTail);

        if (_processManager.TryLoadStartupProgram(out LaunchRequest launchRequest, out string? firstFailure)) {
            string? launchedHostPath = GetHostPathForLaunchedProgram(launchRequest);
            if (!string.IsNullOrWhiteSpace(launchedHostPath) && File.Exists(launchedHostPath)) {
                return File.ReadAllBytes(launchedHostPath);
            }
        } else if (firstFailure is not null) {
            FailStart(file, $"{firstFailure} (C: drive {cDrive})");
        } else if (_processManager.BatchExecutionEngine.HasEnteredBatchFile) {
            _state.IsRunning = false;
        } else {
            FailStart(file, $"its command line could not be run: {absoluteDosPath} {commandTail}");
        }

        return File.ReadAllBytes(file);
    }

    private void FailStart(string file, string reason) {
        StartError = $"Cannot start {file}: {reason}";
        if (_loggerService.IsEnabled(LogLevel.Error)) {
            _loggerService.LogError("{StartError}", StartError);
        }
        _state.IsRunning = false;
    }

    /// <summary>
    /// Maps the host path of the startup program to its DOS path on C:. Both paths are made absolute first,
    /// because the C: drive folder can be given relative to the working directory while the program path is
    /// absolute. Returns <c>null</c> for a program outside the C: drive folder, which DOS cannot reach.
    /// </summary>
    private static string? TryGetDosPathOnCDrive(string file, string cDrive) {
        string pathInCDrive = Path.GetRelativePath(Path.GetFullPath(cDrive), Path.GetFullPath(file));
        if (IsOutsideOfFolder(pathInCDrive)) {
            return null;
        }
        return $"C:{Path.DirectorySeparatorChar}{pathInCDrive}";
    }

    private static bool IsOutsideOfFolder(string relativePath) {
        return Path.IsPathRooted(relativePath)
            || relativePath == ".."
            || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private string? GetHostPathForLaunchedProgram(LaunchRequest launchRequest) {
        if (launchRequest is BootLaunchRequest) {
            return null;
        }

        if (launchRequest is not ProgramLaunchRequest programLaunchRequest) {
            return null;
        }
        return _fileManager.GetFullHostExecutablePathFromDos(programLaunchRequest.ProgramName);
    }
}
