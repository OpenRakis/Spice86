namespace Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction.ControlFlow;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Intermediate;

using System.Linq;

/// <summary>
/// Builds instruction-level partition edge records from included CFG blocks.
/// </summary>
internal sealed class CfgPartitionEdgeCollector {
    public List<CfgPartitionEdgeRecord> Collect(Dictionary<int, CfgBlock> blocksById) {
        List<CfgPartitionEdgeRecord> edgeRecords = new();
        HashSet<EdgeIdentity> seen = new();
        foreach (CfgBlock block in CfgPartitionOrdering.BlocksByAddressAndId(blocksById.Values)) {
            foreach (ICfgNode node in block.Instructions) {
                if (node is CfgInstruction instruction) {
                    AddInstructionEdges(blocksById, edgeRecords, seen, block, instruction);
                } else {
                    AddUntypedNodeEdges(blocksById, edgeRecords, seen, block, node);
                }
            }
        }
        return edgeRecords;
    }

    private static void AddInstructionEdges(
        Dictionary<int, CfgBlock> blocksById,
        List<CfgPartitionEdgeRecord> edgeRecords,
        HashSet<EdgeIdentity> seen,
        CfgBlock sourceBlock,
        CfgInstruction instruction) {
        foreach (KeyValuePair<InstructionSuccessorType, ISet<ICfgNode>> entry in instruction.SuccessorsPerType) {
            foreach (ICfgNode target in entry.Value) {
                CfgBlock? targetBlock = target.ContainingBlock;
                if (targetBlock == null || !blocksById.ContainsKey(targetBlock.Id)) {
                    continue;
                }
                ClassifiedEdgeKind kind = ClassifyInstructionEdge(instruction, entry.Key, target);
                AddEdgeRecord(edgeRecords, seen, sourceBlock, targetBlock, instruction, target, entry.Key, kind);
            }
        }
    }

    private static void AddUntypedNodeEdges(
        Dictionary<int, CfgBlock> blocksById,
        List<CfgPartitionEdgeRecord> edgeRecords,
        HashSet<EdgeIdentity> seen,
        CfgBlock sourceBlock,
        ICfgNode node) {
        foreach (ICfgNode target in node.Successors) {
            CfgBlock? targetBlock = target.ContainingBlock;
            if (targetBlock == null || !blocksById.ContainsKey(targetBlock.Id)) {
                continue;
            }
            AddEdgeRecord(edgeRecords, seen, sourceBlock, targetBlock, node, target, InstructionSuccessorType.Normal,
                ClassifiedEdgeKind.FallthroughOrInternal);
        }
    }

    private static ClassifiedEdgeKind ClassifyInstructionEdge(CfgInstruction instruction,
        InstructionSuccessorType successorType, ICfgNode target) {
        if (successorType == InstructionSuccessorType.Normal
            && instruction.ExecutionAst is CallbackNode
            && target.Address != instruction.NextInMemoryAddress32.ToSegmentedAddress()) {
            // A callback that moved CS:IP resumes a fresh execution context (an EXEC child's
            // entry, a terminate's resume landing): the target is not this activation's code.
            return ClassifiedEdgeKind.CallbackMovedTarget;
        }
        if (successorType == InstructionSuccessorType.Normal && IsIntoFallthroughToContinuation(instruction, target)) {
            return ClassifiedEdgeKind.FallthroughOrInternal;
        }
        return (instruction.IsCall, instruction.IsReturn, instruction.IsJump, successorType) switch {
            (_, _, _, InstructionSuccessorType.CpuFault) => ClassifiedEdgeKind.CpuFault,
            (true, _, _, InstructionSuccessorType.Normal) => ClassifiedEdgeKind.Call,
            (true, _, _, InstructionSuccessorType.CallToReturn) => ClassifiedEdgeKind.CallContinuation,
            (true, _, _, InstructionSuccessorType.CallToMisalignedReturn) => ClassifiedEdgeKind.MisalignedCallContinuation,
            (true, _, _, InstructionSuccessorType.CallToRedirectedReturn) => ClassifiedEdgeKind.RedirectedCallContinuation,
            (_, true, _, InstructionSuccessorType.Normal) when instruction.ReturnJumpTargets.Contains(target.Address)
                => ClassifiedEdgeKind.ReturnJump,
            (_, true, _, InstructionSuccessorType.Normal) => ClassifiedEdgeKind.RetTarget,
            (_, _, true, InstructionSuccessorType.Normal) => ClassifiedEdgeKind.Jump,
            _ => ClassifiedEdgeKind.FallthroughOrInternal,
        };
    }

    /// <summary>
    /// Whether a Normal edge is the fallthrough of an <c>into</c> whose interrupt also returned to
    /// <paramref name="target"/>: the target is then code of this activation, not the entry of a callee.
    /// </summary>
    private static bool IsIntoFallthroughToContinuation(CfgInstruction instruction, ICfgNode target) =>
        instruction.IsConditionalCall
        && target.Address == instruction.NextInMemoryAddress32.ToSegmentedAddress()
        && instruction.SuccessorsPerType.TryGetValue(InstructionSuccessorType.CallToReturn, out ISet<ICfgNode>? continuations)
        && continuations.Contains(target);

    private static void AddEdgeRecord(
        List<CfgPartitionEdgeRecord> edgeRecords,
        HashSet<EdgeIdentity> seen,
        CfgBlock sourceBlock,
        CfgBlock targetBlock,
        ICfgNode sourceNode,
        ICfgNode targetNode,
        InstructionSuccessorType successorType,
        ClassifiedEdgeKind kind) {
        EdgeIdentity identity = new(sourceBlock.Id, targetBlock.Id, sourceNode.Id, targetNode.Id, successorType, kind);
        if (!seen.Add(identity)) {
            return;
        }
        edgeRecords.Add(new CfgPartitionEdgeRecord(sourceBlock, targetBlock, sourceNode, targetNode, successorType, kind));
    }

    private readonly record struct EdgeIdentity(
        int SourceBlockId,
        int TargetBlockId,
        int SourceNodeId,
        int TargetNodeId,
        InstructionSuccessorType SuccessorType,
        ClassifiedEdgeKind Kind);
}
