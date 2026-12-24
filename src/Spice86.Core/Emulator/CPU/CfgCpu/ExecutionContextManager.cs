namespace Spice86.Core.Emulator.CPU.CfgCpu;

using Microsoft.Extensions.Logging;

using Spice86.Logging;

using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;
using Spice86.Core.Emulator.CPU.CfgCpu.Linker;
using Spice86.Core.Emulator.CPU.CfgCpu.Logging;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.ReverseEngineer.Graph;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Utils;

using System.Linq;

public class ExecutionContextManager : InstructionReplacer, IClearable {
    private readonly ILogger _loggerService;
    private readonly Spice86LoggerState _loggerState;
    private readonly CfgNodeFeeder _cfgNodeFeeder;
    private readonly IMemory _memory;
    private readonly State _state;
    private readonly FunctionCatalogue _functionCatalogue;
    private readonly bool _useCodeOverride;
    private readonly ExecutionContextReturns _executionContextReturns = new();
    private readonly CpuHeavyLogger? _cpuHeavyLogger;

    public ExecutionContextManager(IMemory memory,
        State state,
        CfgNodeFeeder cfgNodeFeeder,
        InstructionReplacerRegistry replacerRegistry,
        FunctionCatalogue functionCatalogue,
        bool useCodeOverride,
        ILogger loggerService,
        Spice86LoggerState loggerState,
        CpuHeavyLogger? cpuHeavyLogger) : base(replacerRegistry) {
        _loggerService = loggerService;
        _loggerState = loggerState;
        _cfgNodeFeeder = cfgNodeFeeder;
        _memory = memory;
        _state = state;
        _functionCatalogue = functionCatalogue;
        _useCodeOverride = useCodeOverride;
        _cpuHeavyLogger = cpuHeavyLogger;
        // Initial fake but non-null context at init
        CurrentExecutionContext = NewExecutionContext(SegmentedAddress.ZERO);
    }

    private int CurrentDepth {
        get;
        set {
            field = value;
            _loggerState.ContextIndex = value;
        }
    }

    /// <summary>
    /// Entry points for the CFG Graph(s)
    /// </summary>
    public Dictionary<SegmentedAddress, ISet<CfgInstruction>> ExecutionContextEntryPoints { get; } = new();

    /// <summary>The distinct (vector, handler) pairs of the hardware interrupts delivered during the run, in the
    /// interpreter and in generated code, filled from <see cref="HardwareInterruptGate.InterruptDelivered" /> and saved
    /// with the CFG dump: a program can re-hook a vector, so a vector's delivery targets are not recoverable from the
    /// final IVT alone.</summary>
    public HashSet<(byte Vector, SegmentedAddress Target)> HardwareInterruptDeliveries { get; } = new();

    public ExecutionContext CurrentExecutionContext { get; private set; }

    /// <summary>
    /// The node the CPU is about to execute next. Set in <see cref="CfgCpu.ExecuteNext"/> before
    /// dispatch (so breakpoint pauses show the correct node) and updated after dispatch to the
    /// next-to-execute successor (so loop-level pauses also show the next node, not the last one).
    /// This is global across all execution contexts; only one node is ever executing at a time.
    /// </summary>
    public ICfgNode? ExecutingNode { get; set; }

    public void SignalEntry() {
        CurrentExecutionContext = NewExecutionContext(_state.IpSegmentedAddress);
    }

    private ExecutionContext NewExecutionContext(SegmentedAddress entryPoint) {
        return new(entryPoint, CurrentDepth, new(_memory, _state, _functionCatalogue, _useCodeOverride, _loggerService));
    }

    /// <summary>
    /// Opens the execution context a delivered hardware interrupt's handler runs in.
    /// </summary>
    public void SignalHardwareInterrupt(SegmentedAddress target, SegmentedAddress expectedReturn) {
        SignalNewExecutionContext(target, expectedReturn);
    }

