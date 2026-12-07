namespace Spice86.Core.Emulator.StateSerialization.CfgReload;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionExecutor.Expressions;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.ReverseEngineer;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Utils;

using System.Globalization;
using System.Linq;

/// <summary>
/// Reloads a previously dumped CFG instruction graph into live emulator state. Must run after CPU /
/// memory state load and <b>before</b> <c>CfgCpu.SignalEntry</c>, so resumed execution reconnects to
/// the reloaded graph instead of building a disconnected one.
///
/// Blocks are loaded directly from the dump (not re-derived through the linker), and instruction-level
/// edges are restored by directly populating each node's successor/predecessor sets and refreshing its
/// cache. Neither path invokes <c>NodeLinker.ReconcileBlockAtEdge</c>.
///
/// Liveness is deliberately NOT restored here: reloaded instructions start non-live. The live state of
/// a node is coupled to its membership in <c>CurrentInstructions</c> and to its memory-write
/// breakpoints, and <c>CurrentInstructions.SetAsCurrent</c> is the only thing that establishes all
/// three together. Marking a node live here without that coupling would create a live-but-unbreakpointed
/// node that self-modifying-code detection could never evict. Instead, reloaded instructions are
/// registered in <c>PreviousInstructions</c> only; the first time execution reaches one, the feeder
/// matches it against memory and promotes it via <c>SetAsCurrent</c> (live + breakpoint together).
/// </summary>
internal sealed class CfgGraphReloader {
    private readonly State _state;
    private readonly ExecutionContextManager _executionContextManager;
    private readonly InstructionsFeeder _instructionsFeeder;
    private readonly PreviousInstructions _previousInstructions;
    private readonly SequentialIdAllocator _idAllocator;
    private readonly CfgNodeExecutionCompiler _executionCompiler;
    private readonly CfgNodeIndex _nodeIndex;
    private readonly RecordedRunFacts _recordedRunFacts;
    private Dictionary<int, ICfgNode>? _nodesById;

    public CfgGraphReloader(CfgCpu cfgCpu, State state, CfgNodeExecutionCompiler executionCompiler, SequentialIdAllocator idAllocator,
        RecordedRunFacts recordedRunFacts) {
        _state = state;
        _executionCompiler = executionCompiler;
        _executionContextManager = cfgCpu.ExecutionContextManager;
        _instructionsFeeder = cfgCpu.CfgNodeFeeder.InstructionsFeeder;
        _previousInstructions = _instructionsFeeder.PreviousInstructions;
        _nodeIndex = cfgCpu.CfgNodeFeeder.NodeIndex;
        _idAllocator = idAllocator;
        _recordedRunFacts = recordedRunFacts;
    }

    /// <summary>
    /// The dump most recently passed to <see cref="Reload"/>.
    /// </summary>
    public CfgReloadDump? Dump { get; private set; }

