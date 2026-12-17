namespace Spice86.Core.Emulator.VM;

using Microsoft.Extensions.Logging;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu;
using Spice86.Core.Emulator.Errors;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Core.Emulator.VM.CpuSpeedLimit;

using System.Diagnostics;

/// <summary>
/// Coordinates the execution of the emulated CPU, enforces timing limits, checks breakpoints,
/// triggers hardware timers, and keeps DMA transfers moving forward.
/// </summary>
public class EmulationLoop {
    private readonly ILogger _loggerService;
    private readonly CfgCpu _cpu;
    private readonly FunctionHandler _functionHandler;
    private readonly State _cpuState;
    private readonly EmulatorBreakpointsManager _emulatorBreakpointsManager;
    private readonly IPauseHandler _pauseHandler;
    private readonly Stopwatch _performanceStopwatch = new();
    private readonly ICyclesLimiter _cyclesLimiter;
    private readonly InputEventHub _inputEventQueue;
    private readonly DeviceScheduler.DeviceScheduler _emulationLoopScheduler;

    internal InputEventHub InputEventHub => _inputEventQueue;

    /// <summary>
    /// Gets or sets whether the emulation is paused.
    /// </summary>
    public bool IsPaused { get; set; }

    /// <summary>
    ///     Gets or sets the target number of CPU cycles the emulator may execute per millisecond.
    /// </summary>
    public int TargetCpuCyclesPerMs {
        get => _cyclesLimiter.TargetCpuCyclesPerMs;
        set => _cyclesLimiter.TargetCpuCyclesPerMs = value;
    }

    /// <summary>
    /// Initializes a new instance.
    /// </summary>
    /// <param name="functionHandler">The class that handles function calls in the machine code.</param>
    /// <param name="cpu">The emulated CPU, so the emulation loop can call ExecuteNextInstruction().</param>
    /// <param name="cpuState">The emulated CPU State, so that we know when to stop.</param>
    /// <param name="emulatorBreakpointsManager">The class that stores emulation breakpoints.</param>
    /// <param name="pauseHandler">The emulation pause handler.</param>
    /// <param name="emulationLoopScheduler">The event scheduler.</param>
    /// <param name="inputEventQueue">Used to ensure that Mouse/Keyboard events are processed in the emulation thread.</param>
    /// <param name="cyclesLimiter">Limits the number of executed instructions per slice</param>
    /// <param name="loggerService">The logger service implementation.</param>
    public EmulationLoop(FunctionHandler functionHandler, CfgCpu cpu, State cpuState,
        DeviceScheduler.DeviceScheduler emulationLoopScheduler,
        EmulatorBreakpointsManager emulatorBreakpointsManager,
        IPauseHandler pauseHandler, InputEventHub inputEventQueue,
        ICyclesLimiter cyclesLimiter, ILogger loggerService) {
        _loggerService = loggerService;
        _cpu = cpu;
        _functionHandler = functionHandler;
        _cpuState = cpuState;
        _emulationLoopScheduler = emulationLoopScheduler;
        _emulatorBreakpointsManager = emulatorBreakpointsManager;
        _pauseHandler = pauseHandler;
        _inputEventQueue = inputEventQueue;
        _cyclesLimiter = cyclesLimiter;
    }

    /// <summary>
    /// Starts and waits for the end of the emulation loop. When the program loader already stopped the machine (for
    /// example a batch file that ran only internal commands), no instruction is parsed or executed.
    /// </summary>
    /// <exception cref="InvalidVMOperationException">
    /// Thrown when an unhandled exception occurs, typically because the target program is not supported yet.
    /// </exception>
    public void Run() {
        try {
            _pauseHandler.BeginExecution();
            RunCore();
        } finally {
            _pauseHandler.EndExecution();
        }
    }

    private void RunCore() {
        _emulatorBreakpointsManager.OnMachineStart();
        bool hasProgramToRun = _cpuState.IsRunning;
        try {
            if (hasProgramToRun) {
                StartRunLoop(_functionHandler);
            }
        } catch (HaltRequestedException) {
            // Actually a signal-generated code requested Exit
            _loggerService.LogInformation("Emulation halted by request.");
            _emulatorBreakpointsManager.OnMachineStop();
            return;
        } catch (InvalidVMOperationException invalidVmOperationException) {
            _loggerService.LogError(invalidVmOperationException,
                "Emulation halted because of an invalid virtual machine operation.");
            throw;
        } catch (Exception e) {
            _loggerService.LogError(e, "Emulation failed with unhandled exception.");
            throw new InvalidVMOperationException(_cpuState, e);
        }

        _emulatorBreakpointsManager.OnMachineStop();
        if (hasProgramToRun) {
            _cpu.SignalEnd();
        }
    }

    /// <summary>
    /// Forces the emulation loop to exit.
    /// </summary>
    internal void Exit() {
        _cpuState.IsRunning = false;
        IsPaused = false;
    }

    /// <summary>
    ///     Invokes the entry point managed by the <see cref="FunctionHandler" /> and executes the run loop.
    /// </summary>
    /// <param name="functionHandler">Handler used to call into emulated machine code.</param>
    private void StartRunLoop(FunctionHandler functionHandler) {
        // Entry could be overridden and could throw exceptions
        functionHandler.Call(CallType.MACHINE, _cpuState.IpSegmentedAddress, null, null, "entry");
        RunLoop();
        functionHandler.Ret(CallType.MACHINE, null);
    }

    /// <summary>
    ///     Executes the main emulation loop until the emulated CPU stops running.
    /// </summary>
    private void RunLoop() {
        _performanceStopwatch.Start();
        _cpu.SignalEntry();
        while (true) {
            // A watchpoint can request a pause during the last instruction.
            _pauseHandler.WaitIfPaused();
            if (!_cpuState.IsRunning) {
                break;
            }
            _inputEventQueue.ProcessAllPendingInputEvents();
            _emulationLoopScheduler.ProcessEvents();
            _cpu.ExecuteNext();
            _cyclesLimiter.RegulateCycles();
        }

        _performanceStopwatch.Stop();
        OutputPerfStats();
    }

    /// <summary>
    ///     Outputs accumulated performance statistics to the logger.
    /// </summary>
    private void OutputPerfStats() {
        if (_loggerService.IsEnabled(LogLevel.Warning)) {
            long elapsedTimeInMilliseconds = _performanceStopwatch.ElapsedMilliseconds;
            if (elapsedTimeInMilliseconds == 0) {
                elapsedTimeInMilliseconds = 1;
            }

            long cyclesPerSeconds = _cpuState.Cycles * 1000 / elapsedTimeInMilliseconds;
            _loggerService.LogWarning(
                "Executed {Cycles} instructions in {ElapsedTimeMilliSeconds}ms. {CyclesPerSeconds} Instructions per seconds on average over run.",
                _cpuState.Cycles, elapsedTimeInMilliseconds, cyclesPerSeconds);
        }
    }


    /// <summary>
    ///     Increases the emulated CPU cycle budget.
    /// </summary>
    public void IncreaseCycles() {
        _cyclesLimiter.IncreaseCycles();
    }

    /// <summary>
    ///     Decreases the emulated CPU cycle budget.
    /// </summary>
    public void DecreaseCycles() {
        _cyclesLimiter.DecreaseCycles();
    }
}