    public void SignalNewExecutionContext(SegmentedAddress entryAddress, SegmentedAddress expectedReturnAddress) {
        // Save current execution context to be restored when expectedReturnAddress is reached
        _executionContextReturns.PushContextToRestore(expectedReturnAddress, CurrentExecutionContext);
        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("Context at depth {Depth} will be restored when {Address} is reached", CurrentExecutionContext.Depth, expectedReturnAddress);
        }
        // Create a new one at a higher depth
        CurrentDepth++;
        CurrentExecutionContext = NewExecutionContext(entryAddress);
        RegisterCurrentInstructionAsEntryPoint(entryAddress);
        _cpuHeavyLogger?.LogEnteringContext(CurrentDepth, expectedReturnAddress);
        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("New execution context created for depth {Depth}. Will be destroyed when {Address} is reached", CurrentDepth, expectedReturnAddress);
        }
    }

    public void RestoreExecutionContextIfNeeded(SegmentedAddress returnAddress) {
        ExecutionContext? previousExecutionContext = _executionContextReturns.TryRestoreContext(returnAddress);
        if (previousExecutionContext != null) {
            if (_loggerService.IsEnabled(LogLevel.Trace)) {
                _loggerService.LogTrace(@"Reached {Address}, restoring {Depth}", returnAddress, previousExecutionContext.Depth);
            }
            RestoreExecutionContext(previousExecutionContext, returnAddress);
        }
    }

    private void RestoreExecutionContext(ExecutionContext previousExecutionContext, SegmentedAddress returnAddress) {
        _cpuHeavyLogger?.LogLeavingContext(CurrentDepth, returnAddress);
        // Restore previous execution context and depth
        CurrentExecutionContext = previousExecutionContext;
        CurrentDepth--;
        if (CurrentExecutionContext.Depth != CurrentDepth) {
            _loggerService.LogWarning(@"Restored {Depth} but Current depth is {CurrentDepth}", CurrentExecutionContext.Depth, CurrentDepth);
        }
        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace(@"Execution context restored, depth is {Depth}", CurrentDepth);
        }
    }

    private void RegisterCurrentInstructionAsEntryPoint(SegmentedAddress entryAddress) {
        // Register a new entry point
        CfgInstruction toExecute = _cfgNodeFeeder.GetInstructionFromMemoryAtIp();
        if (!ExecutionContextEntryPoints.TryGetValue(entryAddress, out ISet<CfgInstruction>? nodes)) {
            nodes = new HashSet<CfgInstruction>();
            ExecutionContextEntryPoints.Add(entryAddress, nodes);
        }
        nodes.Add(toExecute);
    }

    /// <summary>
    /// Registers <paramref name="node"/> as a CFG entry point so it is treated as a generation root by
    /// the graph exporter and the function partitioner. Used to seed emulator-installed hardware
    /// interrupt handlers: these fire on external events with nondeterministic timing and may never be
    /// reached from the program's observed entry points during discovery, yet must still become
    /// generated overrides so generated code can service the interrupt. Also used for the target of a CS:IP
    /// change from outside the CPU, when no code that ran leads to it. The node becomes the first of its block.
    /// </summary>
    /// <param name="node">The entry instruction to register.</param>
    public void RegisterEntryPoint(CfgInstruction node) {
        if (!ExecutionContextEntryPoints.TryGetValue(node.Address, out ISet<CfgInstruction>? nodes)) {
            nodes = new HashSet<CfgInstruction>();
            ExecutionContextEntryPoints.Add(node.Address, nodes);
        }
        nodes.Add(node);
        _cfgNodeFeeder.StartBlockAt(node);
    }

    /// <summary>
    /// Whether <paramref name="node"/> is an entry point or can be reached from one through code that ran.
    /// Predecessors alone do not tell: those of a loop can all be in the loop itself. Speculative nodes do not count:
    /// they disappear when memory changes before they run.
    /// </summary>
    internal bool IsReachableFromEntryPoint(CfgInstruction node) =>
        BreadthFirstSearch.Enumerate<ICfgNode>(node, reached => reached.Predecessors.Where(predecessor => !predecessor.IsSpeculative))
            .Any(IsEntryPoint);

    private bool IsEntryPoint(ICfgNode node) =>
        node is CfgInstruction instruction
        && ExecutionContextEntryPoints.TryGetValue(instruction.Address, out ISet<CfgInstruction>? nodes)
        && nodes.Contains(instruction);

    public override void ReplaceInstruction(CfgInstruction oldInstruction, CfgInstruction newInstruction) {
        if (ExecutionContextEntryPoints.TryGetValue(newInstruction.Address, out ISet<CfgInstruction>? entriesAtAddress)
            && entriesAtAddress.Remove(oldInstruction)) {
            entriesAtAddress.Add(newInstruction);
        }
        UpdateNodeToExecuteIfStale(CurrentExecutionContext, oldInstruction, newInstruction);
        foreach (ExecutionContext stacked in _executionContextReturns.GetAllContexts()) {
            UpdateNodeToExecuteIfStale(stacked, oldInstruction, newInstruction);
        }
    }

    /// <summary>
    /// Handles removal fan-out: drops <paramref name="instruction"/> from the
    /// entry-point set at its address so a removed generation root cannot linger as a
    /// detached, de-indexed dead root. Removes the address key when its set empties.
    /// </summary>
    /// <remarks>
    /// Deliberately does NOT clear a context's <see cref="ExecutionContext.NodeToExecuteNextAccordingToGraph"/>
    /// that still points at the removed node, unlike <see cref="ReplaceInstruction"/> which repoints it.
    /// Replacement has a live successor to point at; removal does not. The feeder's
    /// reconcile-with-memory path relies on the stale pointer surviving the sweep: a non-live graph
    /// node whose address still matches memory but is no longer indexed is how it detects a swept
    /// speculative node and routes to the live memory node. Nulling it here makes that node null and
    /// trips the address-mismatch guard instead.
    /// </remarks>
    public override void RemoveInstruction(CfgInstruction instruction) {
        DictionaryUtils.RemoveFromCollection(ExecutionContextEntryPoints, instruction.Address, instruction);
    }

    private static void UpdateNodeToExecuteIfStale(ExecutionContext context,
        CfgInstruction oldInstruction, CfgInstruction newInstruction) {
        if (oldInstruction.Equals(context.NodeToExecuteNextAccordingToGraph)) {
            context.NodeToExecuteNextAccordingToGraph = newInstruction;
        }
    }

    /// <inheritdoc />
    public void Clear() {
        _executionContextReturns.Clear();
        _functionCatalogue.Clear();
        ExecutionContextEntryPoints.Clear();
        HardwareInterruptDeliveries.Clear();
        CurrentDepth = 0;
        CurrentExecutionContext = NewExecutionContext(SegmentedAddress.ZERO);
        ExecutingNode = null;
    }
}