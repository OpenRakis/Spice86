namespace Spice86.Core.Emulator.CPU.CfgCpu.Feeder;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction.ControlFlow;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Operations;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Value;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Value.Constant;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Visitor;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.Registers;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

/// <summary>
/// The call/return distance a call site or a return instruction belongs to. A callee only
/// proves to return for sites of the distance its endings are uniform on: a near call needs
/// every path to end in <c>ret</c>/<c>ret n</c>, a far call in <c>retf</c> and an interrupt
/// call in <c>iret</c>.
/// </summary>
internal enum CallDistance {
    Near,
    Far,
    Interrupt
}

/// <summary>The callee a proof is waiting on, with the distance of the call that needs it.</summary>
internal readonly record struct BlockedOn(SegmentedAddress Callee, CallDistance Distance);

internal static class CallDistanceFacts {
    /// <summary>The call/return distance of a call or int node.</summary>
    public static CallDistance SiteDistance(CfgInstruction callNode) => callNode.ExecutionAst switch {
        CallFarNode => CallDistance.Far,
        InterruptCallNode => CallDistance.Interrupt,
        _ => CallDistance.Near
    };
}

/// <summary>
/// Proves that a never-called callee entry returns by walking its already-decoded speculative
/// subgraph: every path must end in a return of one uniform <see cref="CallDistance"/> with the
/// callee's own stack balanced (pushes undone). Stack deltas are tracked through pushes and
/// pops of registers, segment registers and immediates, <c>sub/add sp,imm</c>, the
/// <c>push bp; mov bp,sp ... mov sp,bp; pop bp</c> frame and <c>leave</c>; any other write to BP
/// closes the tracked frame. The scan refuses on
/// any other SP write (detected through <see cref="RegisterWriteSet"/>), an indirect transfer
/// with no known target, any call or int the caller does not already know to return, any write through
/// <c>SS:[BP+n]</c>/<c>SS:[SP+n]</c> that may hit the return address, any statement shape it
/// and any subgraph over <see cref="MaxNodes"/> nodes. Statements of any other shape
/// (comparisons and tests, arithmetic, string and port I/O, helper calls) carry no stack
/// effect and are accepted.
/// </summary>
internal sealed class CalleeReturnScanner {
    /// <summary>Maximum number of distinct instructions a callee subgraph may span.</summary>
    public const int MaxNodes = 512;

    public enum Outcome {
        /// <summary>Every path ends in a balanced <c>ret</c>/<c>ret n</c>.</summary>
        Near,
        /// <summary>Every path ends in a balanced <c>retf</c>.</summary>
        Far,
        /// <summary>Every path ends in a balanced <c>iret</c>.</summary>
        Interrupt,
        /// <summary>A needed node is not decoded yet; rescan once the graph grew.</summary>
        Incomplete,
        /// <summary>A rule was violated, or endings do not agree on one distance.</summary>
        Refused
    }

    /// <summary>The outcome of one scan with, when it did not prove, where it stopped
    /// (<paramref name="At"/>, the offending instruction, or null when there is no node to
    /// name) and a short fixed reason. Reasons are fixed strings, for example
    /// <c>unhandled statement AluCallValueNode</c>, <c>SP write</c>,
    /// <c>store may hit the return address</c>, <c>unbalanced path (+2)</c>,
    /// <c>mixed return distances</c>, <c>call to a callee not known to return</c>,
    /// <c>indirect transfer</c>, <c>over 512 nodes</c>; an incomplete scan names the missing
    /// address in its reason, for example <c>missing node at 017E:1234</c>.</summary>
    public sealed record ScanResult(Outcome Outcome, SegmentedAddress? At, string? Reason,
        BlockedOn? BlockedOn = null);

    private readonly CfgNodeIndex _nodeIndex;

    public CalleeReturnScanner(CfgNodeIndex nodeIndex) {
        _nodeIndex = nodeIndex;
    }

