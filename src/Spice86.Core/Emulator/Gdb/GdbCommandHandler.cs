using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.Gdb;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.StateSerialization;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Interfaces;

using System;
using System.Linq;

/// <summary>
/// The class responsible for answering to custom GDB commands.
/// </summary>
public class GdbCommandHandler : IDisposable {
    private readonly ILogger _loggerService;
    private readonly GdbCommandBreakpointHandler _gdbCommandBreakpointHandler;
    private readonly GdbCommandMemoryHandler _gdbCommandMemoryHandler;
    private readonly GdbCommandRegisterHandler _gdbCommandRegisterHandler;
    private readonly GdbCustomCommandsHandler _gdbCustomCommandsHandler;
    private readonly GdbIo _gdbIo;
    private readonly IPauseHandler _pauseHandler;
    private readonly State _state;

    /// <summary>
    /// Constructs a new instance of <see cref="GdbCommandHandler"/>
    /// </summary>
    /// <param name="memory">The memory bus.</param>
    /// <param name="functionHandlerProvider">Provides current call flow handler to peek call stack.</param>
    /// <param name="state">The CPU state.</param>
    /// <param name="pauseHandler">The class that enables us to pause the emulator.</param>
    /// <param name="emulatorBreakpointsManager">The class used to store and retrieve breakpoints.</param>
    /// <param name="emulatorStateSerializer">The class that is responsible for serializing the state of the emulator to a directory.</param>
    /// <param name="gdbIo">The GDB I/O handler.</param>
    /// <param name="loggerService">The logger service implementation.</param>
    /// <param name="inputEventHub">The queue used to run cleanup on the emulation thread.</param>
    public GdbCommandHandler(
        IMemory memory,
        IFunctionHandlerProvider functionHandlerProvider,
        State state,
        IPauseHandler pauseHandler,
        EmulatorBreakpointsManager emulatorBreakpointsManager,
        EmulatorStateSerializer emulatorStateSerializer,
        GdbIo gdbIo,
        ILogger loggerService,
        InputEventHub inputEventHub) {
        _loggerService = loggerService;
        _state = state;
        _gdbIo = gdbIo;
        _pauseHandler = pauseHandler;
        _gdbCommandRegisterHandler = new GdbCommandRegisterHandler(_state, gdbIo, _loggerService);
        _gdbCommandMemoryHandler = new GdbCommandMemoryHandler(memory, gdbIo, _loggerService);
        _gdbCommandBreakpointHandler = new GdbCommandBreakpointHandler(emulatorBreakpointsManager, pauseHandler, gdbIo, _loggerService, state, memory, inputEventHub);
        _gdbCustomCommandsHandler = new GdbCustomCommandsHandler(
            memory,
            state,
            functionHandlerProvider,
            emulatorBreakpointsManager,
            emulatorStateSerializer,
            gdbIo,
            _loggerService,
            _gdbCommandBreakpointHandler.OnBreakPointReached);
    }

    /// <summary>
    /// Are we connected to the GDB client or not.
    /// </summary>
    public bool IsConnected { get; private set; } = true;

    /// <summary>
    /// Removes breakpoints owned by this GDB connection.
    /// </summary>
    public void Dispose() {
        _gdbCommandBreakpointHandler.Dispose();
    }

    internal void PauseEmulator() {
        _gdbCommandBreakpointHandler.ResumeEmulatorOnCommandEnd = false;
        _pauseHandler.RequestPause("To wait for a client to connect");
    }

