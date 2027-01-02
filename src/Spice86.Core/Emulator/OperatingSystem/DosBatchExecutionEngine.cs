using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.OperatingSystem.Batch;


using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.InterruptHandlers.Mscdex;
using Spice86.Core.Emulator.OperatingSystem;
using Spice86.Core.Emulator.OperatingSystem.Enums;
using Spice86.Core.Emulator.OperatingSystem.Structures;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Shared.Interfaces;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

internal sealed partial class DosBatchExecutionEngine {
    private const string AutoExecPath = "Z:\\AUTOEXEC.BAT";

    private readonly DosFileManager _dosFileManager;
    private readonly IBatchDisplayCommandHandler _displayCommandHandler;
    private readonly IDosBatchExecutionHost _host;
    private readonly ILogger _loggerService;
    private readonly DosDriveManager _driveManager;
    private readonly IDriveStatusProvider _driveStatusProvider;
    private readonly Mscdex _mscdex;
    private readonly ISoundChannelCreator _channelCreator;
    private readonly IDriveActivityNotifier _activityNotifier;
    private readonly IEmulatedClock _emulatedClock;
    private readonly Stack<BatchFileContext> _batchFileContexts = new();
    private readonly Dictionary<string, string[]> _zDriveFiles = new(StringComparer.OrdinalIgnoreCase);
    private VirtualFileBase? _savedStandardInput;
    private VirtualFileBase? _savedStandardOutput;
    private VirtualFileBase? _savedStandardError;
    private bool _stdinRedirected;
    private bool _stdoutRedirected;
    private bool _stderrRedirected;
    private bool _echoEnabled = true;
    private byte _lastExitCode;
    private readonly DosDateTime _dosDateTime;

    private static readonly BatchCommandHandlers.IBatchCommandHandler[] KnownCommandHandlers = BatchCommandHandlers.CreateKnownCommandHandlers();

    internal DosBatchExecutionEngine(DosFileManager dosFileManager,
        DosDriveManager driveManager,
        IDriveStatusProvider driveStatusProvider,
        Mscdex mscdex,
        ISoundChannelCreator channelCreator,
        IDriveActivityNotifier activityNotifier,
        IBatchDisplayCommandHandler displayCommandHandler,
        IDosBatchExecutionHost host,
        DosDateTime dosDateTime,
        IEmulatedClock emulatedClock,
        ILogger loggerService) {
        _dosFileManager = dosFileManager;
        _driveManager = driveManager;
        _driveStatusProvider = driveStatusProvider;
        _mscdex = mscdex;
        _channelCreator = channelCreator;
        _activityNotifier = activityNotifier;
        _emulatedClock = emulatedClock;
        _displayCommandHandler = displayCommandHandler;
        _host = host;
        _dosDateTime = dosDateTime;
        _loggerService = loggerService;
    }