    /// <summary>
    /// Scans the nodes reachable from <paramref name="calleeEntry"/> through static successors.
    /// <paramref name="callMayReturn"/> decides whether a nested call or interrupt call is known
    /// to return (CFG evidence, emulator handler or an earlier proof); its continuation is then
    /// followed at <see cref="CfgInstruction.NextInMemoryAddress32"/>.
    /// </summary>
    public ScanResult Scan(SegmentedAddress calleeEntry, Func<CfgInstruction, bool> callMayReturn,
        Func<CfgInstruction, SegmentedAddress, bool> targetMayReturn) {
        CallDistance? endings = null;
        WalkStatus status = WalkCallee(calleeEntry, new StackPath(0, null), callMayReturn, targetMayReturn,
            (CfgInstruction node, ref StackPath state, out string? refusal) => {
                if (node.IsCall) {
                    // A call stepped over at its continuation is balanced by construction.
                    refusal = null;
                    return true;
                }
                int pushed = state.Pushed;
                int? frame = state.Frame;
                if (!ApplyStackEffect(node, ref pushed, ref frame, out refusal)) {
                    return false;
                }
                state = new StackPath(pushed, frame);
                return true;
            },
            (CfgInstruction node, in StackPath state, CallDistance distance, out string? refusal) => {
                if (state.Pushed != 0) {
                    refusal = $"unbalanced path (+{state.Pushed})";
                    return false;
                }
                if ((endings ??= distance) != distance) {
                    refusal = "mixed return distances";
                    return false;
                }
                refusal = null;
                return true;
            },
            out SegmentedAddress? failureAt, out string? failureReason, out BlockedOn? blockedOn);
        if (status == WalkStatus.Incomplete) {
            return new ScanResult(Outcome.Incomplete, null, failureReason);
        }
        if (status == WalkStatus.Refused) {
            return new ScanResult(Outcome.Refused, failureAt, failureReason, blockedOn);
        }
        return endings switch {
            CallDistance.Near => new ScanResult(Outcome.Near, null, null),
            CallDistance.Far => new ScanResult(Outcome.Far, null, null),
            CallDistance.Interrupt => new ScanResult(Outcome.Interrupt, null, null),
            // No return was reached at all; the caller treats it as a refusal.
            _ => new ScanResult(Outcome.Refused, null, "no return reached")
        };
    }

    /// <summary>
    /// Proves a bound on the value a callee returns in the register <paramref name="registerIndex"/>
    /// (a 16-bit parent index in <see cref="RegisterBits"/> order): every path to a near
    /// <c>ret</c> must reach it with the last write to the register being an
    /// <c>and R,mask</c> with <c>mask = 2^n-1</c>. A nested call stepped over clobbers the
    /// register. Returns false when the callee is not fully decoded or a path fails the rule.
    /// </summary>
    public bool TryScanReturnValueMask(SegmentedAddress calleeEntry, int registerIndex,
        Func<CfgInstruction, bool> callMayReturn,
        Func<CfgInstruction, SegmentedAddress, bool> targetMayReturn, out ushort mask) {
        int best = -1;
        WalkStatus status = WalkCallee(calleeEntry, new MaskPath(-1), callMayReturn, targetMayReturn,
            (CfgInstruction node, ref MaskPath state, out string? refusal) => {
                refusal = null;
                if (node.IsCall) {
                    // A nested callee returns its own value in the register.
                    state = new MaskPath(-1);
                    return true;
                }
                if ((RegisterWriteSet.MayWrite(node) & (1 << registerIndex)) == 0) {
                    return true;
                }
                state = new MaskPath(SwitchTableRecognizer.MatchAndMask(node, registerIndex));
                return true;
            },
            (CfgInstruction node, in MaskPath state, CallDistance distance, out string? refusal) => {
                if (distance != CallDistance.Near) {
                    refusal = "not a near return";
                    return false;
                }
                if (state.Mask < 0) {
                    refusal = "return value not masked";
                    return false;
                }
                best = Math.Max(best, state.Mask);
                refusal = null;
                return true;
            },
            out _, out _, out _);
        if (status != WalkStatus.Complete || best < 0) {
            mask = 0;
            return false;
        }
        mask = (ushort)best;
        return true;
    }

