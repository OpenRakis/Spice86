namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Operations;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Value;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.Registers;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ast;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

using static Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ast.CodeGenerationAst;

/// <summary>
/// Decides how to jump from one place to another in the generated code. Given a CFG edge (source → target),
/// it picks the right C# mechanism: a <c>goto</c> within the same method, a <c>return OtherMethod(...)</c>
/// for cross-partition flow, or a cyclic-flow dispatcher bounce. It only produces code-generation nodes — the
/// actual writing to source text happens elsewhere.
/// </summary>
internal sealed class TransferEmitter(CfgGeneratorContext context) {
    private readonly object _detoursBeforeReturnLock = new();
    private readonly Dictionary<(SegmentedAddress ExpectedReturn, MethodGroupNode? Target), DetourBeforeReturnListNode> _detoursBeforeReturn = [];

    /// <summary>The detours before return of every generated call site, keyed by the site's expected
    /// return address and callee (<c>null</c> for interrupt calls); the wiring constructor arms them
    /// with <c>DefineDetoursBeforeReturn</c>.</summary>
    internal IReadOnlyDictionary<(SegmentedAddress ExpectedReturn, MethodGroupNode? Target), DetourBeforeReturnListNode> DetoursBeforeReturn => _detoursBeforeReturn;

    /// <summary>Records the detours of the call site expecting to return to
    /// <paramref name="expectedReturn"/> through <paramref name="target"/>; recording the same pair
    /// twice with the same arms is a no-op.</summary>
    /// <exception cref="InvalidOperationException">Two records for the same return address and callee
    /// observed different detours.</exception>
    internal void RecordDetoursBeforeReturn(SegmentedAddress expectedReturn, MethodGroupNode? target, DetourBeforeReturnListNode? detours) {
        if (detours is null) {
            return;
        }
        (SegmentedAddress, MethodGroupNode?) key = (expectedReturn, target);
        lock (_detoursBeforeReturnLock) {
            if (_detoursBeforeReturn.TryGetValue(key, out DetourBeforeReturnListNode? existing)) {
                if (!existing.Arms.SequenceEqual(detours.Arms)) {
                    throw new InvalidOperationException(
                        $"Two call sites returning to {expectedReturn} observed different detour tables.");
                }
                return;
            }
            _detoursBeforeReturn[key] = detours;
        }
    }

    /// <summary>
    /// The transfer along <paramref name="edge"/>: a <c>goto</c> inside the method, a partition return, or a
    /// cyclic-flow bounce. A transfer that crosses a segment is preceded by a CS assignment, so the target
    /// runs with the CS the CPU would have. CPU fault edges never come here: <see cref="CpuFaultWrapper"/> lowers them through <see cref="FaultHandler"/>.
    /// </summary>
    /// <param name="edge">The CFG edge to transfer along.</param>
    /// <param name="allowCallOutContinuation">Whether a call-out edge may be lowered as a partition return (a call continuation).</param>
    /// <param name="csHoldsTarget">Whether the generated code already checked that CS holds the target segment, so no CS assignment is needed.</param>
    public IVisitableAstNode Emit(ResolvedCfgEdge edge, bool allowCallOutContinuation = false, bool csHoldsTarget = false) {
        IVisitableAstNode transfer = EmitWithoutCs(edge, allowCallOutContinuation);
        if (csHoldsTarget || edge.Source.Address.Segment == edge.Target.Address.Segment) {
            return transfer;
        }
        BinaryOperationNode setCs = new(DataType.UINT16,
            new SegmentRegisterNode((int)SegmentRegisterIndex.CsIndex), BinaryOperation.ASSIGN,
            new SegmentVariableNode(edge.Target.Address.Segment));
        return Sequence(setCs, transfer);
    }