    /// <summary>
    /// Reconstructs the graph described by <paramref name="dump"/> into live emulator state.
    /// </summary>
    public void Reload(CfgReloadDump dump) {
        Dump = dump;
        CfgNodeReconstructor reconstructor = new(_state, _executionCompiler);

        // 1. Materialize all nodes with their dumped ids, compile each, build the id -> node map.
        Dictionary<int, ICfgNode> nodesById = new();
        foreach (CfgReloadNodeInfo nodeInfo in dump.Nodes) {
            ICfgNode node = reconstructor.Reconstruct(nodeInfo);
            nodesById[nodeInfo.Id] = node;
            node.SetSpeculative(nodeInfo.Speculative == true);
        }

        // 2. Force every reconstructed observed instruction non-live (they are born live). Execution
        //    promotes them to live via CurrentInstructions.SetAsCurrent on first encounter, which is the
        //    only path that also installs the memory-write breakpoints required for self-modifying-code
        //    eviction. This must run BEFORE blocks are built so each block's non-live counter
        //    initializes correctly (CfgBlock reads IsLive on Append). Selectors are always live and
        //    carry no breakpoints, so they are left as-is. Speculative nodes are already non-live.
        foreach (CfgInstruction instruction in nodesById.Values.OfType<CfgInstruction>()) {
            instruction.SetLive(false);
        }

        // 3. Register all reconstructed instructions in the CfgNodeIndex (the index spans every node,
        //    observed and speculative, mirroring the live feeder path where ParseAndSetAsCurrent calls
        //    NodeIndex.Insert for observed nodes too). Observed instructions are additionally registered
        //    in PreviousInstructions (NOT CurrentInstructions) so resumed execution reuses reloaded
        //    nodes via memory matching instead of parsing anew. Speculative nodes stay out of both
        //    memory caches per the speculative invariant.
        foreach (CfgInstruction instruction in nodesById.Values.OfType<CfgInstruction>()) {
            _nodeIndex.Insert(instruction);
            if (!instruction.IsSpeculative) {
                _previousInstructions.AddInstructionInPrevious(instruction);
            }
        }

        // 4. Restore typed instruction-level edges.
        RestoreEdges(dump, nodesById);

        // 5. Build blocks directly from the dump.
        RestoreBlocks(dump, nodesById);

        // 6. Repopulate execution-context entry points from the dumped addresses.
        RestoreEntryPoints(dump, nodesById);

        // 7. Seed the live allocator past the highest reloaded id.
        _idAllocator.NextId = dump.IdAllocatorNext;

        // 8. Restore the poison set (addresses proven byte-unstable by prior runs).
        RestorePoisonSet(dump);

        _nodesById = nodesById;

        // 9. Restore the hardware interrupt deliveries recorded before the dump (absent in older dumps).
        RestoreHardwareInterruptDeliveries(dump);

        // 10. Merge the run facts the dump recorded into this run's record (absent in older dumps).
        MergeRecordedRunFacts(dump);

        // 11. LastExecuted / NodeToExecuteNextAccordingToGraph and the context stack stay reset (graph-only scope).
    }

    /// <summary>
    /// Rebuilds the call-return evidence index from the reloaded typed edges and re-runs the
    /// call-continuation rule on every reloaded call node, so continuations are wired again
    /// without re-executing the program, and marks every restored observed instruction for the
    /// anchor walk that runs at its first execution. Runs separately from <see cref="Reload"/> because the
    /// continuation pass decodes live memory: it must run only after the program image is loaded,
    /// which on the DI path happens after the graph restore itself.
    /// </summary>
    public void RebuildCallReturnEvidence() {
        if (_nodesById is not null) {
            _instructionsFeeder.RebuildCallReturnEvidence(_nodesById.Values);
        }
    }

    private void RestoreEdges(CfgReloadDump dump, Dictionary<int, ICfgNode> nodesById) {
        // Populate successor/predecessor sets for all edges first.
        foreach (CfgReloadEdgeInfo edge in dump.Edges) {
            ICfgNode from = ResolveNode(nodesById, edge.From);
            ICfgNode to = ResolveNode(nodesById, edge.To);
            from.Successors.Add(to);
            to.Predecessors.Add(from);
            if (from is CfgInstruction fromInstruction) {
                InstructionSuccessorType type = ParseSuccessorType(edge.Type);
                if (!fromInstruction.SuccessorsPerType.TryGetValue(type, out ISet<ICfgNode>? successorsForType)) {
                    successorsForType = new HashSet<ICfgNode>();
                    fromInstruction.SuccessorsPerType[type] = successorsForType;
                }
                successorsForType.Add(to);
            }
        }

        // Finalize successor state for ALL nodes, including terminators with zero outgoing edges.
        foreach (ICfgNode node in nodesById.Values) {
            FinalizeSuccessorState(node);
        }
    }

    /// <summary>
    /// Derives <c>UniqueSuccessor</c> / <c>CanHaveMoreSuccessors</c> from the restored
    /// <c>MaxSuccessorsCount</c> via the shared <see cref="SuccessorInvariant"/> (the same rule the live
    /// <c>NodeLinker</c> applies per edge), then refreshes the successor cache (instructions:
    /// <c>SuccessorsPerAddress</c>; selectors: <c>SuccessorsPerSignature</c>).
    /// </summary>
    private static void FinalizeSuccessorState(ICfgNode node) {
        SuccessorInvariant.Refresh(node);
        node.UpdateSuccessorCache();
    }