    /// <summary>Stack state one return-proof path carries: bytes the callee pushed so far and,
    /// when a <c>mov bp,sp</c> frame is open, the pushed count at the moment BP was set to SP.</summary>
    private readonly record struct StackPath(int Pushed, int? Frame);

    /// <summary>Return-value-mask state one path carries: the mask of the last write to the
    /// tracked register, or -1 when the value is not known to be masked.</summary>
    private readonly record struct MaskPath(int Mask);

    private enum WalkStatus {
        Complete,
        Incomplete,
        Refused
    }

    private delegate bool PlainInstructionEffect<TState>(CfgInstruction node, ref TState state, out string? refusal);

    private delegate bool ReturnReached<TState>(CfgInstruction node, in TState state, CallDistance distance, out string? refusal);

    /// <summary>
    /// The callee subgraph walk shared by the return proof and the return-value scans: static
    /// successors from the entry, nested calls and interrupts known to return stepped over at
    /// their in-memory continuation, at most <see cref="MaxNodes"/> distinct instructions.
    /// <paramref name="plainEffect"/> applies one non-control-flow instruction (and one
    /// stepped-over call) to the per-path state; <paramref name="returnReached"/> records a
    /// path ending at a return. Both refuse the walk by returning false.
    /// </summary>
    private WalkStatus WalkCallee<TState>(
        SegmentedAddress calleeEntry,
        TState initialState,
        Func<CfgInstruction, bool> callMayReturn,
        Func<CfgInstruction, SegmentedAddress, bool> targetMayReturn,
        PlainInstructionEffect<TState> plainEffect,
        ReturnReached<TState> returnReached,
        out SegmentedAddress? failureAt,
        out string? failureReason,
        out BlockedOn? blockedOn) where TState : notnull {
        failureAt = null;
        failureReason = null;
        blockedOn = null;
        HashSet<(CfgInstruction, TState)> visited = new();
        HashSet<CfgInstruction> nodes = new();
        Stack<(CfgInstruction Node, TState State)> work = new();
        foreach (CfgInstruction start in _nodeIndex.GetAtAddress(calleeEntry)) {
            work.Push((start, initialState));
        }
        if (work.Count == 0) {
            failureReason = $"missing node at {calleeEntry}";
            return WalkStatus.Incomplete;
        }
        SegmentedAddress? missing = null;
        while (work.Count > 0) {
            (CfgInstruction node, TState state) = work.Pop();
            if (!visited.Add((node, state))) {
                continue;
            }
            nodes.Add(node);
            if (nodes.Count > MaxNodes) {
                failureAt = node.Address;
                failureReason = $"over {MaxNodes} nodes";
                return WalkStatus.Refused;
            }
            FlowKind flow = ClassifyFlow(node, callMayReturn, targetMayReturn,
                out CallDistance end, out SegmentedAddress? continuation,
                out List<SegmentedAddress>? successors, out string? refusalReason,
                out BlockedOn? flowBlockedOn);
            if (flow == FlowKind.Refuse) {
                failureAt = node.Address;
                failureReason = refusalReason;
                blockedOn = flowBlockedOn;
                return WalkStatus.Refused;
            }
            if (flow == FlowKind.Return) {
                if (!returnReached(node, state, end, out refusalReason)) {
                    failureAt = node.Address;
                    failureReason = refusalReason;
                    return WalkStatus.Refused;
                }
                continue;
            }
            TState nextState = state;
            if (flow == FlowKind.Plain || flow == FlowKind.StepOverCall) {
                if (!plainEffect(node, ref nextState, out refusalReason)) {
                    failureAt = node.Address;
                    failureReason = refusalReason;
                    return WalkStatus.Refused;
                }
            }
            if (continuation is { } next) {
                if (!PushAll(work, next, nextState)) {
                    missing ??= next;
                }
                continue;
            }
            if (successors is { } list) {
                foreach (SegmentedAddress successor in list) {
                    if (!PushAll(work, successor, nextState)) {
                        missing ??= successor;
                    }
                }
            }
        }
        if (missing is { } missingAddress) {
            failureReason = $"missing node at {missingAddress}";
            return WalkStatus.Incomplete;
        }
        return WalkStatus.Complete;
    }