    private IVisitableAstNode EmitWithoutCs(ResolvedCfgEdge edge, bool allowCallOutContinuation) {
        CfgCodePartition sourcePartition = context.GetPartition(edge.Source);
        CfgCodePartition targetPartition = context.GetPartition(edge.Target);
        if (ReferenceEquals(sourcePartition, targetPartition)) {
            return new GotoNode(new CfgNodeGotoTarget(edge.Target));
        }

        CfgCodePartitionTransfer? transfer = context.FindTransfer(edge);
        if (transfer is null) {
            throw new NotSupportedException($"Missing partition transfer metadata for edge {edge.Source.Address} -> {edge.Target.Address}.");
        }

        string methodName = context.GetMethodName(targetPartition);
        int loadOffset = context.GetEntryLoadOffset(targetPartition, edge.Target);
        bool singleEntry = context.GetEntries(targetPartition).Count == 1;
        switch (transfer.Kind) {
            case CfgCodePartitionTransferKind.CrossPartitionFlow:
                return PartitionReturn(methodName, loadOffset, singleEntry);
            case CfgCodePartitionTransferKind.CyclicCrossPartitionFlow:
                return new CyclicJumpNode(methodName, loadOffset, singleEntry);
            case CfgCodePartitionTransferKind.CallOut:
                if (allowCallOutContinuation) {
                    return PartitionReturn(methodName, loadOffset, singleEntry);
                }
                throw new NotSupportedException($"Call-out transfer from {edge.Source.Address} to {edge.Target.Address} must be lowered through a generated call helper.");
            case CfgCodePartitionTransferKind.AlignedReturn:
            case CfgCodePartitionTransferKind.DynamicReturn:
                throw new NotSupportedException($"Return transfer from {edge.Source.Address} to {edge.Target.Address} must be lowered through a generated return helper.");
            default:
                throw new NotSupportedException($"Partition transfer kind {transfer.Kind} from {edge.Source.Address} to {edge.Target.Address} is not implemented yet.");
        }
    }

    /// <summary>
    /// Lowers the fallthrough of a non-terminating instruction or callback: its observed <see cref="InstructionSuccessorType.Normal"/> successor at the next address in memory, or a <c>FailAsUntested</c> throw when discovery never observed it falling through (it only faulted, or discovery stopped on it).
    /// A callback whose handler moved CS:IP elsewhere (DOS EXEC, terminate) also has <see cref="InstructionSuccessorType.Normal"/> successors at those targets; those are dispatched over by the callback lowering itself, and this fallthrough is what runs when the handler kept CS:IP at the callback.
    /// </summary>
    public IVisitableAstNode EmitFallthroughIfNeeded(CfgInstruction source) {
        if (source.UniqueSuccessor is not null) {
            return Emit(new ResolvedCfgEdge(source, source.UniqueSuccessor, InstructionSuccessorType.Normal,
                context.FindTransfer(source, source.UniqueSuccessor, InstructionSuccessorType.Normal)?.Kind));
        }

        if (context.TryResolveEdge(source, InstructionSuccessorType.Normal,
                source.NextInMemoryAddress32.ToSegmentedAddress()) is ResolvedCfgEdge fallthrough) {
            return Emit(fallthrough);
        }
        return UntestedMessages.FallthroughAfter(source.Address);
    }

    /// <summary>
    /// Lowers a generated call helper using the statically-known expected return address, then lowers the
    /// observed post-call continuation. The helper (NearCall / FarCall) preserves emulated stack behavior and
    /// validates the actual return target against the pushed return address.
    /// </summary>
    public IVisitableAstNode EmitCallHelperAndContinuation(CallDistance distance, BitWidth width, CfgInstruction call, ResolvedCfgEdge calleeEdge, ushort? farCallTargetCs) {
        CallContinuation continuation = context.ResolveCallContinuation(call);
        MethodGroupNode function = FunctionReference(calleeEdge);
        DetourBeforeReturnListNode? detours = DetoursBeforeReturnList(calleeEdge, continuation);
        return CodeGenerationAst.Sequence(
            EmitCallWithRedirectedDispatch(call, continuation,
                CallHelper(distance, width, continuation.ExpectedReturnAddress, function, farCallTargetCs, true, continuation, detours),
                CallHelperReturnedElsewhere(distance, width, continuation.ExpectedReturnAddress, function, farCallTargetCs, continuation, detours)),
            EmitPostCallContinuation(call, continuation));
    }

