namespace Spice86.Core.Emulator.OperatingSystem;

using Microsoft.Extensions.Logging;

using Spice86.Core.CLI.RuntimeOptions;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.InterruptHandlers.Dos;
using Spice86.Core.Emulator.LoadableFile.Dos;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.ReaderWriter;
using Spice86.Core.Emulator.OperatingSystem.Batch;
using Spice86.Core.Emulator.OperatingSystem.Enums;
using Spice86.Core.Emulator.OperatingSystem.Structures;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Interfaces;

using System.IO;

internal class DosProgramLoader : DosFileLoader {
    private readonly ProgramLoadOptions _options;
    protected readonly DosProcessManager _processManager;
    protected readonly DosFileManager _fileManager;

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

        DosExecParameterBlock paramBlock = new(new ByteArrayReaderWriter(new byte[DosExecParameterBlock.Size]), 0);
        if (_processManager.BatchExecutionEngine.TryStart(out LaunchRequest launchRequest)) {
            if (!_processManager.BatchExecutionEngine.ApplyRedirectionForLaunch(launchRequest)) {
                FailStart(file, $"a redirection of {DescribeLaunch(launchRequest)} could not be applied");
                return File.ReadAllBytes(file);
            }

            DosExecResult result = LoadLaunchRequest(launchRequest, paramBlock);

            if (!result.Success) {
                _processManager.BatchExecutionEngine.RestoreStandardHandlesAfterLaunch();
                FailStart(file, $"loading {DescribeLaunch(launchRequest)} failed with DOS error {result.ErrorCode} (C: drive {cDrive})");
                return File.ReadAllBytes(file);
            }

            string? launchedHostPath = GetHostPathForLaunchedProgram(launchRequest);
            if (!string.IsNullOrWhiteSpace(launchedHostPath) && File.Exists(launchedHostPath)) {
                return File.ReadAllBytes(launchedHostPath);
            }
        } else if (CanEndWhileLoading) {
            _state.IsRunning = false;
        } else {
            FailStart(file, $"its command line could not be run: {absoluteDosPath} {commandTail}");
        }

        return File.ReadAllBytes(file);
    }

    /// <summary>
    /// True when the program can finish while it loads, because the DOS batch engine runs internal commands itself.
    /// </summary>
    protected virtual bool CanEndWhileLoading => false;

    private static string DescribeLaunch(LaunchRequest launchRequest) {
        // A batch file starts another program than the one the user selected.
        return launchRequest switch {
            ProgramLaunchRequest program => $"{program.ProgramName} {program.CommandTail}".TrimEnd(),
            BootLaunchRequest boot => $"the boot sector of drive {boot.DriveLetter}",
            _ => "an internal program"
        };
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

    protected virtual DosExecResult LoadLaunchRequest(LaunchRequest launchRequest,
        DosExecParameterBlock paramBlock) {
        if (launchRequest is BootLaunchRequest bootLaunchRequest) {
            return _processManager.LoadInitialBootProgram(bootLaunchRequest.DriveLetter);
        }

        if (launchRequest is not ProgramLaunchRequest programLaunchRequest) {
            return DosExecResult.Fail(DosErrorCode.InvalidDrive);
        }

        // Root batch context: the pump resumes execution after the child terminates, so its return address is unused.
        return _processManager.LoadInitialProgram(programLaunchRequest.ProgramName, paramBlock,
            programLaunchRequest.CommandTail, paramBlock.EnvironmentSegment, SegmentedAddress.ZERO);
    }

    protected virtual string? GetHostPathForLaunchedProgram(LaunchRequest launchRequest) {
        if (launchRequest is BootLaunchRequest) {
            return null;
        }

        if (launchRequest is not ProgramLaunchRequest programLaunchRequest) {
            return null;
        }
        return _fileManager.GetFullHostExecutablePathFromDos(programLaunchRequest.ProgramName);
    }
}
