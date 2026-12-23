namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction.ControlFlow;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Value.Constant;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ast;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model.Plan;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Core.Emulator.ReverseEngineer.Graph;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

/// <summary>
/// Lists where control leaves a method other than by a call or a return to its caller, for the manifest. It
/// reads the exits of the final IR and the fault handlers of the body, which are what the printer prints.
/// </summary>
internal sealed class IrControlTransfers(CfgGeneratorContext context, GenerationPlan plan) {
    private readonly Dictionary<string, MethodPlan> _methodsByName =
        plan.Methods.ToDictionary(method => method.MethodName);

    private readonly ILookup<CfgCodePartition, CfgCodePartition> _flowTargets = context.Program.Transfers
        .Where(transfer => transfer.Kind is CfgCodePartitionTransferKind.CrossPartitionFlow
            or CfgCodePartitionTransferKind.CyclicCrossPartitionFlow)
        .ToLookup(transfer => transfer.FromPartition, transfer => transfer.ToPartition);

    /// <summary>The transfers of <paramref name="method"/>, by source address, then target address.</summary>
    public IReadOnlyList<ControlTransferManifest> Of(PreparedMethod method) =>
        method.IrMethod.Blocks
            .Select(block => block.Terminator)
            .OfType<IrExit>()
            .SelectMany(TransfersOf)
            .Concat(IrAstChildren.Descendants(method.Body)
                .OfType<CpuFaultTryCatchNode>()
                .SelectMany(fault => fault.Handlers.Select(handler => Transfer(ControlTransferKind.CpuFault,
                    fault.FaultingInstruction, handler.MethodName, handler.Handler))))
            .Distinct()
            .OrderBy(transfer => (transfer.Segment, transfer.Offset))
            .ThenBy(transfer => (transfer.TargetSegment, transfer.TargetOffset))
            .ThenBy(transfer => transfer.Kind)
            .ToList();

    private IEnumerable<ControlTransferManifest> TransfersOf(IrExit exit) {
        SegmentedAddress source = exit.Origin.Address;
        switch (exit.Transfer) {
            case InterruptReturnNode or ReturnNode { Value: ProcedureReturnHelperNode }
                when exit.Origin is CfgInstruction instruction:
                return context.GetSuccessorEdges(instruction, InstructionSuccessorType.Normal)
                    .Where(LandsElsewhere)
                    .Select(edge => Transfer(ControlTransferKind.ReturnElsewhere, source,
                        context.GetMethodName(context.GetPartition(edge.Target)), edge.Target.Address));
            case FailAsUntestedNode
                when exit.Origin is CfgInstruction { IsJump: true } instruction && IsComputedJump(instruction)
                    && context.GetSuccessorEdges(instruction, InstructionSuccessorType.Normal).Count == 0:
                return [new ControlTransferManifest(ControlTransferKind.ComputedJump, source.Segment,
                    source.Offset, null, null, null)];
            case CyclicJumpNode cyclic:
                return [TransferToEntry(exit.Origin, cyclic.MethodName, cyclic.LoadOffset)];
            case ReturnNode { Value: MethodCallNode call } when IrAstChildren.IsGeneratedMethodTransfer(call):
                if (_methodsByName.ContainsKey(call.MethodName)) {
                    int loadOffset = call.Arguments is [OffsetLiteralNode literal] ? literal.Value : 0;
                    return [TransferToEntry(exit.Origin, call.MethodName, loadOffset)];
                }
                // A helper that runs methods it takes as arguments, such as RunInternalProgramChild.
                return call.Arguments.OfType<MethodGroupNode>()
                    .Select(group => TransferToEntry(exit.Origin, group.MethodName, group.LoadOffset));
            default:
                return [];
        }
    }

    /// <summary>Whether the return edge lands where no call expects its return. A call before the landing
    /// expects it only when the called method can go to the returning one without another call.</summary>
    private bool LandsElsewhere(ResolvedCfgEdge edge) =>
        edge.PartitionTransferKind == CfgCodePartitionTransferKind.DynamicReturn
        || !edge.Target.Predecessors.OfType<CfgInstruction>()
            .Any(call => context.TryResolveEdge(call, InstructionSuccessorType.CallToReturn,
                    edge.Target.Address) is not null
                && CalleeReaches(call, context.GetPartition(edge.Source)));

    /// <summary>Whether a method that <paramref name="call"/> runs is <paramref name="returning"/> or goes to it
    /// by jumps. A faulting instruction returned to by its handler counts as a call of the handler.</summary>
    private bool CalleeReaches(CfgInstruction call, CfgCodePartition returning) =>
        context.GetSuccessorEdges(call,
                call.IsCall ? InstructionSuccessorType.Normal : InstructionSuccessorType.CpuFault)
            .Any(callee => DepthFirstSearch.CanReach(context.GetPartition(callee.Target), returning,
                partition => _flowTargets[partition]));

    private ControlTransferManifest TransferToEntry(ICfgNode source, string methodName, int loadOffset) {
        MethodPlan target = _methodsByName[methodName];
        SegmentedAddress address = loadOffset == 0
            ? target.PrimaryEntry.Address
            // The primary entry is entered with 0, so another entry can have its offset in another segment.
            : target.Entries.Skip(1).First(entry => entry.Address.Offset == loadOffset).Address;
        return Transfer(KindOf(source, address), source.Address, methodName, address);
    }

    private static ControlTransferManifest Transfer(ControlTransferKind kind, SegmentedAddress source,
        string targetMethod, SegmentedAddress target) =>
        new(kind, source.Segment, source.Offset, targetMethod, target.Segment, target.Offset);

    private static ControlTransferKind KindOf(ICfgNode source, SegmentedAddress target) {
        if (source is not CfgInstruction instruction) {
            return ControlTransferKind.CodeVariant;
        }
        bool isNext = target == instruction.NextInMemoryAddress32.ToSegmentedAddress();
        if (instruction.IsCall) {
            return isNext ? ControlTransferKind.CallContinuation : ControlTransferKind.CallReturnedElsewhere;
        }
        if (instruction.ExecutionAst is CallbackNode && !isNext) {
            return ControlTransferKind.Callback;
        }
        bool canFallThrough = !instruction.IsJump
            || IrAstChildren.Descendants(instruction.ExecutionAst).OfType<MoveIpNextNode>().Any();
        if (isNext && canFallThrough) {
            return ControlTransferKind.FallThrough;
        }
        return IsComputedJump(instruction) ? ControlTransferKind.ComputedJump : ControlTransferKind.Jump;
    }

    private static bool IsComputedJump(CfgInstruction instruction) =>
        IrAstChildren.Descendants(instruction.ExecutionAst).Any(node => node switch {
            JumpNearNode jump => jump.Ip is not ConstantNode,
            JumpFarNode jump => jump.TargetAddress.Segment is not ConstantNode
                || jump.TargetAddress.Offset is not ConstantNode,
            _ => false
        });
}
