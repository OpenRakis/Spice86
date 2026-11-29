namespace Spice86.Core.Emulator.CPU.CfgCpu.Feeder;

using Microsoft.Extensions.Logging;

using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionExecutor.Expressions;
using Spice86.Core.Emulator.CPU.CfgCpu.Linker;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Parser;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.LoadableFile;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Memory;

using System.Linq;
using System.Runtime.CompilerServices;

using SequentialIdAllocator = Spice86.Shared.Utils.SequentialIdAllocator;

/// <summary>
/// Responsible for getting parsed instructions at a given address from memory.
/// Instructions are parsed only once per address, after that they are retrieved from a cache
/// Self modifying code is detected and supported.
/// If an instruction is modified and then put back in its original version, it is the original instance of the parsed instruction that will be returned for the address
/// Instructions can be replaced in the cache (see method ReplaceInstruction)
/// </summary>
public class InstructionsFeeder : IClearable {
    private readonly InstructionParser _instructionParser;
    private readonly SignatureReducer _signatureReducer;
    private readonly CfgNodeExecutionCompiler _executionCompiler;
    private readonly SpeculativeExplorer? _speculativeExplorer;
    private readonly SpeculativeReconciler? _speculativeReconciler;

    public InstructionsFeeder(EmulatorBreakpointsManager emulatorBreakpointsManager, IMemory memory, State cpuState,
        InstructionReplacerRegistry replacerRegistry, CfgNodeExecutionCompiler executionCompiler, SequentialIdAllocator idAllocator,
        NodeLinker? nodeLinker, ChangedMemoryMap changedMemoryMap,
        InstalledInterruptHandlers installedInterruptHandlers, InterruptVectorTable interruptVectorTable,
        FunctionCatalogue functionCatalogue, WatchedPointerCells watchedCells, ILogger loggerService) {
        _instructionParser = new(memory, cpuState, idAllocator);
        _executionCompiler = executionCompiler;
        CurrentInstructions = new(memory, emulatorBreakpointsManager, replacerRegistry);
        PreviousInstructions = new(memory, replacerRegistry);
        _signatureReducer = new(replacerRegistry);
        NodeIndex = new(replacerRegistry);
        if (nodeLinker is not null) {
            // Speculative exploration is enabled when a node linker is provided
            _speculativeExplorer = new(replacerRegistry, memory, _instructionParser, NodeIndex, nodeLinker, changedMemoryMap,
                installedInterruptHandlers, interruptVectorTable, functionCatalogue, watchedCells, cpuState, loggerService);
            SpeculativePromoter promoter = new(executionCompiler, CurrentInstructions, PreviousInstructions);
            SpeculativeReachabilityPruner pruner = new(replacerRegistry);
            _speculativeReconciler = new(promoter, pruner, _signatureReducer, NodeIndex);
        }
    }
    
    internal bool IsSpeculativeExplorationEnabled => _speculativeExplorer is not null;

    public CurrentInstructions CurrentInstructions { get; }
    public PreviousInstructions PreviousInstructions { get; }
    public CfgNodeIndex NodeIndex { get; }

    /// <summary>
    /// Seeds known-safe interrupt handler entry points for speculative exploration with
    /// continuation-following enabled. Each address is decoded speculatively (if not already
    /// in the index) and its full handler body is explored including post-call/int continuations.
    /// No-op when the speculative explorer is disabled.
    /// </summary>
    /// <param name="handlerAddresses">Entry addresses of emulator-installed interrupt handlers.</param>
    public void SeedKnownSafeHandlers(IReadOnlyList<SegmentedAddress> handlerAddresses) {
        if (_speculativeExplorer is null) {
            return;
        }
        foreach (SegmentedAddress entry in handlerAddresses) {
            _speculativeExplorer.SeedKnownSafe(entry);
        }
    }

    /// <summary>The registry writers of switchable call pointers report their targets to: the
    /// speculative explorer when enabled, a no-op registry otherwise.</summary>
    public ICallTargetRegistry CallTargetRegistry =>
        _speculativeExplorer is { } explorer ? explorer : ICallTargetRegistry.None;

    /// <summary>Forwards <see cref="SpeculativeExplorer.SpeculativeSeedCreated"/>: a speculative
    /// seed node just got a block, so subscribers can register it as a generation entry point.</summary>
    internal event Action<CfgInstruction>? SpeculativeSeedCreated {
        add {
            if (_speculativeExplorer is not null) {
                _speculativeExplorer.SpeculativeSeedCreated += value;
            }
        }
        remove {
            if (_speculativeExplorer is not null) {
                _speculativeExplorer.SpeculativeSeedCreated -= value;
            }
        }
    }