    /// <summary>
    /// Runs a custom GDB command.
    /// </summary>
    /// <param name="command">The custom GDB command string</param>
    public void RunCommand(string command) {
        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("Received command {Command}", command);
        }
        char first = command[0];
        string commandContent = command[1..];
        // Detach and kill must stay available even when the CPU cannot cooperate with a pause.
        if (first is not ('D' or 'k')) {
            try {
                _pauseHandler.RequestPauseAndWait("to process Gdb command");
            } catch (InvalidOperationException) {
                _gdbIo.SendResponse(_gdbIo.GenerateResponse("E01"));
                return;
            }
        }
        try {
            string? response = first switch {
                (char)0x03 => _gdbCommandBreakpointHandler.Step(),
                'k' => Kill(),
                'D' => Detach(),
                'c' => _gdbCommandBreakpointHandler.ContinueCommand(),
                'H' => SetThreadContext(),
                'q' => QueryVariable(commandContent),
                '?' => ReasonHalted(),
                'g' => _gdbCommandRegisterHandler.ReadAllRegisters(),
                'G' => _gdbCommandRegisterHandler.WriteAllRegisters(commandContent),
                'p' => _gdbCommandRegisterHandler.ReadRegister(commandContent),
                'P' => _gdbCommandRegisterHandler.WriteRegister(commandContent),
                'm' => _gdbCommandMemoryHandler.ReadMemory(commandContent),
                'M' => _gdbCommandMemoryHandler.WriteMemory(commandContent),
                'T' => HandleThreadAlive(),
                'v' => ProcessVPacket(commandContent),
                's' => _gdbCommandBreakpointHandler.Step(),
                'z' => _gdbCommandBreakpointHandler.RemoveBreakpoint(commandContent),
                'Z' => _gdbCommandBreakpointHandler.AddBreakpoint(commandContent),
                '!' => DeclineExtendedMode(),
                _ => _gdbIo.GenerateUnsupportedResponse()
            };
            if (_loggerService.IsEnabled(LogLevel.Trace)) {
                _loggerService.LogTrace("Responded with {Response}", response);
            }
            if (response != null) {
                _gdbIo.SendResponse(response);
            }
        } finally {
            if (_gdbCommandBreakpointHandler.ResumeEmulatorOnCommandEnd) {
                _pauseHandler.Resume();
            }
        }
    }

    private string DeclineExtendedMode() {
        // Respond with an error response to indicate that extended mode is not supported.
        return _gdbIo.GenerateResponse("E01"); // E01 is a generic error code.
    }

    private string Detach() {
        IsConnected = false;
        _gdbCommandBreakpointHandler.ResumeEmulatorOnCommandEnd = true;
        _gdbCommandBreakpointHandler.Dispose();
        return _gdbIo.GenerateResponse("");
    }

    private string HandleThreadAlive() {
        return _gdbIo.GenerateResponse("OK");
    }

    private string Kill() {
        _state.IsRunning = false;
        return Detach();
    }

    private Tuple<string, object> ParseSupportedQuery(string item) {
        Tuple<string, object> res;
        if (item.EndsWith('+')) {
            res = Tuple.Create(item[0..^1], (object)true);
        } else if (item.EndsWith('-')) {
            res = Tuple.Create(item[0..^1], (object)false);
        } else {
            string[] split = item.Split('=');
            res = Tuple.Create(split[0], new object());
            if (split.Length == 2) {
                res = Tuple.Create(split[0], (object)split[1]);
            }
        }

        return res;
    }

    private string ProcessVPacket(string commandContent) {
        return commandContent switch {
            "MustReplyEmpty" => _gdbIo.GenerateResponse(""),
            "Cont?" => _gdbIo.GenerateResponse(""),
            _ => _gdbIo.GenerateUnsupportedResponse()
        };
    }

    private string QueryVariable(string command) {
        if (command.StartsWith("Supported:")) {
            string[] supportedRequestItems = command.Replace("Supported:", "").Split(";");
            Dictionary<string, object> supportedRequest = supportedRequestItems
                .ToDictionary(x => ParseSupportedQuery(x))
                .ToDictionary(data => data.Key.Item1, data => data.Key.Item2);
            if (supportedRequest.TryGetValue("xmlRegisters", out object? value) == false || value.Equals("i386") == false) {
                return _gdbIo.GenerateUnsupportedResponse();
            }

            return _gdbIo.GenerateResponse("");
        }

        if (command.StartsWith('L')) {
            string nextthread = command[4..];
            return _gdbIo.GenerateResponse($"qM011{nextthread}00000001");
        }

        if (command.StartsWith('P')) {
            return _gdbIo.GenerateResponse("");
        }

        if (command.StartsWith("ThreadExtraInfo")) {
            return _gdbIo.GenerateMessageToDisplayResponse("spice86");
        }

        if (command.StartsWith("Rcmd")) {
            return _gdbCustomCommandsHandler.HandleCustomCommands(command);
        }

        if (command.StartsWith("Search")) {
            return _gdbCommandMemoryHandler.SearchMemory(command);
        }

        return command switch {
            // The remote server attached to an existing process.
            "Attached" => _gdbIo.GenerateResponse("1"),
            // Return the current thread ID.
            "C" => _gdbIo.GenerateResponse("QC1"),
            // Ask the stub if there is a trace experiment running right now. -> No trace has been run yet.
            "TStatus" => _gdbIo.GenerateResponse(""),
            "fThreadInfo" => _gdbIo.GenerateResponse("m1"),
            "sThreadInfo" => _gdbIo.GenerateResponse("l"),
            _ => _gdbIo.GenerateUnsupportedResponse(),
        };
    }

    private string ReasonHalted() {
        return _gdbIo.GenerateResponse("S05");
    }

    private string SetThreadContext() {
        return _gdbIo.GenerateResponse("OK");
    }
}