    /// <summary>
    /// Builds the generated call-helper invocation shared by near and far call lowering:
    /// <c>Helper(returnSegment, 0xReturnOffset[, targetCs], function);</c>. A far call passes the
    /// callee segment as <paramref name="targetCs"/>; a near call leaves it <c>null</c> and the argument is
    /// omitted.
    /// </summary>
    public MethodCallNode CallHelper(CallDistance distance, BitWidth width, SegmentedAddress expectedReturn, MethodGroupNode function, ushort? targetCs,
        bool singleObservedTarget, CallContinuation continuation, DetourBeforeReturnListNode? detours) {
        RecordDetoursBeforeReturn(expectedReturn, function, detours);
        return new ProcedureCallHelperNode(distance, width, CallHelperArguments(expectedReturn, function, targetCs)) {
            SingleObservedTarget = singleObservedTarget,
            ObservedContinuation = continuation.ObservedContinuationEdge is not null,
            ObservedDetoursBeforeReturn = detours is not null
        };
    }

    /// <summary>
    /// The <c>&lt;helper&gt;ReturnedElsewhere</c> variant of <see cref="CallHelper"/>: same arguments plus the
    /// redirected return addresses of <paramref name="continuation"/>, returning whether the call ended there.
    /// </summary>
    public MethodCallValueNode CallHelperReturnedElsewhere(CallDistance distance, BitWidth width,
        SegmentedAddress expectedReturn, MethodGroupNode function, ushort? targetCs, CallContinuation continuation, DetourBeforeReturnListNode? detours) {
        RecordDetoursBeforeReturn(expectedReturn, function, detours);
        List<IVisitableAstNode> arguments =
            [..CallHelperArguments(expectedReturn, function, targetCs), RedirectedAddressList(continuation)];
        return new ProcedureCallReturnedElsewhereHelperNode(distance, width, arguments.ToArray());
    }

    /// <summary>The redirected return addresses of <paramref name="continuation"/> as a
    /// <c>SegmentedAddress[]</c> argument.</summary>
    public SegmentedAddressListNode RedirectedAddressList(CallContinuation continuation) =>
        new(continuation.RedirectedContinuationEdges.Select(edge => edge.Target.Address).ToArray());

    /// <summary>
    /// The detours before return discovery observed for a call into <paramref name="calleeEdge"/>'s partition as a
    /// wiring-table row, or <c>null</c> when the callee's activation transfers to no partition
    /// entry while the call's frame is open and no row is needed.
    /// </summary>
    public DetourBeforeReturnListNode? DetoursBeforeReturnList(ResolvedCfgEdge calleeEdge, CallContinuation continuation) =>
        DetoursBeforeReturnList([context.GetPartition(calleeEdge.Target)], continuation);

    /// <summary>The <see cref="DetoursBeforeReturnList(ResolvedCfgEdge, CallContinuation)"/> argument for a call whose
    /// callee is known as a partition rather than an edge (the program interrupt handler the vector was
    /// observed to point to).</summary>
    public DetourBeforeReturnListNode? DetoursBeforeReturnList(CfgCodePartition calleePartition, CallContinuation continuation) =>
        DetoursBeforeReturnList([calleePartition], continuation);

