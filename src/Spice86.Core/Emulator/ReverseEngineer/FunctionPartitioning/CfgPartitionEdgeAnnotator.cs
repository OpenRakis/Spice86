namespace Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning;

using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Intermediate;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;

using System.Linq;

/// <summary>
/// Classifies inter-partition transfer records.
/// </summary>
internal sealed class CfgPartitionEdgeAnnotator {
    public List<CfgCodePartitionTransfer> CollectTransfers(
        CfgPartitionEdgeIndex edgeIndex,
        Dictionary<CfgBlock, CfgCodePartition> partitionByBlock) {
        EdgeAnnotationIndex index = new(edgeIndex.EdgeRecords, partitionByBlock);
        List<CfgCodePartitionTransfer> transfers = new();
        foreach (CfgPartitionEdgeRecord edge in edgeIndex.EdgeRecords) {
            CfgCodePartition sourcePartition = partitionByBlock[edge.SourceBlock];
            CfgCodePartition targetPartition = partitionByBlock[edge.TargetBlock];
            CfgCodePartitionTransferKind transferKind = ClassifyPartitionExit(edge, index, sourcePartition);
            // A dynamic return leaves the method even when it goes to an entry of the same one.
            if (sourcePartition.Id == targetPartition.Id && transferKind != CfgCodePartitionTransferKind.DynamicReturn) {
                continue;
            }
            CfgCodePartitionTransfer transfer = new() {
                FromPartition = sourcePartition,
                ToPartition = targetPartition,
                FromNode = edge.SourceNode,
                TargetNode = edge.TargetNode,
                SuccessorType = edge.SuccessorType,
                Kind = transferKind,
                CallContinuationNode = transferKind == CfgCodePartitionTransferKind.CallOut
                    ? index.FindCallContinuation(edge)?.TargetNode
                    : null
            };
            transfers.Add(transfer);
        }

        return transfers
            .OrderBy(transfer => transfer.FromPartition.Id)
            .ThenBy(transfer => transfer.ToPartition.Id)
            .ThenBy(transfer => transfer.FromBlock.Id)
            .ThenBy(transfer => transfer.ToBlock.Id)
            .ThenBy(transfer => transfer.Kind)
            .ToList();
    }

    private static CfgCodePartitionTransferKind ClassifyPartitionExit(
        CfgPartitionEdgeRecord edge,
        EdgeAnnotationIndex index,
        CfgCodePartition returningPartition) {
        if (edge.Kind == ClassifiedEdgeKind.Call) {
            return CfgCodePartitionTransferKind.CallOut;
        }
        if (edge.Kind == ClassifiedEdgeKind.CpuFault) {
            return CfgCodePartitionTransferKind.CpuFault;
        }
        if (edge.Kind == ClassifiedEdgeKind.ReturnJump) {
            return CfgCodePartitionTransferKind.DynamicReturn;
        }
        if (edge.Kind == ClassifiedEdgeKind.RetTarget) {
            // Only CallContinuation qualifies: MisalignedCallContinuation means the ret
            // did not land at the call's next instruction, so the pair cannot be represented
            // as a balanced C# call/return.
            return index.HasMatchingCallContinuation(edge, returningPartition, ClassifiedEdgeKind.CallContinuation)
                ? CfgCodePartitionTransferKind.AlignedReturn
                : CfgCodePartitionTransferKind.DynamicReturn;
        }
        return CfgCodePartitionTransferKind.CrossPartitionFlow;
    }

}
