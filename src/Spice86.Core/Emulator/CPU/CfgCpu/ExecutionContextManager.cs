namespace Spice86.Core.Emulator.CPU.CfgCpu;

using Microsoft.Extensions.Logging;

using Spice86.Logging;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction.ControlFlow;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;
using Spice86.Core.Emulator.CPU.CfgCpu.Linker;
using Spice86.Core.Emulator.CPU.CfgCpu.Logging;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.Memory;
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
    private readonly InstalledInterruptHandlers _installedInterruptHandlers;
    // Addresses of program-installed handlers on machine-invokable vectors that are still waiting
    // for their entry node to be decoded (first decode is pending on untrusted bytes, or the
    // install call came before the bytes held their loaded values).
    private readonly HashSet<SegmentedAddress> _pendingEntryPoints = new();

    // DOS vectors the emulator itself routes to program code, so a handler the program installs on
    // one can be invoked by the machine: terminate (22h, via the patched frame the terminate path
    // writes), break (1Bh) and Ctrl-C (23h), critical error (24h), and the idle call (28h) the
    // int 21h stdin-wait stub raises. Hardware vectors and the chained vectors the installed
    // handlers declare are covered through InstalledInterruptHandlers instead.
    private static readonly HashSet<byte> MachineInvocableDosVectors = [0x1B, 0x22, 0x23, 0x24, 0x28];

    public ExecutionContextManager(IMemory memory,
        State state,
        CfgNodeFeeder cfgNodeFeeder,
        InstructionReplacerRegistry replacerRegistry,
        FunctionCatalogue functionCatalogue,
        InstalledInterruptHandlers installedInterruptHandlers,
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
        _installedInterruptHandlers = installedInterruptHandlers;
        if (_cfgNodeFeeder.IsSpeculativeExplorationEnabled) {
            WatchMachineInvocableVectorCells();
        }
        _useCodeOverride = useCodeOverride;
        _cpuHeavyLogger = cpuHeavyLogger;
        // Initial fake but non-null context at init
        CurrentExecutionContext = NewExecutionContext(SegmentedAddress.ZERO);
        // Predecessorless speculative seeds (catalogue entries, handler seeds) only become visible
        // to the block-graph export through the entry-point set.
        _cfgNodeFeeder.SpeculativeSeedCreated += OnSpeculativeSeedCreated;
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
    /// interpreter and in generated code, filled from <see cref="HardwareInterruptGate.InterruptDelivered" />, plus every
    /// handler the program installed on a hardware vector (delivered or not). Saved with the CFG dump: a program can
    /// re-hook a vector, so a vector's delivery targets are not recoverable from the final IVT alone.</summary>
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
    /// generated overrides so generated code can service the interrupt.
    /// </summary>
    /// <param name="node">The handler entry instruction to register.</param>
    public void RegisterEntryPoint(CfgInstruction node) {
        if (!ExecutionContextEntryPoints.TryGetValue(node.Address, out ISet<CfgInstruction>? nodes)) {
            nodes = new HashSet<CfgInstruction>();
            ExecutionContextEntryPoints.Add(node.Address, nodes);
        }
        nodes.Add(node);
    }

    /// <summary>
    /// Seeds the given known-safe handler entry addresses for speculative exploration and registers
    /// each decoded handler entry node as a CFG entry point. No-op per handler when speculative
    /// exploration is disabled (no seeded node is produced).
    /// </summary>
    /// <param name="handlerAddresses">Entry addresses of emulator-installed interrupt handlers.</param>
    /// <param name="switchableCalls">Switchable calls to link after seeding. Their pointers were
    /// written before the call instructions entered the graph, so the link made at write time was a
    /// no-op; this link must happen even when no interrupt ever fires. They are linked in list order: linking
    /// one call's target can create the call site of a later one (exploring the int 74h target
    /// mints the mouse driver's own call-site node, which the driver's link then needs).</param>
    public void SeedKnownSafeHandlersAndRegisterEntryPoints(IReadOnlyList<SegmentedAddress> handlerAddresses,
        IReadOnlyList<SwitchableCall> switchableCalls) {
        _cfgNodeFeeder.SeedKnownSafeHandlers(handlerAddresses);
        foreach (CfgInstruction entryNode in handlerAddresses
            .Select(handlerAddress => _cfgNodeFeeder.NodeIndex.GetAtAddress(handlerAddress)
                .FirstOrDefault(node => node.ContainingBlock is not null))
            .OfType<CfgInstruction>()) {
            RegisterEntryPoint(entryNode);
        }
        ICallTargetRegistry callTargetRegistry = _cfgNodeFeeder.InstructionsFeeder.CallTargetRegistry;
        foreach (SwitchableCall call in switchableCalls) {
            callTargetRegistry.RegisterCallTarget(call.CallSite, call.Target);
        }
    }

    /// <summary>
    /// Explores an interrupt handler the program just installed through <c>int 21h AH=25h</c> and,
    /// when <paramref name="vector"/> is one the machine can invoke on its own (hardware IRQs,
    /// chained vectors the installed handlers raise, and the DOS vectors the emulator routes to
    /// program code), registers the handler entry node as a generation root once it exists with a
    /// block. Handlers on other vectors are explored but not registered: nothing outside the
    /// program can invoke them. No-op for the exploration itself when speculation is off.
    /// </summary>
    /// <param name="vector">The interrupt vector the handler was installed on.</param>
    /// <param name="handler">The installed handler's entry address.</param>
    /// <param name="trigger">The <c>int 21h</c> node that invoked the install; pending candidates
    /// are keyed on it and retried at the start of each of its executions.</param>
    public void ExploreInstalledHandler(byte vector, SegmentedAddress handler, CfgInstruction? trigger) {
        if (!_cfgNodeFeeder.IsSpeculativeExplorationEnabled) {
            return;
        }
        if (!IsMachineInvocableVector(vector)) {
            _cfgNodeFeeder.ExploreInstalledHandler(handler, trigger);
            return;
        }
        // Registered before the exploration call: the seed event fires synchronously when the
        // handler decodes and needs this marker to turn the new node into an entry point.
        _pendingEntryPoints.Add(handler);
        _cfgNodeFeeder.ExploreInstalledHandler(handler, trigger);
        TryRegisterPendingEntryPoint(handler);
        if (_installedInterruptHandlers.HardwareVectorNumbers.Contains(vector)) {
            // A hardware vector can deliver to this handler whether or not a delivery was
            // observed; the generated dispatch only emits an arm when the handler entry was
            // registered, so a handler that never decoded keeps failing as untested.
            HardwareInterruptDeliveries.Add((vector, handler));
        }
    }

    /// <summary>
    /// Dump-time completion of speculative discovery: retries every data-sourced candidate still
    /// pending on its trigger and evaluates every half-written far watched cell on the memory
    /// state as it is now. Called before the CFG snapshot so a handler whose bytes the program
    /// restored to their loaded values, or a far pointer completed late, still lands in the dump.
    /// </summary>
    public void CompleteSpeculativeDiscovery() => _cfgNodeFeeder.RetryAllPending();

    /// <summary>Builds the speculative discovery report, or null when exploration is disabled.</summary>
    internal SpeculativeDiscoveryReport? CreateDiscoveryReport() => _cfgNodeFeeder.CreateDiscoveryReport();

    private bool IsMachineInvocableVector(byte vector) =>
        _installedInterruptHandlers.HardwareVectorNumbers.Contains(vector)
        || _installedInterruptHandlers.ChainedVectorNumbers.Contains(vector)
        || MachineInvocableDosVectors.Contains(vector);

    /// <summary>
    /// Watches the four-byte IVT entry of every vector <see cref="ExploreInstalledHandler"/> can
    /// register: hardware vectors, chained vectors, and the DOS vectors the emulator routes to
    /// program code. A program that writes a handler directly into the table (no int 21h call)
    /// gets the same exploration as one that installs through AH=25h: each write re-evaluates the
    /// far pointer at the next instruction boundary and the new handler is explored with the
    /// writing instruction as trigger. The IVT always sits at physical 0, so watching can start at
    /// construction.
    /// </summary>
    private void WatchMachineInvocableVectorCells() {
        IEnumerable<byte> vectors = _installedInterruptHandlers.HardwareVectorNumbers
            .Concat(_installedInterruptHandlers.ChainedVectorNumbers)
            .Concat(MachineInvocableDosVectors);
        foreach (byte vector in vectors) {
            _cfgNodeFeeder.WatchedPointerCells.Watch((uint)vector * 4, 4,
                new WatchedPointerCells.WatchedCellDependent(
                    (value, trigger) => OnIvtVectorValue(vector, value, trigger)));
        }
    }

    private void OnIvtVectorValue(byte vector, uint value, CfgInstruction? trigger) {
        SegmentedAddress handler = new((ushort)(value >> 16), (ushort)value);
        if (_installedInterruptHandlers.IsInstalledHandler(handler)) {
            // The emulator's own installs write these cells too; their handlers are already
            // seeded known-safe and must not be explored again.
            return;
        }
        if (trigger is null || trigger.ExecutionAst is InterruptCallNode or CallbackNode) {
            // Only a program instruction that stores to memory is a real install: writes made
            // inside an emulated interrupt service or callback (the BIOS installs, DOS exec
            // recording a child's vectors, the int 21h AH=25h path the handler seam already
            // reports) would otherwise seed DOS bookkeeping as handlers.
            return;
        }
        ExploreInstalledHandler(vector, handler, trigger);
    }

    private void TryRegisterPendingEntryPoint(SegmentedAddress address) {
        CfgInstruction? node = _cfgNodeFeeder.NodeIndex.GetAtAddress(address)
            .FirstOrDefault(n => n.ContainingBlock is not null);
        if (node is not null) {
            RegisterEntryPoint(node);
            _pendingEntryPoints.Remove(address);
        }
    }

    private void OnSpeculativeSeedCreated(CfgInstruction node) {
        if (node.DiscoverySource == ExploreSource.CatalogueEntry
            || _pendingEntryPoints.Remove(node.Address)) {
            RegisterEntryPoint(node);
        }
    }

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