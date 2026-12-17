using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.Gdb;


using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.VM.Breakpoint;
using Spice86.Shared.Interfaces;
using Spice86.Shared.Utils;

using System.Net.Sockets;

/// <summary>
/// Handles GDB commands related to breakpoints and stepping through instructions.
/// </summary>
public class GdbCommandBreakpointHandler : IDisposable {
    private readonly ILogger _loggerService;
    private readonly GdbIo _gdbIo;
    private volatile bool _resumeEmulatorOnCommandEnd = true;
    private volatile bool _disposed;
    private readonly EmulatorBreakpointsManager _emulatorBreakpointsManager;
    private readonly InputEventHub _inputEventHub;
    private readonly IPauseHandler _pauseHandler;
    private readonly CPU.State _state;
    private readonly IMemory _memory;
    private readonly GdbBreakpointCommandParser _commandParser;
    private readonly Dictionary<(int Type, long Address, int Kind), AddressBreakPoint> _installed = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="GdbCommandBreakpointHandler"/> class.
    /// </summary>
    /// <param name="pauseHandler">The class responsible for pausing/resuming emulation via GDB commands.</param>
    /// <param name="gdbIo">The GDB I/O handler.</param>
    /// <param name="loggerService">The logger service implementation.</param>
    /// <param name="emulatorBreakpointsManager">The class that stores emulation breakpoints.</param>
    /// <param name="state">The CPU state for expression evaluation.</param>
    /// <param name="memory">The memory interface for expression evaluation.</param>
    /// <param name="inputEventHub">The queue used to run cleanup on the emulation thread.</param>
    public GdbCommandBreakpointHandler(
        EmulatorBreakpointsManager emulatorBreakpointsManager,
        IPauseHandler pauseHandler, GdbIo gdbIo, ILogger loggerService,
        CPU.State state, IMemory memory, InputEventHub inputEventHub) {
        _loggerService = loggerService;
        _emulatorBreakpointsManager = emulatorBreakpointsManager;
        _pauseHandler = pauseHandler;
        _pauseHandler.Paused += OnPauseFromEmulator;
        _gdbIo = gdbIo;
        _state = state;
        _memory = memory;
        _inputEventHub = inputEventHub;

        // Create condition compiler
        BreakpointConditionCompiler? conditionCompiler = new BreakpointConditionCompiler(state, memory);

        _commandParser = new GdbBreakpointCommandParser(loggerService, conditionCompiler);

        // An immediate completion of a pause that was already acknowledged has no matching
        // Paused notification: the flag is re-armed when the pause ends instead.
        _pauseHandler.Resumed += OnResumeFromEmulator;
    }

