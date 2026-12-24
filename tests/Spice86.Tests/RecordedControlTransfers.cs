namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction.ControlFlow;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

/// <summary>
/// Compares the kinds and addresses of the control transfers of a manifest with the recorded control flow
/// graph. Every listed transfer is a recorded edge of that kind, and its methods hold its two instructions.
/// Every recorded edge that leaves a method is listed, except those of two-way jumps, which the generator can
/// prove never taken, and those of instructions that print nothing.
/// </summary>
internal static class RecordedControlTransfers {
    private readonly record struct Edge(ControlTransferKind Kind, SegmentedAddress Source, SegmentedAddress Target);

    public static void AssertInManifest(CfgPartitionedProgram program, GeneratedCodeManifest manifest, string key) {
        ILookup<string, string> methodsByAddress =
            manifest.AddressMap.ToLookup(entry => entry.Address, entry => entry.Method);
        HashSet<string> printed = manifest.AddressMap.Where(entry => entry.LastLine >= entry.FirstLine)
            .Select(entry => entry.Address).ToHashSet();
        HashSet<Edge> listed = [];
        foreach (GeneratedMethodManifest method in manifest.Methods) {
            foreach (ControlTransferManifest transfer in method.Transfers) {
                SegmentedAddress source = new(transfer.Segment, transfer.Offset);
                methodsByAddress[source.ToString()].Should().Contain(method.Name,
                    "{0} lists {1} in its method", key, transfer);
                if (transfer is not { TargetSegment: { } segment, TargetOffset: { } offset }) {
                    continue;
                }
                SegmentedAddress target = new(segment, offset);
                methodsByAddress[target.ToString()].Should().Contain(transfer.TargetMethod,
                    "{0} lists the method that holds the target of {1}", key, transfer);
                listed.Add(new Edge(transfer.Kind, source, target));
            }
        }

        Dictionary<ICfgNode, CfgCodePartition> partitions = program.Partitions
            .SelectMany(partition => partition.Blocks.SelectMany(block => block.Instructions)
                .Select(node => (node, partition)))
            .ToDictionary(pair => pair.node, pair => pair.partition);
        HashSet<SegmentedAddress> callReturns = partitions.Keys.OfType<CfgInstruction>()
            .Where(instruction => instruction.IsCall)
            .SelectMany(instruction => SuccessorsOf(instruction, InstructionSuccessorType.CallToReturn))
            .Select(target => target.Address).ToHashSet();
        HashSet<Edge> recorded = [];
        HashSet<Edge> required = [];
        foreach ((ICfgNode source, CfgCodePartition partition) in partitions) {
            foreach ((Edge edge, ICfgNode target) in EdgesOf(source)) {
                recorded.Add(edge);
                bool leaves = edge.Kind == ControlTransferKind.ReturnElsewhere
                    ? !callReturns.Contains(edge.Target)
                    : partitions.TryGetValue(target, out CfgCodePartition? other) && other != partition;
                if (leaves && !IsTwoWayJump(source) && printed.Contains(edge.Source.ToString())) {
                    required.Add(edge);
                }
            }
        }
        listed.Except(recorded).Should().BeEmpty("{0} lists only recorded edges, with their kind", key);
        required.Except(listed).Should().BeEmpty("{0} lists every recorded edge that leaves a method", key);
    }

    private static bool IsTwoWayJump(ICfgNode node) =>
        node is CfgInstruction { IsJump: true, StaticSuccessorAddresses.Count: > 1 };

    private static bool IsInto(CfgInstruction instruction) =>
        instruction.DisplayAst.Operation == InstructionOperation.INTO;

    private static IEnumerable<(Edge Edge, ICfgNode Target)> EdgesOf(ICfgNode source) {
        if (source is not CfgInstruction instruction) {
            return source.Successors.Select(target =>
                (new Edge(ControlTransferKind.CodeVariant, source.Address, target.Address), target));
        }
        return instruction.SuccessorsPerType
            .SelectMany(typed => typed.Value.Select(target => (Kind: KindOf(instruction, typed.Key, target), target)))
            .Where(edge => edge.Kind is not null)
            .Select(edge => (new Edge(edge.Kind ?? default, source.Address, edge.target.Address), edge.target));
    }

    /// <summary>The kind the edge is listed with, or <c>null</c> for the entry of a called method and for the
    /// landing of a fault handler, which the return of the handler goes to.</summary>
    private static ControlTransferKind? KindOf(CfgInstruction source, InstructionSuccessorType type, ICfgNode target) {
        bool isNext = target.Address == source.NextInMemoryAddress32.ToSegmentedAddress();
        if (type == InstructionSuccessorType.CpuFault) {
            return ControlTransferKind.CpuFault;
        }
        if (source.IsCall) {
            // The called method can start at the instruction after the call. An INTO that is not taken goes there
            // too, but does not call it.
            if (type == InstructionSuccessorType.Normal && !(isNext && IsInto(source))) {
                return null;
            }
            return isNext ? ControlTransferKind.CallContinuation : ControlTransferKind.CallReturnedElsewhere;
        }
        if (type != InstructionSuccessorType.Normal) {
            return null;
        }
        if (source.IsReturn) {
            return ControlTransferKind.ReturnElsewhere;
        }
        if (source.IsJump && !source.StaticSuccessorAddresses.Contains(target.Address)) {
            return ControlTransferKind.ComputedJump;
        }
        if (isNext && (!source.IsJump || IsTwoWayJump(source))) {
            return ControlTransferKind.FallThrough;
        }
        return source.ExecutionAst is CallbackNode ? ControlTransferKind.Callback : ControlTransferKind.Jump;
    }

    private static IEnumerable<ICfgNode> SuccessorsOf(CfgInstruction instruction, InstructionSuccessorType type) =>
        instruction.SuccessorsPerType.TryGetValue(type, out ISet<ICfgNode>? targets) ? targets : [];
}