    /// <summary>The union of detours before return of all observed target partitions at one
    /// indirect call or interrupt site, keyed by the site's expected return address. The fallthrough of an
    /// <c>into</c> is no target: it runs after the interrupt call, not inside it.</summary>
    public DetourBeforeReturnListNode? ObservedDetoursBeforeReturnList(CfgInstruction instruction, CallContinuation continuation) =>
        DetoursBeforeReturnList(context.GetSuccessorEdges(instruction, InstructionSuccessorType.Normal)
            .Where(edge => !instruction.IsConditionalCall
                || edge.Target.Address != instruction.NextInMemoryAddress32.ToSegmentedAddress())
            .Select(edge => context.GetPartition(edge.Target)), continuation);

    private DetourBeforeReturnListNode? DetoursBeforeReturnList(IEnumerable<CfgCodePartition> calleePartitions, CallContinuation continuation) {
        List<(SegmentedAddress Address, MethodGroupNode Entry)> arms = [];
        HashSet<SegmentedAddress> seen = [];
        foreach (CfgCodePartition calleePartition in calleePartitions) {
            foreach ((CfgCodePartition partition, CfgCodePartitionEntry entry) in
                context.ResolveDetoursBeforeReturn(calleePartition, continuation.ExpectedReturnAddress)) {
                if (!seen.Add(entry.Address)) {
                    continue;
                }
                arms.Add((entry.Address, new MethodGroupNode(
                    context.GetMethodName(partition),
                    context.GetEntryLoadOffset(partition, entry.Node),
                    context.GetEntries(partition).Count == 1)));
            }
        }
        if (arms.Count == 0) {
            return null;
        }
        return new DetourBeforeReturnListNode(arms.OrderBy(arm => arm.Address.Linear).ToList());
    }

    /// <summary>
    /// The call statement to emit for a call that may return to a redirected target: when the call has
    /// redirected continuation edges, an <c>if</c> on <paramref name="returnedElsewhereCall"/> whose body
    /// dispatches to each observed redirected target and fails as untested on a landing discovery never saw;
    /// <paramref name="plainCall"/> unchanged otherwise. The post-call continuation still follows separately
    /// through <see cref="EmitPostCallContinuation"/>.
    /// </summary>
    public IVisitableAstNode EmitCallWithRedirectedDispatch(CfgInstruction call, CallContinuation continuation,
        MethodCallNode plainCall, MethodCallValueNode returnedElsewhereCall) {
        if (continuation.RedirectedContinuationEdges.Count == 0) {
            return plainCall;
        }
        List<IVisitableAstNode> dispatch = [];
        foreach (ResolvedCfgEdge edge in continuation.RedirectedContinuationEdges) {
            dispatch.Add(new IfElseNode(
                AddressEquals(new SegmentRegisterNode((int)SegmentRegisterIndex.CsIndex), new InstructionPointerNode(), edge.Target.Address),
                CodeGenerationAst.Sequence(Emit(edge, allowCallOutContinuation: true, csHoldsTarget: true)),
                CodeGenerationAst.Empty()));
        }
        dispatch.Add(UntestedMessages.RedirectedReturnTarget(call.Address));
        return new IfElseNode(returnedElsewhereCall, CodeGenerationAst.Sequence(dispatch), CodeGenerationAst.Empty());
    }

    /// <summary>
    /// Builds the <c>segment == expectedSegment &amp;&amp; offset == 0xOffset</c> test a dispatch uses to
    /// recognize one observed target.
    /// </summary>
    public static ValueNode AddressEquals(ValueNode segment, ValueNode offset, SegmentedAddress expected) =>
        new BinaryOperationNode(DataType.BOOL,
            new BinaryOperationNode(DataType.BOOL, segment, BinaryOperation.EQUAL, new SegmentVariableNode(expected.Segment)),
            BinaryOperation.LOGICAL_AND,
            new BinaryOperationNode(DataType.BOOL, offset, BinaryOperation.EQUAL, new OffsetLiteralNode(expected.Offset)));