    private bool PushAll<TState>(Stack<(CfgInstruction Node, TState State)> work, SegmentedAddress address, TState state) {
        bool found = false;
        foreach (CfgInstruction target in _nodeIndex.GetAtAddress(address)) {
            found = true;
            work.Push((target, state));
        }
        return found;
    }

    private enum FlowKind {
        /// <summary>The node is a return; the path ends here.</summary>
        Return,
        /// <summary>The node is a call or interrupt call stepped over at its continuation.</summary>
        StepOverCall,
        /// <summary>The node is a jump; the path follows its static successors.</summary>
        Branch,
        /// <summary>Any other instruction; the path falls through to its static successors.</summary>
        Plain,
        /// <summary>A rule was violated; the walk refuses.</summary>
        Refuse
    }

    /// <summary>
    /// Classifies one instruction's control flow for the callee subgraph walk. Returns end in
    /// <paramref name="end"/> when the node is a return; fills <paramref name="continuation"/>
    /// for a call or interrupt call to a callee known to return and <paramref name="successors"/>
    /// for jumps and fall-throughs. Indirect transfers, far jumps out of the callee and
    /// unrecognized terminators refuse.
    /// </summary>
    private static FlowKind ClassifyFlow(CfgInstruction node, Func<CfgInstruction, bool> callMayReturn,
        Func<CfgInstruction, SegmentedAddress, bool> targetMayReturn,
        out CallDistance end, out SegmentedAddress? continuation,
        out List<SegmentedAddress>? successors, out string? refusalReason,
        out BlockedOn? blockedOn) {
        end = default;
        continuation = null;
        successors = null;
        refusalReason = null;
        blockedOn = null;
        if (node.IsInvalid || node.ExecutionAst is null) {
            refusalReason = "invalid node";
            return FlowKind.Refuse;
        }
        IVisitableAstNode last = node.ExecutionAst is BlockNode block && block.Statements.Count > 0
            ? block.Statements[^1]
            : node.ExecutionAst;
        if (node.IsReturn) {
            end = last switch {
                ReturnNearNode => CallDistance.Near,
                ReturnFarNode => CallDistance.Far,
                ReturnInterruptNode => CallDistance.Interrupt,
                _ => CallDistance.Near
            };
            if (last is ReturnNearNode or ReturnFarNode or ReturnInterruptNode) {
                return FlowKind.Return;
            }
            refusalReason = "unhandled terminator shape";
            return FlowKind.Refuse;
        }
        if (node.IsCall) {
            if (last is not (CallNearNode or CallFarNode or InterruptCallNode)) {
                refusalReason = "unhandled terminator shape";
                return FlowKind.Refuse;
            }
            if (last is InterruptCallNode) {
                if (!callMayReturn(node)) {
                    refusalReason = "call to a callee not known to return";
                    return FlowKind.Refuse;
                }
                continuation = node.NextInMemoryAddress32.ToSegmentedAddress();
                return FlowKind.StepOverCall;
            }
            if (node.StaticSuccessorAddresses.Count > 0) {
                if (!callMayReturn(node)) {
                    refusalReason = "call to a callee not known to return";
                    blockedOn = new BlockedOn(node.StaticSuccessorAddresses[0], CallDistanceFacts.SiteDistance(node));
                    return FlowKind.Refuse;
                }
                continuation = node.NextInMemoryAddress32.ToSegmentedAddress();
                return FlowKind.StepOverCall;
            }
            List<SegmentedAddress> callTargets = KnownNormalTargets(node);
            if (callTargets.Count == 0) {
                refusalReason = "indirect transfer with no known target";
                return FlowKind.Refuse;
            }
            foreach (SegmentedAddress target in callTargets) {
                if (!targetMayReturn(node, target)) {
                    refusalReason = "call to a callee not known to return";
                    blockedOn = new BlockedOn(target, CallDistanceFacts.SiteDistance(node));
                    return FlowKind.Refuse;
                }
            }
            continuation = node.NextInMemoryAddress32.ToSegmentedAddress();
            return FlowKind.StepOverCall;
        }
        if (node.IsJump) {
            if (last is JumpFarNode) {
                // A far jump leaves the callee.
                refusalReason = "indirect transfer";
                return FlowKind.Refuse;
            }
            if (node.StaticSuccessorAddresses.Count > 0) {
                successors = [..node.StaticSuccessorAddresses];
                return FlowKind.Branch;
            }
            List<SegmentedAddress> jumpTargets = KnownNormalTargets(node);
            if (jumpTargets.Count == 0) {
                refusalReason = "indirect transfer with no known target";
                return FlowKind.Refuse;
            }
            successors = jumpTargets;
            return FlowKind.Branch;
        }
        if (node.StaticSuccessorAddresses.Count == 0) {
            // Callback, hlt or unrecognised terminator: the path cannot be proven to come back.
            refusalReason = "unhandled terminator shape";
            return FlowKind.Refuse;
        }
        successors = [..node.StaticSuccessorAddresses];
        return FlowKind.Plain;
    }

