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
internal sealed class IrControlTransfers {
    private readonly CfgGeneratorContext _context;
    private readonly Dictionary<string, MethodPlan> _methodsByName;

    /// <summary>The methods each method goes to by its exits, by name. Returns and faults are not in it.</summary>
    private readonly ILookup<string, string> _jumpTargets;

    /// <summary>Reads the exits of all <paramref name="methods"/>, whose IR must be final.</summary>
    public IrControlTransfers(CfgGeneratorContext context, IReadOnlyList<PreparedMethod> methods) {
        _context = context;
        _methodsByName = methods.ToDictionary(method => method.Method.MethodName, method => method.Method);
        _jumpTargets = methods
            .SelectMany(method => ExitsOf(method).SelectMany(JumpsOf)
                .Select(jump => jump.TargetMethod).OfType<string>().Distinct()
                .Select(target => (Source: method.Method.MethodName, Target: target)))
            .ToLookup(jump => jump.Source, jump => jump.Target);
    }

    /// <summary>The transfers of <paramref name="method"/>, by source address, then target address.</summary>
    public IReadOnlyList<ControlTransferManifest> Of(PreparedMethod method) =>
        ExitsOf(method)
            .SelectMany(exit => ReturnsOf(exit).Concat(JumpsOf(exit)))
            .Concat(IrAstChildren.Descendants(method.Body)
                .OfType<CpuFaultTryCatchNode>()
                .SelectMany(fault => fault.Handlers.Select(handler => Transfer(ControlTransferKind.CpuFault,
                    fault.FaultingInstruction, handler.MethodName, handler.Handler))))
            .Distinct()
            .OrderBy(transfer => (transfer.Segment, transfer.Offset))
            .ThenBy(transfer => (transfer.TargetSegment, transfer.TargetOffset))
            .ThenBy(transfer => transfer.Kind)
            .ToList();

    private static IEnumerable<IrExit> ExitsOf(PreparedMethod method) =>
        method.IrMethod.Blocks.Select(block => block.Terminator).OfType<IrExit>();

    private IEnumerable<ControlTransferManifest> ReturnsOf(IrExit exit) {
        if (exit.Transfer is not (InterruptReturnNode or ReturnNode { Value: ProcedureReturnHelperNode })
            || exit.Origin is not CfgInstruction instruction) {
            return [];
        }
        return _context.GetSuccessorEdges(instruction, InstructionSuccessorType.Normal)
            .Where(LandsElsewhere)
            .Select(edge => Transfer(ControlTransferKind.ReturnElsewhere, instruction.Address,
                MethodNameOf(edge.Target), edge.Target.Address));
    }

    private IEnumerable<ControlTransferManifest> JumpsOf(IrExit exit) {
        SegmentedAddress source = exit.Origin.Address;
        switch (exit.Transfer) {
            case FailAsUntestedNode
                when exit.Origin is CfgInstruction { IsJump: true } instruction && IsComputedJump(instruction)
                    && _context.GetSuccessorEdges(instruction, InstructionSuccessorType.Normal).Count == 0:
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
            .Any(call => _context.TryResolveEdge(call, InstructionSuccessorType.CallToReturn,
                    edge.Target.Address) is not null
                && CalleeReaches(call, MethodNameOf(edge.Source)));

    /// <summary>Whether a method that <paramref name="call"/> runs is <paramref name="returning"/> or goes to it
    /// by jumps. A faulting instruction returned to by its handler counts as a call of the handler.</summary>
    private bool CalleeReaches(CfgInstruction call, string returning) =>
        _context.GetSuccessorEdges(call,
                call.IsCall ? InstructionSuccessorType.Normal : InstructionSuccessorType.CpuFault)
            .Any(callee => DepthFirstSearch.CanReach(MethodNameOf(callee.Target), returning,
                method => _jumpTargets[method]));

    private string MethodNameOf(ICfgNode node) => _context.GetMethodName(_context.GetPartition(node));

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