    internal void ConfigureHostStartupProgram(string requestedProgramDosPath, string commandTail) {
        string line = BuildCallLine(requestedProgramDosPath, commandTail);
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("BATCH: ConfigureHostStartupProgram program={Program} tail={Tail} generatedLine={Line}",
                requestedProgramDosPath, commandTail, line);
        }
        _zDriveFiles[AutoExecPath] = [line];
        SyncAutoexecBatToMemoryDrive([line]);
        _batchFileContexts.Clear();
    }

    /// <summary>
    /// True when a batch file other than the generated AUTOEXEC.BAT ran since <see cref="TryStart"/>.
    /// </summary>
    internal bool HasEnteredBatchFile { get; private set; }

    internal bool TryStart(out LaunchRequest launchRequest) {
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("BATCH: TryStart - beginning batch execution via AUTOEXEC.BAT");
        }
        _batchFileContexts.Clear();
        HasEnteredBatchFile = false;
        _lastExitCode = 0;
        return TryExecuteCommandLine($"CALL {AutoExecPath}", out launchRequest);
    }

    internal bool TryContinue(ushort lastChildReturnCode, out LaunchRequest launchRequest) {
        _lastExitCode = (byte)(lastChildReturnCode & 0x00FF);
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("BATCH: TryContinue lastChildReturnCode={ReturnCode} exitCode={ExitCode} contextDepth={Depth}",
                lastChildReturnCode, _lastExitCode, _batchFileContexts.Count);
        }
        return TryPump(out launchRequest);
    }

    internal bool ApplyRedirectionForLaunch(LaunchRequest launchRequest) {
        RestoreStandardHandlesAfterLaunch();

        if (!launchRequest.Redirection.HasAny) {
            return true;
        }

        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("BATCH: Applying redirection for launch - stdin={Stdin} stdout={Stdout}(append={AppendOut}) stderr={Stderr}(append={AppendErr})",
                launchRequest.Redirection.InputPath, launchRequest.Redirection.OutputPath,
                launchRequest.Redirection.AppendOutput, launchRequest.Redirection.ErrorPath,
                launchRequest.Redirection.AppendError);
        }
        return ApplyRedirection(launchRequest.Redirection);
    }

    internal bool PrepareInternalCommandRedirection(CommandRedirection redirection) {
        if (!redirection.HasAny) {
            return true;
        }

        RestoreStandardHandlesAfterLaunch();
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug(
                "BATCH: Applying redirection for internal command - stdin={Stdin} stdout={Stdout}(append={AppendOut}) stderr={Stderr}(append={AppendErr})",
                redirection.InputPath,
                redirection.OutputPath,
                redirection.AppendOutput,
                redirection.ErrorPath,
                redirection.AppendError);
        }

        return ApplyRedirection(redirection);
    }

    internal void CompleteInternalCommandRedirection(CommandRedirection redirection) {
        if (!redirection.HasAny) {
            return;
        }

        RestoreStandardHandlesAfterLaunch();
    }

    internal void RestoreStandardHandlesAfterLaunch() {
        RestoreStandardHandle((ushort)DosStandardHandle.Stdin, ref _stdinRedirected, ref _savedStandardInput);
        RestoreStandardHandle((ushort)DosStandardHandle.Stdout, ref _stdoutRedirected, ref _savedStandardOutput);
        RestoreStandardHandle((ushort)DosStandardHandle.Stderr, ref _stderrRedirected, ref _savedStandardError);
    }

    private void RestoreStandardHandle(ushort handle, ref bool isRedirected, ref VirtualFileBase? savedHandle) {
        if (!isRedirected) {
            return;
        }

        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("BATCH: Restoring standard handle {Handle}", handle);
        }
        CloseRedirectedStandardHandle(handle);
        _dosFileManager.OpenFiles[handle] = savedHandle;
        savedHandle = null;
        isRedirected = false;
    }

    private bool TryPump(out LaunchRequest launchRequest) {
        launchRequest = ContinueBatchExecutionLaunchRequest.Instance;

        while (_batchFileContexts.Count > 0) {
            BatchFileContext current = _batchFileContexts.Peek();
            if (!current.TryReadNextLine(out string line)) {
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("BATCH: Pump - end of batch '{BatchFile}', popping (remaining depth={Depth})",
                        current.FilePath, _batchFileContexts.Count - 1);
                }
                CleanupTemporaryFiles(current.TemporaryFilesToCleanup);
                _batchFileContexts.Pop();
                continue;
            }

            string expandedLine = ExpandBatchLine(line, current);
            if (_loggerService.IsEnabled(LogLevel.Debug)) {
                _loggerService.LogDebug("BATCH: [{BatchFile}] raw='{RawLine}' expanded='{ExpandedLine}'",
                    current.FilePath, line, expandedLine);
            }

            bool suppressedByAt = expandedLine.Length > 0 && expandedLine[0] == '@';
            bool isBlank = string.IsNullOrWhiteSpace(expandedLine);
            if (current.EchoEnabled && !suppressedByAt && !isBlank) {
                EchoBatchLine(expandedLine);
            }

            if (suppressedByAt) {
                expandedLine = expandedLine[1..];
            }

            if (IsSkippableBatchLine(expandedLine)) {
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("BATCH: [{BatchFile}] SKIP '{Line}'",
                        current.FilePath, expandedLine);
                }
                continue;
            }

            if (_loggerService.IsEnabled(LogLevel.Debug)) {
                _loggerService.LogDebug("BATCH: [{BatchFile}] EXEC '{Line}'",
                    current.FilePath, expandedLine);
            }
            if (TryExecuteCommandLine(expandedLine, out launchRequest)) {
                return true;
            }
        }

        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("BATCH: Pump - all batch contexts exhausted, execution complete");
        }
        return false;
    }

    internal bool TryExecuteCommandLine(string commandLine, out LaunchRequest launchRequest) {
        launchRequest = ContinueBatchExecutionLaunchRequest.Instance;

        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("BATCH: TryExecuteCommandLine: '{CommandLine}'", commandLine);
        }

        string[] pipelineSegments = Array.Empty<string>();
        bool hasPipe = ContainsPipeOutsideQuotes(commandLine);
        if (hasPipe && (!TrySplitPipelineSegments(commandLine, out pipelineSegments)
            || !Array.TrueForAll(pipelineSegments, IsValidPipelineSegment))) {
            return SkipInvalidLine(commandLine);
        }

        if (hasPipe && pipelineSegments.Length > 1) {
            if (_loggerService.IsEnabled(LogLevel.Debug)) {
                _loggerService.LogDebug("BATCH: Handling pipeline with {Count} segments", pipelineSegments.Length);
            }
            return TryHandlePipeline(pipelineSegments, out launchRequest);
        }

        if (!TryParseCommandLine(commandLine, out ParsedCommandLine parsedCommandLine)) {
            return SkipInvalidLine(commandLine);
        }

        string preprocessedLine = parsedCommandLine.CommandLineWithoutRedirection;
        if (!TryExtractCommandToken(preprocessedLine, out string commandToken, out string argumentPart)) {
            if (_loggerService.IsEnabled(LogLevel.Trace)) {
                _loggerService.LogTrace("BATCH: TryExtractCommandToken failed for: {Line}", preprocessedLine);
            }
            return false;
        }

        CommandExecutionContext commandExecutionContext = new(
            commandLine,
            preprocessedLine,
            argumentPart,
            commandToken,
            parsedCommandLine.Redirection);

        bool knownCommandResult = TryExecuteKnownCommand(commandExecutionContext, out bool knownCommandMatched,
            out launchRequest);
        if (knownCommandMatched) {
            if (_loggerService.IsEnabled(LogLevel.Debug)) {
                _loggerService.LogDebug("BATCH: Known command matched: '{Token}' result={Result}", commandToken, knownCommandResult);
            }
            return knownCommandResult;
        }

        string resolvedToken = ResolveCommandTokenForCurrentBatchContext(commandToken);
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("BATCH: Parsed token='{Token}' resolved='{Resolved}' args='{Args}' redirection={HasRedir}",
                commandToken, resolvedToken, argumentPart, parsedCommandLine.Redirection.HasAny);
        }

        commandExecutionContext = new(
            commandLine,
            preprocessedLine,
            argumentPart,
            resolvedToken,
            parsedCommandLine.Redirection);

        if (ResolveBatchCommandPath(commandExecutionContext.ResolvedCommandToken, out string batchCommandPath)) {
            if (_loggerService.IsEnabled(LogLevel.Debug)) {
                _loggerService.LogDebug("BATCH: Resolved as batch file: '{BatchPath}' (replacing current context)", batchCommandPath);
            }
            if (_batchFileContexts.Count > 0) {
                BatchFileContext replaced = _batchFileContexts.Pop();
                if (PushBatchFile(batchCommandPath, Array.Empty<string>())) {
                    CleanupTemporaryFiles(replaced.TemporaryFilesToCleanup);
                    return TryPump(out launchRequest);
                }

                _batchFileContexts.Push(replaced);
                return false;
            }

            if (PushBatchFile(batchCommandPath, Array.Empty<string>())) {
                return TryPump(out launchRequest);
            }

            return false;
        }

        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("BATCH: LAUNCH external program: '{Program}' args='{Args}'",
                commandExecutionContext.ResolvedCommandToken, commandExecutionContext.ArgumentPart);
        }
        launchRequest = new ProgramLaunchRequest(commandExecutionContext.ResolvedCommandToken,
            commandExecutionContext.ArgumentPart, commandExecutionContext.Redirection);
        return true;
    }

    /// <summary>
    /// Skips a line that COMMAND.COM rejects with a syntax error.
    /// </summary>
    /// <returns>False: the line launches nothing.</returns>
    private bool SkipInvalidLine(string commandLine) {
        if (_loggerService.IsEnabled(LogLevel.Warning)) {
            _loggerService.LogWarning("BATCH: Skipped a line with a syntax error: {CommandLine}", commandLine);
        }
        return false;
    }

    private bool TryExecuteKnownCommand(CommandExecutionContext commandExecutionContext,
        out bool commandMatched, out LaunchRequest launchRequest) {
        launchRequest = ContinueBatchExecutionLaunchRequest.Instance;
        for (int i = 0; i < KnownCommandHandlers.Length; i++) {
            BatchCommandHandlers.IBatchCommandHandler batchCommandHandler = KnownCommandHandlers[i];
            if (batchCommandHandler.TryExecute(this, commandExecutionContext,
                out bool commandResult, out launchRequest)) {
                commandMatched = true;
                return commandResult;
            }
        }

        commandMatched = false;
        return false;
    }

    private static bool IsSkippableBatchLine(string line) {
        string trimmed = line.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) {
            return true;
        }

        if (trimmed.StartsWith("::", StringComparison.Ordinal)) {
            return true;
        }

        if (trimmed.StartsWith(':')) {
            return true;
        }

        return string.Equals(trimmed[..Math.Min(3, trimmed.Length)], "REM", StringComparison.OrdinalIgnoreCase) &&
            (trimmed.Length == 3 || char.IsWhiteSpace(trimmed[3]));
    }

    private bool ApplyInheritedRedirection(CommandRedirection inheritedRedirection, bool launched, ref LaunchRequest launchRequest) {
        if (!launched) {
            return false;
        }

        if (!inheritedRedirection.HasAny) {
            return true;
        }

        CommandRedirection merged = MergeRedirections(launchRequest.Redirection, inheritedRedirection);
        launchRequest = launchRequest.WithRedirection(merged);
        return true;
    }

    internal static bool IsCommandToken(string resolvedCommandToken, string commandName) {
        return string.Equals(resolvedCommandToken, commandName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(resolvedCommandToken, $"{commandName}.COM", StringComparison.OrdinalIgnoreCase);
    }

    private void SyncAutoexecBatToMemoryDrive(string[] lines) {
        if (!_driveManager.TryGetMemoryDrive('Z', out MemoryDrive? zDrive)) {
            return;
        }

        // Build AUTOEXEC.BAT content from lines
        StringBuilder contentBuilder = new();
        foreach (string line in lines) {
            contentBuilder.AppendLine(line);
        }

        string content = contentBuilder.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
        byte[] bytes = Encoding.ASCII.GetBytes(content);
        zDrive.AddFile("AUTOEXEC.BAT", bytes);
    }

}