    /// <summary>The distinct addresses of the current Normal successors, in address order.
    /// CallToReturn continuations are never targets of the transfer itself.</summary>
    private static List<SegmentedAddress> KnownNormalTargets(CfgInstruction node) {
        if (!node.SuccessorsPerType.TryGetValue(InstructionSuccessorType.Normal, out ISet<ICfgNode>? targets)) {
            return [];
        }
        return targets.Select(target => target.Address).Distinct().Order().ToList();
    }

    /// <summary>
    /// Applies one instruction's stack effect to <paramref name="pushed"/> and
    /// <paramref name="frame"/>. Walks the whole statement tree and refuses only on stack
    /// evidence: a stack operation whose effect depends on the path (inside an
    /// <see cref="IfElseNode"/> branch or a loop body), a write to SP outside the tracked
    /// shapes (a shape inside a branch or loop refuses too, since its effect is
    /// path-dependent), a store that may hit the return address, or a write to SP no shape
    /// accounted for, detected through <see cref="RegisterWriteSet"/>. Every other statement
    /// is accepted with no stack effect.
    /// </summary>
    internal static bool ApplyStackEffect(CfgInstruction node, ref int pushed, ref int? frame, out string? refusal) {
        bool spAccounted = false;
        bool opensFrame = false;
        refusal = null;
        if (!ApplyStatement(node.ExecutionAst!, false, ref pushed, ref frame, ref spAccounted, ref opensFrame, out refusal)) {
            return false;
        }
        ushort writes = RegisterWriteSet.MayWrite(node, out IVisitableAstNode? unhandled);
        if (!opensFrame && (writes & (ushort)RegisterBits.Bp) != 0) {
            // Any BP write but mov bp,sp (pop bp, popa, mov bp,ax, ...) leaves the frame unknown.
            frame = null;
        }
        if (!spAccounted && (writes & (ushort)RegisterBits.Sp) != 0) {
            refusal = unhandled is null ? "SP write" : $"unknown statement {unhandled.GetType().Name}";
            return false;
        }
        return true;
    }