    /// <summary>
    /// Explores an interrupt handler the program just installed (through int 21h AH=25h) as an
    /// <see cref="ExploreSource.InterruptVector"/> candidate. Candidates still pending on
    /// <paramref name="trigger"/> were already retried at the start of this execution of the
    /// <c>int</c> node, which carries <see cref="CfgInstruction.HasDiscoveryDependents"/>. No-op
    /// when speculative exploration is disabled.
    /// </summary>
    internal void ExploreInstalledHandler(SegmentedAddress handler, CfgInstruction? trigger) {
        if (_speculativeExplorer is null) {
            return;
        }
        _speculativeExplorer.ExploreCandidates(trigger,
            [new DiscoveryCandidate(handler, null, InstructionSuccessorType.Normal, ExploreSource.InterruptVector)]);
    }

    /// <summary>
    /// Re-evaluates the speculative-site dependents an anchor carries (register values, pointer
    /// cells) with the pre-execution CPU state. Called once per execution of a node flagged
    /// <see cref="CfgInstruction.HasDiscoveryDependents"/>. No-op when speculative exploration is
    /// disabled.
    /// </summary>
    internal void EvaluateAnchorDependents(CfgInstruction anchor) =>
        _speculativeExplorer?.EvaluateAnchorDependents(anchor);

    /// <summary>
    /// Dump-time completion: retries every pending data-sourced candidate and evaluates every
    /// half-written far watched cell on the memory state as it is now. No-op when speculative
    /// exploration is disabled.
    /// </summary>
    internal void RetryAllPending() =>
        _speculativeExplorer?.RetryAllPending();

    /// <summary>Builds the speculative discovery report, or null when exploration is disabled.</summary>
    internal SpeculativeDiscoveryReport? CreateDiscoveryReport() =>
        _speculativeExplorer?.CreateDiscoveryReport();

    /// <summary>
    /// Rebuilds the speculative call-return evidence index after a CFG graph reload and re-runs the
    /// call-continuation rule on every reloaded call node. Also marks every restored observed
    /// instruction for an anchor walk at its first execution. No-op when speculative exploration is
    /// disabled.
    /// </summary>
    internal void RebuildCallReturnEvidence(IEnumerable<ICfgNode> nodes) =>
        _speculativeExplorer?.RebuildReturnEvidence(nodes);

    /// <summary>
    /// Called on every execution of an observed near indirect jmp/call through a word memory
    /// operand: retries its pending data-sourced candidates, and resolves the switch/call table it
    /// reads when a new target edge was just linked. No-op when speculative exploration is off.
    /// </summary>
    internal void ExploreIndirectTransfer(CfgInstruction transfer, bool newTargetEdge) =>
        _speculativeExplorer?.ExploreIndirectTransfer(transfer, newTargetEdge);

    /// <summary>Drops every cached callee write scan that visited the site address: a newly
    /// observed target of an indirect call or jump may have changed the masks of the scans
    /// that crossed it. No-op when speculative exploration is off.</summary>
    internal void ForgetScansThrough(SegmentedAddress site) =>
        _speculativeExplorer?.ForgetScansThrough(site);

    /// <summary>Takes back the record-array targets of the site that contradict a target it just
    /// observed. No-op when speculative exploration is off.</summary>
    internal void RetractContradictedRecordTargets(CfgInstruction site) =>
        _speculativeExplorer?.RetractContradictedRecordTargets(site);

    /// <summary>The per-callee record of registers given back unchanged on observed balanced
    /// returns. Null when speculative exploration is disabled.</summary>
    internal ObservedCallPreservation? ObservedCallPreservation => _speculativeExplorer?.CallPreservation;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CfgInstruction GetInstructionFromMemory(SegmentedAddress address) {
        // Try to get instruction from cache that represents current memory state.
        CfgInstruction? current = CurrentInstructions.GetAtAddress(address);
        if (current != null) {
            return current;
        }

        // Instruction was not in cache.
        // Either it has never been parsed or it has been evicted from cache due to self modifying code.
        return GetFromPreviousOrParse(address);
    }

    private CfgInstruction GetFromPreviousOrParse(SegmentedAddress address) {
        // First try to see if it has been encountered before at this address instead of re-parsing.
        // Reason is we don't want several versions of the same instructions hanging around in the graph,
        // this would be bad for successors / predecessors management and self modifying code detection.
        // At this stage, we don't care about non-final fields.
        // Even if instruction existed before with different non-final field, we create a new instruction.
        // Reason is we don't want to deal with reducing fields here.
        CfgInstruction? previousMatching = PreviousInstructions.GetAtAddressIfMatchesMemory(address);
        if (previousMatching != null) {
            CurrentInstructions.SetAsCurrent(previousMatching);
            return previousMatching;
        }

        return ParseCheckingExistingSpeculative(address);
    }