    private static IVisitableAstNode[] CallHelperArguments(SegmentedAddress expectedReturn, MethodGroupNode function, ushort? targetCs) {
        List<IVisitableAstNode> arguments = [
            new SegmentVariableNode(expectedReturn.Segment),
            new OffsetLiteralNode(expectedReturn.Offset)
        ];
        if (targetCs is not null) {
            arguments.Add(new SegmentVariableNode(targetCs.Value));
        }
        arguments.Add(function);
        return arguments.ToArray();
    }

    /// <summary>
    /// Lowers control flow after a call helper returns. When the callee returned during discovery the observed
    /// typed continuation edge is lowered as the post-call continuation. When no continuation was observed
    /// (the callee did not return during discovery, e.g. it exits the program), the post-call path is unobserved,
    /// so generated code fails as untested if it is ever reached.
    /// </summary>
    public IVisitableAstNode EmitPostCallContinuation(CfgInstruction call, CallContinuation continuation) {
        if (continuation.ObservedContinuationEdge is ResolvedCfgEdge edge) {
            return Emit(edge, allowCallOutContinuation: true);
        }

        return UntestedMessages.ReturnFromCall(call.Address);
    }

    /// <summary>
    /// Builds the function a generated call helper invokes for a resolved target edge, accounting for a
    /// non-primary entry's <c>loadOffset</c>.
    /// </summary>
    public MethodGroupNode FunctionReference(ResolvedCfgEdge targetEdge) {
        CfgCodePartition targetPartition = context.GetPartition(targetEdge.Target);
        string methodName = context.GetMethodName(targetPartition);
        int loadOffset = context.GetEntryLoadOffset(targetPartition, targetEdge.Target);
        return new MethodGroupNode(methodName, loadOffset, context.GetEntries(targetPartition).Count == 1);
    }

    /// <summary>
    /// Builds the direct invocation for a partition transfer edge of kind <see cref="CfgCodePartitionTransferKind.CpuFault"/> or <see cref="CfgCodePartitionTransferKind.CrossPartitionFlow"/>.
    /// </summary>
    /// <param name="edge">The resolved CFG edge with validated transfer metadata.</param>
    /// <returns>The method entered at the load offset, e.g., <c>MethodName(0x0000)</c>.</returns>
    /// <exception cref="NotSupportedException">Thrown when the edge is a same-partition CPU fault, missing transfer metadata, or has an unsupported transfer kind.</exception>
    public CpuFaultHandler FaultHandler(ResolvedCfgEdge edge) {
        CfgCodePartition sourcePartition = context.GetPartition(edge.Source);
        CfgCodePartition targetPartition = context.GetPartition(edge.Target);
        if (ReferenceEquals(sourcePartition, targetPartition)) {
            throw new NotSupportedException($"CPU fault transfer from {edge.Source.Address} to {edge.Target.Address} cannot be lowered as same-method control flow.");
        }

        CfgCodePartitionTransfer? transfer = context.FindTransfer(edge);
        if (transfer is null) {
            throw new NotSupportedException($"Missing partition transfer metadata for edge {edge.Source.Address} -> {edge.Target.Address}.");
        }

        if (transfer.Kind != CfgCodePartitionTransferKind.CpuFault && transfer.Kind != CfgCodePartitionTransferKind.CrossPartitionFlow) {
            throw new NotSupportedException($"Partition transfer kind {transfer.Kind} from {edge.Source.Address} to {edge.Target.Address} is not supported for direct partition call lowering.");
        }

        string methodName = context.GetMethodName(targetPartition);
        int loadOffset = context.GetEntryLoadOffset(targetPartition, edge.Target);
        return new CpuFaultHandler(edge.Target.Address, methodName, loadOffset, context.GetEntries(targetPartition).Count == 1);
    }

    private static IVisitableAstNode PartitionReturn(string methodName, int loadOffset, bool singleEntry) {
        if (singleEntry) {
            return new ReturnNode(new MethodCallNode(null, methodName));
        }
        return new ReturnNode(new MethodCallNode(null, methodName, new OffsetLiteralNode(loadOffset)));
    }
}