    /// <summary>Applies one statement and everything nested in it. <paramref name="pathDependent"/>
    /// is true inside an <see cref="IfElseNode"/> branch or a loop body, where a stack effect
    /// depends on the path the CPU takes through the instruction.</summary>
    private static bool ApplyStatement(IVisitableAstNode statement, bool pathDependent,
        ref int pushed, ref int? frame, ref bool spAccounted, ref bool opensFrame, out string? refusal) {
        refusal = null;
        switch (statement) {
            case BlockNode block:
                foreach (IVisitableAstNode child in block.Statements) {
                    if (!ApplyStatement(child, pathDependent, ref pushed, ref frame, ref spAccounted, ref opensFrame, out refusal)) {
                        return false;
                    }
                }
                return true;
            case IfElseNode ifElse:
                return ApplyStatement(ifElse.TrueCase, true, ref pushed, ref frame, ref spAccounted, ref opensFrame, out refusal)
                    && ApplyStatement(ifElse.FalseCase, true, ref pushed, ref frame, ref spAccounted, ref opensFrame, out refusal);
            case WhileNode whileNode:
                return ApplyStatement(whileNode.Body, true, ref pushed, ref frame, ref spAccounted, ref opensFrame, out refusal);
            case WhileWithExitNode whileWithExit:
                return ApplyStatement(whileWithExit.Body, true, ref pushed, ref frame, ref spAccounted, ref opensFrame, out refusal);
            case BinaryOperationNode { BinaryOperation: BinaryOperation.ASSIGN } assign:
                if (!ApplyValue(assign.Right, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal)) {
                    return false;
                }
                return ApplyAssignTarget(assign, pathDependent, ref pushed, ref frame, ref spAccounted, ref opensFrame, out refusal);
            case VariableDeclarationNode declaration:
                return ApplyValue(declaration.Initializer, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal);
            case StackCallNode stack:
                return ApplyTrackedStackOperation(stack.Operation, stack.Width, pathDependent,
                    ref pushed, ref frame, ref spAccounted, out refusal);
            case MethodCallNode call:
                foreach (IVisitableAstNode argument in call.Arguments) {
                    if (!ApplyValue(argument, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal)) {
                        return false;
                    }
                }
                return true;
            default:
                // Any other statement (bare flag-setting call, terminator, port write, ...) is
                // accepted with no stack effect; the final write-mask check refuses what the
                // walk cannot see.
                return true;
        }
    }

    /// <summary>Applies the stack operations a value tree hides: a pop or peek on the right
    /// side of an assign moves SP like its void counterpart. Anything else in a value is a
    /// pure read and carries no effect.</summary>
    private static bool ApplyValue(IVisitableAstNode value, bool pathDependent,
        ref int pushed, ref int? frame, ref bool spAccounted, out string? refusal) {
        refusal = null;
        switch (value) {
            case StackCallValueNode stack:
                return ApplyTrackedStackOperation(stack.Operation, stack.Width, pathDependent,
                    ref pushed, ref frame, ref spAccounted, out refusal);
            case BinaryOperationNode binary:
                return ApplyValue(binary.Left, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal)
                    && ApplyValue(binary.Right, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal);
            case UnaryOperationNode unary:
                return ApplyValue(unary.Value, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal);
            case TypeConversionNode conversion:
                return ApplyValue(conversion.Value, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal);
            case ConditionalValueNode conditional:
                return ApplyValue(conditional.Condition, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal)
                    && ApplyValue(conditional.WhenTrue, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal)
                    && ApplyValue(conditional.WhenFalse, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal);
            case AbsolutePointerNode absolute:
                return ApplyValue(absolute.AbsoluteAddress, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal);
            case SegmentedPointerNode segmented:
                if (!ApplyValue(segmented.Offset, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal)) {
                    return false;
                }
                return segmented.DefaultSegment is null
                    || ApplyValue(segmented.DefaultSegment, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal);
            case MethodCallValueNode call:
                foreach (IVisitableAstNode argument in call.CallNode.Arguments) {
                    if (!ApplyValue(argument, pathDependent, ref pushed, ref frame, ref spAccounted, out refusal)) {
                        return false;
                    }
                }
                return true;
            default:
                return true;
        }
    }