    private void RestoreBlocks(CfgReloadDump dump, Dictionary<int, ICfgNode> nodesById) {
        foreach (CfgReloadBlockInfo blockInfo in dump.Blocks) {
            if (blockInfo.Nodes.Length == 0) {
                throw new InvalidOperationException($"Reload block {blockInfo.Id} has no nodes");
            }
            ICfgNode entry = ResolveNode(nodesById, blockInfo.Nodes[0]);
            CfgBlock block = new(blockInfo.Id, entry);
            entry.ContainingBlock = block;
            for (int i = 1; i < blockInfo.Nodes.Length; i++) {
                ICfgNode node = ResolveNode(nodesById, blockInfo.Nodes[i]);
                block.Append(node);
                node.ContainingBlock = block;
            }
            block.IsDiscoveryComplete = blockInfo.DiscoveryComplete;
        }
    }

    private void RestoreEntryPoints(CfgReloadDump dump, Dictionary<int, ICfgNode> nodesById) {
        _executionContextManager.ExecutionContextEntryPoints.Clear();
        ILookup<SegmentedAddress, CfgInstruction> instructionsByAddress = nodesById.Values
            .OfType<CfgInstruction>()
            .ToLookup(instruction => instruction.Address);

        foreach (string entryPointAddress in dump.EntryPoints) {
            SegmentedAddress address = ReloadAddressParser.ParseOrThrow(entryPointAddress, "entry point");
            ISet<CfgInstruction> entries = new HashSet<CfgInstruction>(instructionsByAddress[address]);
            _executionContextManager.ExecutionContextEntryPoints[address] = entries;
        }
    }

    private static ICfgNode ResolveNode(Dictionary<int, ICfgNode> nodesById, int id) {
        if (!nodesById.TryGetValue(id, out ICfgNode? node)) {
            throw new InvalidOperationException($"Reload references unknown node id {id}");
        }
        return node;
    }

    private static InstructionSuccessorType ParseSuccessorType(string type) {
        if (!Enum.TryParse(type, out InstructionSuccessorType parsed)) {
            throw new InvalidOperationException($"Unknown instruction successor type '{type}'");
        }
        return parsed;
    }

    private void RestorePoisonSet(CfgReloadDump dump) {
        if (dump.PoisonedAddresses is null) {
            return;
        }
        foreach (string addressStr in dump.PoisonedAddresses) {
            SegmentedAddress address = ReloadAddressParser.ParseOrThrow(addressStr, "poisoned address");
            _nodeIndex.PoisonSet.Add(address);
        }
    }

    private void RestoreHardwareInterruptDeliveries(CfgReloadDump dump) {
        if (dump.HardwareInterruptDeliveries is null) {
            return;
        }
        foreach (string delivery in dump.HardwareInterruptDeliveries) {
            string[] split = delivery.Split('=', 2);
            if (split.Length != 2
                || !byte.TryParse(split[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte vector)) {
                throw new InvalidOperationException($"Could not parse reload hardware interrupt delivery '{delivery}'");
            }
            SegmentedAddress target = ReloadAddressParser.ParseOrThrow(split[1], "hardware interrupt delivery target");
            _executionContextManager.HardwareInterruptDeliveries.Add((vector, target));
        }
    }

    private void MergeRecordedRunFacts(CfgReloadDump dump) {
        foreach (string targetStr in dump.TerminateResumeTargets ?? []) {
            _recordedRunFacts.RecordTerminateResume(
                ReloadAddressParser.ParseOrThrow(targetStr, "terminate resume target"));
        }
        if (dump.ProgramSetCurrentPsp) {
            _recordedRunFacts.RecordProgramSetCurrentPsp();
        }
        if (dump.MouseUserSubroutineRegistered) {
            _recordedRunFacts.RecordMouseUserSubroutine();
        }
    }
}
