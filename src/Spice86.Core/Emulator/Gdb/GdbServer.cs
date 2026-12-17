using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.Gdb;

using Spice86.Core.CLI.RuntimeOptions;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.StateSerialization;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Interfaces;

/// <summary>
/// A GDB server that allows for remote debugging of the emulator.
/// </summary>
public sealed class GdbServer : IDisposable {
    private readonly ILogger _loggerService;
    private readonly GdbServerOptions _options;
    private bool _disposed;
    private bool _isRunning = true;
    private Thread? _gdbServerThread;
    private GdbIo? _gdbIo;
    private readonly IFunctionHandlerProvider _functionHandlerProvider;
    private readonly IPauseHandler _pauseHandler;
    private readonly IMemory _memory;
    private readonly State _state;
    private readonly EmulatorBreakpointsManager _emulatorBreakpointsManager;
    private readonly InputEventHub _inputEventHub;

    private readonly EmulatorStateSerializer _emulatorStateSerializer;

    /// <summary>
    /// Creates a new instance of the GdbServer class with the specified parameters.
    /// </summary>
    /// <param name="options">Runtime options that control the GDB server endpoint.</param>
    /// <param name="memory">The memory bus.</param>
    /// <param name="functionHandlerProvider">Provides current call flow handler to peek call stack.</param>
    /// <param name="state">The CPU state.</param>
    /// <param name="pauseHandler">The class that enables us to pause the emulator.</param>
    /// <param name="emulatorBreakpointsManager">The class used to store and retrieve breakpoints.</param>
    /// <param name="emulatorStateSerializer">The class that is responsible for serializing the state of the emulator to a directory.</param>
    /// <param name="loggerService">The logger implementation used to log messages.</param>
    /// <param name="inputEventHub">The queue used to run cleanup on the emulation thread.</param>
    public GdbServer(GdbServerOptions options,
        IMemory memory,
        IFunctionHandlerProvider functionHandlerProvider,
        State state,
        IPauseHandler pauseHandler,
        EmulatorBreakpointsManager emulatorBreakpointsManager,
        EmulatorStateSerializer emulatorStateSerializer,
        ILogger loggerService,
        InputEventHub inputEventHub) {
        _loggerService = loggerService;
        _pauseHandler = pauseHandler;
        _state = state;
        _memory = memory;
        _emulatorBreakpointsManager = emulatorBreakpointsManager;
        _options = options;
        _functionHandlerProvider = functionHandlerProvider;
        _emulatorStateSerializer = emulatorStateSerializer;
        _inputEventHub = inputEventHub;
    }

    /// <inheritdoc />
    public void Dispose() {
        // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Releases the unmanaged resources used by the GdbServer instance and optionally releases the managed resources.
    /// </summary>
    /// <param name="disposing">true to release both managed and unmanaged resources; false to release only unmanaged resources.</param>
    private void Dispose(bool disposing) {
        if (!_disposed) {
            if (disposing) {
                // Prevent it from restarting when the connection is killed
                _isRunning = false;
                _gdbIo?.Dispose();
                _gdbServerThread?.Join();
            }
            _disposed = true;
        }
    }

    /// <summary>
    /// Accepts a single connection to the GDB server and creates a new GdbCommandHandler instance to handle the connection.
    /// </summary>
    /// <param name="gdbIo">The GdbIo instance used to communicate with the GDB client.</param>
    private void AcceptOneConnection(GdbIo gdbIo) {
        gdbIo.WaitForConnection();
        using GdbCommandHandler gdbCommandHandler = new GdbCommandHandler(
            _memory,
            _functionHandlerProvider,
            _state,
            _pauseHandler,
            _emulatorBreakpointsManager,
            _emulatorStateSerializer,
            gdbIo,
            _loggerService,
            _inputEventHub);
        gdbCommandHandler.PauseEmulator();
        while (gdbCommandHandler.IsConnected && gdbIo.IsClientConnected()) {
            string command = gdbIo.ReadCommand();
            if (!string.IsNullOrWhiteSpace(command)) {
                gdbCommandHandler.RunCommand(command);
            }
        }
        _loggerService.LogTrace("Client disconnected");
    }

    /// <summary>
    /// Runs the GDB server and handles incoming connections.
    /// </summary>
    private void RunServer() {
        int port = _options.Port;
        if (_loggerService.IsEnabled(LogLevel.Information)) {
            _loggerService.LogInformation("Starting GDB server on port {Port} ...", port);
        }
        try {
            while (_isRunning) {
                try {
                    using GdbIo gdbIo = new GdbIo(port, _loggerService);
                    // Make GdbIo available for Dispose
                    _gdbIo = gdbIo;
                    AcceptOneConnection(gdbIo);
                    _gdbIo = null;
                } catch (IOException e) {
                    if (_isRunning) {
                        _loggerService.LogError(e, "Error in the GDB server, restarting it...");
                    } else {
                        // Error occurred while stopping the server.
                        _loggerService.LogError(e, "GDB Server connection closed and server is not running. Terminating it");
                    }
                }
            }
        } catch (Exception e) {
            _loggerService.LogError(e, "Unhandled error in the GDB server. Stopping it.");
        } finally {
            _state.IsRunning = false;
            _pauseHandler.Resume();
            if (_loggerService.IsEnabled(LogLevel.Information)) {
                _loggerService.LogInformation("GDB server stopped");
            }
        }
    }

    /// <summary>
    /// Starts the GDB server.
    /// </summary>
    public void StartServer() {
        _gdbServerThread = new(RunServer) {
            Name = "GdbServer"
        };
        _gdbServerThread?.Start();
    }
}