    private static bool ApplyTrackedStackOperation(StackOperation operation, BitWidth width, bool pathDependent,
        ref int pushed, ref int? frame, ref bool spAccounted, out string? refusal) {
        refusal = null;
        if (pathDependent) {
            // A stack operation inside a branch or a loop body: its effect depends on the path.
            refusal = "SP write";
            return false;
        }
        if (!ApplyStackOperation(operation, width, ref pushed, ref frame)) {
            refusal = "SP write";
            return false;
        }
        spAccounted = true;
        if (pushed < 0) {
            // The path popped into the caller's frame, return address included.
            refusal = "unbalanced path";
            return false;
        }
        return true;
    }

    private static bool ApplyStackOperation(StackOperation operation, BitWidth width, ref int pushed, ref int? frame) {
        int bytes = width == BitWidth.DWORD_32 ? 4 : 2;
        switch (operation) {
            case StackOperation.Push:
                pushed += bytes;
                return true;
            case StackOperation.Pop:
                pushed -= bytes;
                return true;
            case StackOperation.Peek:
                return true;
            case StackOperation.PushAll:
                pushed += bytes * 8;
                return true;
            case StackOperation.PopAll:
                pushed -= bytes * 8;
                return true;
            case StackOperation.Leave:
                if (frame is null) {
                    return false;
                }
                // mov sp,bp; pop bp: only the saved BP remains popped off the callee's count.
                pushed = frame.Value - bytes;
                frame = null;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Applies the target side of an assignment once its right side is done: the
    /// tracked SP and BP shapes, and the store check. An SP write is a 16 or 32-bit write:
    /// 8-bit register nodes use the hardware encoding, where index 4 is AH, not SP.</summary>
    private static bool ApplyAssignTarget(BinaryOperationNode assign, bool pathDependent,
        ref int pushed, ref int? frame, ref bool spAccounted, ref bool opensFrame, out string? refusal) {
        refusal = null;
        switch (assign.Left) {
            case RegisterNode { RegisterIndex: (int)RegisterIndex.SpIndex, DataType.BitWidth: not BitWidth.BYTE_8 }:
                if (!pathDependent && assign.Right is RegisterNode { RegisterIndex: (int)RegisterIndex.BpIndex, DataType.BitWidth: not BitWidth.BYTE_8 }) {
                    // mov sp,bp: only valid inside a tracked frame.
                    if (frame is null) {
                        refusal = "SP write";
                        return false;
                    }
                    pushed = frame.Value;
                    spAccounted = true;
                    return true;
                }
                if (!pathDependent && assign.Right is BinaryOperationNode {
                        BinaryOperation: BinaryOperation.PLUS or BinaryOperation.MINUS,
                        Left: RegisterNode { RegisterIndex: (int)RegisterIndex.SpIndex, DataType.BitWidth: not BitWidth.BYTE_8 }
                    } adjust && TryConst(adjust.Right, out long imm)) {
                    pushed += adjust.BinaryOperation == BinaryOperation.MINUS ? (int)imm : -(int)imm;
                    spAccounted = true;
                    return true;
                }
                if (!pathDependent && assign.Right is AluCallValueNode {
                        Operation: AluOperation.Add or AluOperation.Sub,
                        CallNode.Arguments: [RegisterNode { RegisterIndex: (int)RegisterIndex.SpIndex, DataType.BitWidth: not BitWidth.BYTE_8 }, var aluImmNode]
                    } alu && TryConst(aluImmNode, out long aluImm)) {
                    pushed += alu.Operation == AluOperation.Sub ? (int)aluImm : -(int)aluImm;
                    spAccounted = true;
                    return true;
                }
                // Any other SP write (mov sp,imm, xchg, pop sp, a shape whose effect depends
                // on the path, ...).
                refusal = "SP write";
                return false;
            case RegisterNode { RegisterIndex: (int)RegisterIndex.BpIndex, DataType.BitWidth: not BitWidth.BYTE_8 }
                when assign.Right is RegisterNode { RegisterIndex: (int)RegisterIndex.SpIndex, DataType.BitWidth: not BitWidth.BYTE_8 }:
                if (!pathDependent) {
                    // mov bp,sp: opens or refreshes the tracked frame. Inside a branch or a loop
                    // the frame effect is path-dependent, so the frame is left to the write-mask
                    // logic, which closes it.
                    frame = pushed;
                    opensFrame = true;
                }
                return true;
            case SegmentedPointerNode pointer:
                if (!CheckStackWrite(pointer, pushed, frame)) {
                    refusal = "store may hit the return address";
                    return false;
                }
                return true;
            default:
                return true;
        }
    }

    /// <summary>
    /// True when a store through <paramref name="pointer"/> cannot reach the return address:
    /// either it is not an SS-relative write through SP or BP, or its displacement stays
    /// outside the (near or far) return-address window. A BP write without a tracked frame,
    /// or an address shape the scan cannot resolve while it mentions SP or BP, may hit.
    /// </summary>
    private static bool CheckStackWrite(SegmentedPointerNode pointer, int pushed, int? frame) {
        if (pointer.Segment is not SegmentRegisterNode { RegisterIndex: (int)SegmentRegisterIndex.SsIndex }) {
            return true;
        }
        if (!TryBaseDisp(pointer.Offset, out int baseRegister, out int displacement)) {
            return !MentionsStackRegister(pointer.Offset);
        }
        int size = pointer.DataType.BitWidth == BitWidth.DWORD_32 ? 4 : 2;
        switch (baseRegister) {
            case (int)RegisterIndex.SpIndex:
                return !Overlaps(displacement, size, pushed);
            case (int)RegisterIndex.BpIndex:
                return frame is not null && !Overlaps(displacement, size, frame.Value);
            default:
                return true;
        }
    }

    /// <summary>The four bytes a near or far return address can occupy sit at
    /// <c>[base+delta .. base+delta+3]</c> relative to the write base (SP, or BP in a frame).
    /// A write of <paramref name="size"/> bytes at <paramref name="displacement"/> overlaps
    /// when <c>disp &lt;= delta+3</c> and <c>disp+size-1 &gt;= delta</c>.</summary>
    private static bool Overlaps(int displacement, int size, int delta) =>
        displacement <= delta + 3 && displacement + size - 1 >= delta;

    /// <summary>Resolves <c>reg</c>, <c>reg+const</c> and <c>reg-const</c> offsets.</summary>
    private static bool TryBaseDisp(IVisitableAstNode offset, out int baseRegister, out int displacement) {
        displacement = 0;
        switch (offset) {
            case RegisterNode register:
                baseRegister = register.RegisterIndex;
                return true;
            case BinaryOperationNode {
                    BinaryOperation: BinaryOperation.PLUS or BinaryOperation.MINUS,
                    Left: RegisterNode register
                } bin when TryConst(bin.Right, out long imm):
                baseRegister = register.RegisterIndex;
                displacement = bin.BinaryOperation == BinaryOperation.MINUS ? -(int)imm : (int)imm;
                return true;
            default:
                baseRegister = -1;
                return false;
        }
    }

    private static bool MentionsStackRegister(IVisitableAstNode node) => node switch {
        RegisterNode register => register.RegisterIndex is (int)RegisterIndex.SpIndex
            or (int)RegisterIndex.BpIndex,
        BinaryOperationNode binary => MentionsStackRegister(binary.Left) || MentionsStackRegister(binary.Right),
        _ => false
    };

    private static IEnumerable<StackCallValueNode> StackValues(IVisitableAstNode node) {
        if (node is StackCallValueNode stack) {
            yield return stack;
        }
        if (node is BinaryOperationNode binary) {
            foreach (StackCallValueNode value in StackValues(binary.Left)) {
                yield return value;
            }
            foreach (StackCallValueNode value in StackValues(binary.Right)) {
                yield return value;
            }
        }
    }

    private static bool TryConst(IVisitableAstNode node, out long value) {
        switch (node) {
            case TypeConversionNode conversion:
                return TryConst(conversion.Value, out value);
            case ConstantNode constant:
                value = constant.SignedValue;
                return true;
            case InstructionFieldNode field:
                value = (long)field.ConstantValue;
                return true;
            default:
                value = 0;
                return false;
        }
    }

}