    private CfgInstruction ParseCheckingExistingSpeculative(SegmentedAddress address) {
        if (_speculativeReconciler is null) {
            return ParseAndSetAsCurrent(address);
        }
        CfgInstruction? existingSpeculative = NodeIndex.GetAtAddress(address)
            .FirstOrDefault(n => n.IsSpeculative);
        if (existingSpeculative is null) {
            return ParseAndSetAsCurrent(address);
        }
        // Light parse only for signature comparison — avoids SignatureReducer fan-out
        // and discards the node cheaply on the fast path (promotion).
        CfgInstruction parsed = _instructionParser.ParseInstructionAt(address);
        // Reconcile against the speculative variant whose final signature matches the live bytes.
        // Self-modified code can leave several speculative variants (different opcodes) at one
        // address; reconciling an arbitrary one would sweep it and permanently poison the address on
        // a signature mismatch even when a sibling variant matches memory. When no variant matches
        // the live bytes it is a genuine divergence, so the arbitrary variant is kept and the
        // mismatch sweeps and poisons the address as before.
        CfgInstruction? matchingSpeculative = NodeIndex.GetAtAddressMatchingFinalSignature(address, parsed.SignatureFinal);
        if (matchingSpeculative is { IsSpeculative: true }) {
            existingSpeculative = matchingSpeculative;
        }
        if (_speculativeReconciler.Reconcile(existingSpeculative, parsed, address) is { } observed) {
            // A promoted speculative node is now observed too: give it the same anchored walk a
            // freshly parsed instruction gets so it can claim discovery dependents on the
            // speculative paths it opens.
            _speculativeExplorer?.ExploreFrom(observed);
            return observed;
        }
        // Signatures differ: run the full uniqueness check (signature reduction against
        // previous instructions) so we reuse an existing node when possible.
        CfgInstruction live = ReduceAgainstPrevious(parsed, address);
        CommitObserved(live);
        return live;
    }

    /// <summary>
    /// Reconciles a stale speculative node that the graph wants to execute against the live
    /// instruction parsed from memory. This is the graph-driven counterpart to the promote-on-parse
    /// path in <see cref="ParseCheckingExistingSpeculative"/>; both live here so reconciliation has a
    /// single owning class rather than being split between the two feeders.
    /// Returns the observed survivor the caller must execute when the node was reconciled and
    /// promoted; <c>null</c> when it was swept, diverged, or speculation is disabled and the caller
    /// should use the live node instead.
    /// </summary>
    public CfgInstruction? TryReconcileStaleSpeculativeNode(CfgInstruction speculativeGraphNode, CfgInstruction liveInstruction) {
        // GetInstructionFromMemory already reconciled the memory-matching variant at this address on
        // its way here. Only reconcile when this specific variant survived that pass (still indexed);
        // otherwise it was already resolved and there is nothing left to do.
        if (_speculativeReconciler is null || !NodeIndex.Contains(speculativeGraphNode)) {
            return null;
        }
        return _speculativeReconciler.Reconcile(speculativeGraphNode, liveInstruction, liveInstruction.Address);
    }
    internal CfgInstruction ParseAndSetAsCurrent(SegmentedAddress address) {
        CfgInstruction parsed = ParseEnsuringUnique(address);
        CommitObserved(parsed);
        _speculativeExplorer?.ExploreFrom(parsed);
        return parsed;
    }

    private void CommitObserved(CfgInstruction instruction) {
        _executionCompiler.Compile(instruction);
        CurrentInstructions.SetAsCurrent(instruction);
        PreviousInstructions.AddInstructionInPrevious(instruction);
        NodeIndex.Insert(instruction);
    }

    internal CfgInstruction ParseEnsuringUnique(SegmentedAddress address) {
        CfgInstruction parsed = _instructionParser.ParseInstructionAt(address);
        return ReduceAgainstPrevious(parsed, address);
    }

    private CfgInstruction ReduceAgainstPrevious(CfgInstruction parsed, SegmentedAddress address) {
        HashSet<CfgInstruction>? previousSet = PreviousInstructions.GetAtAddress(address);
        if (previousSet != null) {
            foreach (CfgInstruction existing in previousSet) {
                CfgInstruction? reduced = _signatureReducer.ReduceToOne(parsed, existing);
                if (reduced != null) {
                    return reduced;
                }
            }
        }
        return parsed;
    }

    /// <summary>
    /// Clears all internal state in both current and previous instruction caches.
    /// </summary>
    public void Clear() {
        CurrentInstructions.Clear();
        PreviousInstructions.Clear();
    }
}