    /// <summary>
    /// Handles a pause coming event from the emulator UI, so GDB client can inspect the state of the emulator again.
    /// </summary>
    private void OnPauseFromEmulator() {
        // Owned by the ordered notification drain: the per-request completion already sent
        // the stop reply for this pause. A fast continue command between that reply and this
        // notification must neither duplicate it nor reset the command-end flag.
        if (_breakpointStopNotified) {
            _breakpointStopNotified = false;
            return;
        }
        if (!_resumeEmulatorOnCommandEnd) {
            return;
        }
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("Notification of emulator pause from the UI to the GDB client.");
        }
        _resumeEmulatorOnCommandEnd = false;
        SendStopNotification(acknowledged: true);
    }

    private void OnResumeFromEmulator() => _breakpointStopNotified = false;

    private bool _breakpointStopNotified;

    private void CompleteBreakpoint(bool acknowledged) {
        _breakpointStopNotified = acknowledged;
        SendStopNotification(acknowledged);
    }

    private void SendStopNotification(bool acknowledged) {
        if (_disposed || !_gdbIo.IsClientConnected()) {
            return;
        }
        try {
            _gdbIo.SendResponse(_gdbIo.GenerateResponse(acknowledged ? "S05" : "E01"));
        } catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException { InnerException: SocketException }) {
            if (_loggerService.IsEnabled(LogLevel.Error)) {
                _loggerService.LogError(e, "Failed to send GDB stop notification");
            }
        }
    }

    /// <summary>
    /// Adds a breakpoint to the _machineBreakpoints.
    /// </summary>
    /// <param name="commandContent">The breakpoint command string.</param>
    /// <returns>A response string to send back to GDB.</returns>
    public string AddBreakpoint(string commandContent) {
        GdbBreakpointCommand? command = _commandParser.Parse(commandContent);
        if (command is null || _commandParser.CreateBreakPoint(command, OnBreakPointReached) is not AddressBreakPoint breakpoint) {
            return _gdbIo.GenerateResponse("");
        }

        (int Type, long Address, int Kind) key = (command.Type, breakpoint.Address, command.Kind);
        if (_installed.TryGetValue(key, out AddressBreakPoint? previous)) {
            if (previous.ConditionExpression == breakpoint.ConditionExpression) {
                return _gdbIo.GenerateResponse("OK");
            }
            Retire(previous);
        }

        _installed[key] = breakpoint;
        _emulatorBreakpointsManager.ToggleBreakPoint(breakpoint, on: true);
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("Breakpoint added!\n{@BreakPoint}", breakpoint);
        }
        return _gdbIo.GenerateResponse("OK");
    }

    /// <summary>
    /// Sends a response to GDB and requests that the emulator be resumed after the breakpoint is hit.
    /// </summary>
    /// <returns>A response string to send back to GDB.</returns>
    public string ContinueCommand() {
        _resumeEmulatorOnCommandEnd = true;

        // Do not send anything to GDB, CPU thread will send something when breakpoint is reached
        return _gdbIo.GenerateResponse("OK");
    }

    /// <summary>
    /// Gets or sets a value indicating whether the emulator should be resumed when GDB command has ended.
    /// </summary>
    public bool ResumeEmulatorOnCommandEnd { get => _resumeEmulatorOnCommandEnd; set => _resumeEmulatorOnCommandEnd = value; }

    /// <summary>
    /// Handles a breakpoint being hit.
    /// </summary>
    /// <param name="breakPoint">The <see cref="BreakPoint"/> object representing the breakpoint that was hit.</param>
    /// <param name="value">The value the breakpoint matched.</param>
    public void OnBreakPointReached(BreakPoint breakPoint, long value) {
        if (_disposed || !breakPoint.IsEnabled) {
            return;
        }
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("Breakpoint reached!\n@{@BreakPoint}", breakPoint);
        }
        if (!_gdbIo.IsClientConnected()) {
            if (_loggerService.IsEnabled(LogLevel.Trace)) {
                _loggerService.LogTrace("Breakpoint reached but client is not connected. Nothing to do.\n{@BreakPoint}", breakPoint);
            }
            return;
        }
        // The stop reply is tied to this request: S05 once the pause is acknowledged, E01 if
        // it is cancelled before that. The generic Paused notification must not send it again.
        _resumeEmulatorOnCommandEnd = false;
        _pauseHandler.RequestPause($"Gdb breakpoint {breakPoint.BreakPointType} hit", CompleteBreakpoint);
    }

    /// <summary>
    /// Parses a breakpoint command string and returns a <see cref="BreakPoint"/> object.
    /// </summary>
    /// <param name="command">The breakpoint command string to parse.</param>
    /// <returns>A <see cref="BreakPoint"/> object if parsing succeeds, otherwise null.</returns>
    /// <remarks>
    /// Supports GDB remote protocol format: type,address,kind[;X:condition_expression]
    /// where X is a condition type (we support 'cond' or 'X' for condition expressions).
    /// Example: "0,1000,1;X:ax==0x100" sets an execution breakpoint at 0x1000 with condition "ax==0x100"
    /// </remarks>
    public BreakPoint? ParseBreakPoint(string command) {
        // Parse command string into structured data
        GdbBreakpointCommand? parsedCommand = _commandParser.Parse(command);
        if (parsedCommand == null) {
            return null;
        }

        // Convert to Spice86 breakpoint
        return _commandParser.CreateBreakPoint(parsedCommand, OnBreakPointReached);
    }

    /// <summary>
    /// Removes a breakpoint
    /// </summary>
    /// <param name="commandContent">The breakpoint command string.</param>
    /// <returns>Either an empty string if the breakpoint string could not be parsed, or "OK"</returns>
    public string RemoveBreakpoint(string commandContent) {
        GdbBreakpointCommand? command = _commandParser.Parse(commandContent);
        if (command is null || _commandParser.Validate(command) is not { } validated) {
            return _gdbIo.GenerateResponse("");
        }

        if (_installed.Remove((command.Type, validated.Address, command.Kind), out AddressBreakPoint? breakpoint)) {
            Retire(breakpoint);
            if (_loggerService.IsEnabled(LogLevel.Debug)) {
                _loggerService.LogDebug("Breakpoint removed@!\n{@BreakPoint}", breakpoint);
            }
        }
        return _gdbIo.GenerateResponse("OK");
    }

    /// <summary>
    /// Removes the breakpoints installed by this handler and unsubscribes from pause notifications.
    /// </summary>
    public void Dispose() {
        if (_disposed) {
            return;
        }
        _disposed = true;
        _pauseHandler.Paused -= OnPauseFromEmulator;
        _pauseHandler.Resumed -= OnResumeFromEmulator;
        // Detach and EOF need not wait for a pause. Even disabling a breakpoint changes the holder's active count.
        if (_installed.Count != 0) {
            _inputEventHub.PostToEmulationThread(() => _emulatorBreakpointsManager.RemoveBreakpoints(_installed.Values));
        }
    }

    private void Retire(AddressBreakPoint breakpoint) {
        // The CPU may still be walking this list. Stop matching now and unlink between execution steps.
        breakpoint.IsEnabled = false;
        _inputEventHub.PostToEmulationThread(() => _emulatorBreakpointsManager.ToggleBreakPoint(breakpoint, on: false));
    }

    /// <summary>
    /// Executes a single CPU instruction
    /// </summary>
    /// <returns><c>null</c></returns>
    public string? Step() {
        _resumeEmulatorOnCommandEnd = true;

        // will pause the CPU at the next instruction unconditionally
        BreakPoint stepBreakPoint = new UnconditionalBreakPoint(BreakPointType.CPU_EXECUTION_ADDRESS, OnBreakPointReached, true);
        _emulatorBreakpointsManager.ToggleBreakPoint(stepBreakPoint, true);
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("Breakpoint added for st@ep!\n{@StepBreakPoint}", stepBreakPoint);
        }

        // Do not send anything to GDB, CPU thread will send something when breakpoint is reached
        return null;
    }
}
