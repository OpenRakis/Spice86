using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator;


using Spice86.Core.Emulator.StateSerialization;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Input.Recording;
using Spice86.Shared.Emulator.Errors;
using Spice86.Shared.Interfaces;

/// <summary>
/// Runs the loaded program inside the emulator. Acts as a thin facade composing
/// <see cref="ProgramBootstrapper"/>, <see cref="ExecutionPolicy"/>, the emulation loop,
/// state serialization, and the shutdown coordinator.
/// </summary>
public sealed class ProgramExecutor : IDisposable {
    private bool _disposed;
    private bool _stopRequested;
    private readonly ILogger _loggerService;
    private readonly EmulationLoop _emulationLoop;
    private readonly EmulatorStateSerializer _emulatorStateSerializer;
    private readonly IShutdownCoordinator _shutdownCoordinator;
    private readonly ExecutionPolicy _executionPolicy;
    private readonly InputReplayDriver _inputReplayDriver;

    /// <summary>
    /// Initializes a new instance of <see cref="ProgramExecutor"/>. The initial program is loaded eagerly
    /// from <paramref name="programBootstrapper"/> so that <see cref="Run"/> only deals with execution.
    /// </summary>
    /// <param name="programBootstrapper">Loads the configured executable into memory.</param>
    /// <param name="executionPolicy">Owns GDB, stop-after-cycles, and debug-pause breakpoints.</param>
    /// <param name="emulationLoop">The core emulation loop driver.</param>
    /// <param name="emulatorStateSerializer">Writes the recorded emulation state on normal exit.</param>
    /// <param name="shutdownCoordinator">Coordinates idempotent post-run teardown.</param>
    /// <param name="inputReplayDriver">Arms the recorded input replay when the run starts.</param>
    /// <param name="loggerService">The logging service to use.</param>
    internal ProgramExecutor(
        ProgramBootstrapper programBootstrapper,
        ExecutionPolicy executionPolicy,
        EmulationLoop emulationLoop,
        EmulatorStateSerializer emulatorStateSerializer,
        IShutdownCoordinator shutdownCoordinator,
        InputReplayDriver inputReplayDriver,
        ILogger loggerService) {
        _emulationLoop = emulationLoop;
        _emulatorStateSerializer = emulatorStateSerializer;
        _shutdownCoordinator = shutdownCoordinator;
        _executionPolicy = executionPolicy;
        _inputReplayDriver = inputReplayDriver;
        _loggerService = loggerService;
        StartError = programBootstrapper.LoadInitialProgram();
    }

    /// <summary>
    /// Names the initial program and says why it could not be started, or <c>null</c> when it was loaded.
    /// <see cref="Run"/> throws when this is set.
    /// </summary>
    public string? StartError { get; }

    /// <summary>
    /// Starts the loaded program.
    /// </summary>
    /// <exception cref="UnrecoverableException">The initial program could not be started, see <see cref="StartError"/>.</exception>
    public void Run() {
        try {
            if (StartError is not null) {
                throw new UnrecoverableException(StartError);
            }

            if (_loggerService.IsEnabled(LogLevel.Information)) {
                _loggerService.LogInformation("Starting the emulation loop");
            }

            _executionPolicy.ApplyStartupBreakpoints();
            _executionPolicy.StartGdbServer();
            _executionPolicy.RegisterStopAfterCyclesBreakpoint();
            _inputReplayDriver.Start();

            _emulationLoop.Run();

            // Devices (mixer, OPL, PC speaker, MIDI, RTC, VGA timing, emulated clock, CFG compiler
            // threads) are stopped before the dump: the dump only reads memory, CPU state, the CFG,
            // the function catalogue and breakpoints, and nothing should run while it writes.
            _shutdownCoordinator.Shutdown();
            _emulatorStateSerializer.EmulationStateDataWriter.Write();
        } finally {
            _shutdownCoordinator.Shutdown();
        }
    }

    /// <summary>
    /// Asks the emulation loop to exit and releases the execution policy (GDB server, breakpoints).
    /// Idempotent: repeated calls do nothing. Does not wait for the emulator thread to finish.
    /// </summary>
    public void RequestStop() {
        if (_stopRequested) {
            return;
        }
        _stopRequested = true;
        // Mark the exit before the disposal wakes paused waiters, so the execution thread
        // cannot start executing again while the GDB server thread is being joined.
        _emulationLoop.Exit();
        _executionPolicy.Dispose();
    }

    /// <inheritdoc cref="IDisposable" />
    public void Dispose() {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing) {
        if (_disposed) {
            return;
        }
        if (disposing) {
            RequestStop();
        }
        _disposed = true;
    }
}

