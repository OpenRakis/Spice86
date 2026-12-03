namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Builder;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction.ControlFlow;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Operations;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Value;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Value.Constant;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Visitor;
using Spice86.Core.Emulator.CPU.Registers;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ast;
using Spice86.Shared.Emulator.Memory;

using System.Collections.Concurrent;
using System.Linq;

/// <summary>
/// Computes the <see cref="IrEffects"/> of one IR statement or terminator expression. Nodes that are
/// not IR statements (structured control flow, runtime control-flow nodes) throw
/// <see cref="InvalidOperationException"/>. Unknown code reads and may write everything.
/// </summary>
internal sealed class IrEffectsVisitor : ICodeGenerationAstVisitor<IrEffects> {
    private static readonly IrEffectsVisitor Instance = new(true);

    /// <summary>Treats every call as unknown: an opaque statement's calls were not typed.</summary>
    private static readonly IrEffectsVisitor UntypedInstance = new(false);
    private static readonly IrEffects ReadMemory =
        new(CpuValues.None, CpuValues.None, CpuValues.None, IrTokens.Memory, IrTokens.None, false, false);
    private static readonly IrEffects WriteMemory =
        new(CpuValues.None, CpuValues.None, CpuValues.None, IrTokens.None, IrTokens.Memory, false, false);
    private static readonly IrEffects ReadWriteIo =
        new(CpuValues.None, CpuValues.None, CpuValues.None, IrTokens.Io, IrTokens.Io, false, false);
    private static readonly IrEffects ReadFpuControlWord =
        new(CpuValues.FpuControlWord, CpuValues.None, CpuValues.None, IrTokens.None, IrTokens.None, false, false);
    private static readonly IrEffects WriteFpuControlWord =
        new(CpuValues.None, CpuValues.FpuControlWord, CpuValues.None, IrTokens.None, IrTokens.None, false, false);
    private static readonly IrEffects ReadHalted =
        new(CpuValues.Halted, CpuValues.None, CpuValues.None, IrTokens.None, IrTokens.None, false, false);
    private static readonly IrEffects WriteHalted =
        new(CpuValues.None, CpuValues.Halted, CpuValues.None, IrTokens.None, IrTokens.None, false, false);
    // SS's runtime address width determines whether ENTER also replaces ESP/EBP's upper halves.
    private static readonly IrEffects EnterFrame =
        new(CpuValues.Esp | CpuValues.Ebp | CpuValues.Ss, CpuValues.Sp | CpuValues.Bp,
            CpuValues.Esp | CpuValues.Ebp, IrTokens.Memory, IrTokens.Memory, false, false);

    /// <summary>The expansion's own effects of each stack operation and width, without the argument
    /// effects the call itself already contributes.</summary>
    private static readonly ConcurrentDictionary<(StackOperation Operation, BitWidth Width), IrEffects>
        StackEffects = new();

    /// <summary>The effects of <paramref name="node"/>; <paramref name="mayFault"/> sets <see cref="IrEffects.MayFault"/>.</summary>
    public static IrEffects Of(IVisitableAstNode node, bool mayFault) {
        IrEffects effect = node.Accept(Instance);
        return mayFault
            ? new IrEffects(effect.Reads, effect.MustWrite, effect.MayWrite, effect.TokenReads,
                effect.TokenWrites, true, effect.DeliversInterrupts)
            : effect;
    }

    private readonly bool _typedCalls;

    private IrEffectsVisitor(bool typedCalls) {
        _typedCalls = typedCalls;
    }

    public IrEffects VisitRegisterNode(RegisterNode node) => ReadingRegisters(IrValueSets.Of(node));

    public IrEffects VisitSegmentRegisterNode(SegmentRegisterNode node) => ReadingRegisters(IrValueSets.Of(node));

    public IrEffects VisitBinaryOperationNode(BinaryOperationNode node) {
        if (node.BinaryOperation != BinaryOperation.ASSIGN) {
            return node.Left.Accept(this).Then(node.Right.Accept(this));
        }
        return Assign(node.Left, node.Right);
    }

    public IrEffects VisitUnaryOperationNode(UnaryOperationNode node) => node.Value.Accept(this);

    public IrEffects VisitConditionalValueNode(ConditionalValueNode node) =>
        node.Condition.Accept(this).Then(node.WhenTrue.Accept(this)).Then(node.WhenFalse.Accept(this));

    public IrEffects VisitTypeConversionNode(TypeConversionNode node) => node.Value.Accept(this);

    public IrEffects VisitExplicitCastNode(ExplicitCastNode node) => node.Value.Accept(this);

    public IrEffects VisitVariableDeclarationNode(VariableDeclarationNode node) => node.Initializer.Accept(this);

    public IrEffects VisitInstructionFieldNode(InstructionFieldNode node) => node.ResolvedNode.Accept(this);

    public IrEffects VisitSegmentedPointer(SegmentedPointerNode node) =>
        AddressPartsOfSegmented(node).Then(ReadMemory);

    public IrEffects VisitAbsolutePointerNode(AbsolutePointerNode node) =>
        node.AbsoluteAddress.Accept(this).Then(ReadMemory);

    public IrEffects VisitSegmentedAddressNode(SegmentedAddressNode node) =>
        node.Segment.Accept(this).Then(node.Offset.Accept(this));

    public IrEffects VisitCpuFlagNode(CpuFlagNode node) => ReadingFlags(node.FlagMask);

    public IrEffects VisitFlagRegisterNode(FlagRegisterNode node) =>
        new(CpuValues.StatusFlags | CpuValues.Direction, CpuValues.None, CpuValues.None,
            IrTokens.CpuControl, IrTokens.None, false, false);

    public IrEffects VisitConstantNode(ConstantNode node) => IrEffects.None;

    public IrEffects VisitNearAddressNode(NearAddressNode node) => IrEffects.None;

    public IrEffects VisitVariableReferenceNode(VariableReferenceNode node) => IrEffects.None;

    public IrEffects VisitSegmentVariableNode(SegmentVariableNode node) => IrEffects.None;

    public IrEffects VisitOffsetLiteralNode(OffsetLiteralNode node) => IrEffects.None;

    public IrEffects VisitInstructionPointerNode(InstructionPointerNode node) => IrEffects.None;

    public IrEffects VisitLoadOffsetParameterNode(LoadOffsetParameterNode node) => IrEffects.None;

    public IrEffects VisitMethodGroupNode(MethodGroupNode node) => IrEffects.None;
    public IrEffects VisitUntestedFarCallTargetNode(UntestedFarCallTargetNode node) => IrEffects.None;
    public IrEffects VisitSegmentedAddressListNode(SegmentedAddressListNode node) => IrEffects.None;

    public IrEffects VisitSignatureFieldNode(SignatureFieldNode node) => IrEffects.None;

    public IrEffects VisitCommentNode(CommentNode node) => IrEffects.None;

    public IrEffects VisitInstructionStartNode(InstructionStartNode node) => IrEffects.None;

    public IrEffects VisitAluOperationNode(AluOperationNode node) =>
        ArgumentsOf(node.Call.CallNode).Then(OfFlagEffect(node.Flags));

    public IrEffects VisitAluStatementNode(AluStatementNode node) =>
        ArgumentsOf(node.Call).Then(OfFlagEffect(node.Flags));

    public IrEffects VisitDivisionNode(DivisionNode node) =>
        node.Division.Dividend.Accept(this).Then(node.Division.Divisor.Accept(this)).Then(WritingRegisters(
            IrValueSets.Of(node.Division.Low) | IrValueSets.Of(node.Division.High)));

    public IrEffects VisitMultiplicationNode(MultiplicationNode node) {
        AluOperation operation = node.Signed ? AluOperation.Imul : AluOperation.Mul;
        if (!AluFlagTable.TryGetEffect(operation, node.Width, (ulong?)null, out FlagEffect effect)) {
            effect = FlagEffect.Unknown;
        }
        return node.Left.Accept(this).Then(node.Right.Accept(this)).Then(OfFlagEffect(effect))
            .Then(WritingRegisters(IrValueSets.Of(node.Low) | IrValueSets.Of(node.High)));
    }

    public IrEffects VisitTupleSwapNode(TupleSwapNode node) {
        CpuValues registers = SwapRegisters(node.First) | SwapRegisters(node.Second);
        return new IrEffects(registers, registers,
            CpuValues.None, IrTokens.None, IrTokens.None, false, false);
    }

    public IrEffects VisitOpaqueNode(OpaqueNode node) => node.Original.Accept(UntypedInstance).Then(IrEffects.Unknown);

    public IrEffects VisitMethodCallNode(MethodCallNode node) =>
        ArgumentsOf(node).Then(_typedCalls ? StatementCallEffect(node) : IrEffects.Unknown);

    public IrEffects VisitMethodCallValueNode(MethodCallValueNode node) =>
        ArgumentsOf(node.CallNode).Then(_typedCalls ? ValueCallEffect(node) : IrEffects.Unknown);

    private static IrEffects StatementCallEffect(MethodCallNode node) => node switch {
        InstructionExecutionHelperCallNode { Operation: InstructionExecutionHelperOperation.EnsureIoPrivilege } =>
            new IrEffects(CpuValues.Cs, CpuValues.None, CpuValues.None,
                IrTokens.All, IrTokens.All, false, false),
        InstructionExecutionHelperCallNode { Operation: InstructionExecutionHelperOperation.LoadTr } =>
            new IrEffects(CpuValues.None, CpuValues.None, CpuValues.None,
                IrTokens.All, IrTokens.All, false, false),
        InstructionExecutionHelperCallNode { Operation: InstructionExecutionHelperOperation.ValidateFarCodeSegmentTransfer } =>
            new IrEffects(CpuValues.Cs, CpuValues.None, CpuValues.None,
                IrTokens.All, IrTokens.All, false, false),
        InstructionExecutionHelperCallNode { Operation: InstructionExecutionHelperOperation.LoadFarCodeSegment } =>
            new IrEffects(CpuValues.Cs, CpuValues.None, CpuValues.Cs,
                IrTokens.All, IrTokens.All, false, false),
        InstructionExecutionHelperCallNode { Operation: InstructionExecutionHelperOperation.LoadSegmentRegister } call =>
            LoadSegmentEffect(call),
        // Descriptor caches, control registers and CPU mode are not represented by individual IR values.
        InstructionExecutionHelperCallNode => IrEffects.Unknown,
        ProgramInterruptCallHelperNode call => ProgramInterruptCall(call),
        StackCallNode stack => StackEffect(stack.Operation, stack.Width,
            StackExpansionBuilder.Expand(stack)),
        PortWriteCallNode => ReadWriteIo,
        DeviceOperationCallNode => ReadWriteIo,
        BoundCheckCallNode => IrEffects.None,
        InterruptServiceCallNode service => ServiceContractEffects.Of(service),
        InterruptCallHelperNode call => ServiceContractEffects.Of(call),
        CallbackHelperNode { Contract: { } contract } => ServiceContractEffects.Of(contract),
        ProcedureCallHelperNode call when call.Arguments.Any(argument => argument is UntestedFarCallTargetNode) =>
            IrEffects.Unknown,
        ProcedureCallHelperNode call => call.Summary ?? IrEffects.Unknown,
        FpuControlCallNode => WriteFpuControlWord,
        _ => IrEffects.Unknown
    };

    private static IrEffects ValueCallEffect(MethodCallValueNode node) => node switch {
        InstructionExecutionHelperCallValueNode { Operation: InstructionExecutionHelperOperation.ReadControlRegister } =>
            new IrEffects(CpuValues.None, CpuValues.None, CpuValues.None,
                IrTokens.All, IrTokens.All, false, false),
        // The privilege check does not change registers; keep both tokens as barriers for hidden CPU state.
        InstructionExecutionHelperCallValueNode { Operation: InstructionExecutionHelperOperation.CheckedInterruptFlag } =>
            new IrEffects(CpuValues.Cs, CpuValues.None, CpuValues.None,
                IrTokens.All, IrTokens.All, false, false),
        StackCallValueNode stack => StackEffect(stack.Operation, stack.Width,
            StackExpansionBuilder.Expand(stack)),
        PortReadCallNode => ReadWriteIo,
        DeviceOperationValueNode => ReadWriteIo,
        BitScanCallNode => IrEffects.None,
        ProcedureCallReturnedElsewhereHelperNode call when call.CallNode.Arguments.Any(argument => argument is UntestedFarCallTargetNode) =>
            IrEffects.Unknown,
        ProcedureCallReturnedElsewhereHelperNode call => call.Summary ?? IrEffects.Unknown,
        SignatureMatchesHelperNode => ReadMemory,
        FpuControlWordNode => ReadFpuControlWord,
        HaltedValueNode => ReadHalted,
        _ => IrEffects.Unknown
    };

    /// <summary>The machine reads of pushing an interrupt frame (FLAGS, CS and IP at SS:SP): the
    /// reads the 16-bit push stack expansion reports, so the software-int call and the hardware
    /// delivery effect describe the same push.</summary>
    internal static readonly CpuValues InterruptFrameReads =
        StackEffect(StackOperation.Push, BitWidth.WORD_16,
            StackExpansionBuilder.Expand(new StackCallNode(StackOperation.Push, BitWidth.WORD_16,
                new ConstantNode(DataType.UINT16, 0)))).Reads;

    /// <summary>A direct program interrupt may enter a task gate, which saves and restores the
    /// full CPU state and can change any register. It can also deliver hardware interrupts.</summary>
    private static IrEffects ProgramInterruptCall(ProgramInterruptCallHelperNode node) {
        if (node.CanSwitchTasks) {
            return new(CpuValues.All, CpuValues.None, CpuValues.All, IrTokens.All, IrTokens.All, false, true);
        }
        return new(node.Handler.Reads | InterruptFrameReads | CpuValues.Cs | CpuValues.StatusFlags
                | CpuValues.Direction | node.HardwareInterruptEffect.Reads, CpuValues.None,
            node.Handler.Writes | CpuValues.StatusFlags | CpuValues.Direction | node.HardwareInterruptEffect.Writes,
            IrTokens.All, IrTokens.All, false, true);
    }

    private static IrEffects LoadSegmentEffect(InstructionExecutionHelperCallNode call) {
        CpuValues segments = CpuValues.Es | CpuValues.Cs | CpuValues.Ss | CpuValues.Ds | CpuValues.Fs | CpuValues.Gs;
        if (call.Arguments is [ConstantNode register, _] && register.Value <= (ulong)SegmentRegisterIndex.GsIndex) {
            segments = IrValueSets.Of(new SegmentRegisterNode((int)register.Value));
            return new IrEffects(CpuValues.Cs, segments, CpuValues.None, IrTokens.All, IrTokens.All, false, false);
        }
        return new IrEffects(CpuValues.Cs, CpuValues.None, segments, IrTokens.All, IrTokens.All, false, false);
    }

    /// <summary>The call-independent effects of <paramref name="expansion"/> (its statements in
    /// order, operands excluded: the call's arguments are visited by the caller), cached per
    /// operation and width.</summary>
    private static IrEffects StackEffect(StackOperation operation, BitWidth width,
        StackExpansion expansion) =>
        StackEffects.GetOrAdd((operation, width), _ => {
            IrEffects effect = IrEffects.None;
            foreach (IVisitableAstNode statement in expansion.Statements) {
                effect = effect.Then(statement.Accept(Instance));
            }
            return effect;
        });

    public IrEffects VisitSpeculativeGuardNode(SpeculativeGuardNode node) => ReadMemory;


    /// <summary>A hardware interrupt handler can run at the check: it reads the effect's
    /// <see cref="CallEffect.Reads"/> and may write its
    /// <see cref="CallEffect.Writes"/> and the halted state (a delivered interrupt clears it), and no
    /// status flag or DF (the iret restores FLAGS). It touches both tokens.</summary>
    public IrEffects VisitCheckExternalEventsNode(CheckExternalEventsNode node) =>
        new(node.HardwareInterruptEffect.Reads, CpuValues.None,
            node.HardwareInterruptEffect.Writes | CpuValues.Halted, IrTokens.All, IrTokens.All, false, true);

    public IrEffects VisitReturnNode(ReturnNode node) => node.Value.Accept(this).Then(IrEffects.ExitUse);

    public IrEffects VisitFailAsUntestedNode(FailAsUntestedNode node) {
        IrEffects effect = IrEffects.None;
        foreach (UntestedMessagePart part in node.Parts) {
            if (part.Value is not { } value) {
                continue;
            }
            effect = effect.Then(value.Accept(this));
        }
        return effect;
    }

    public IrEffects VisitThrowNode(ThrowNode node) => IrEffects.ExitUse;

    /// <summary>The shadow write touches no machine value or token: the interpreter consumes it.</summary>
    public IrEffects VisitSetInterruptShadowNode(SetInterruptShadowNode node) => IrEffects.None;

    /// <summary>An interrupt return can save the entire CPU state during a task switch.</summary>
    public IrEffects VisitInterruptReturnNode(InterruptReturnNode node) =>
        new(node.CanSwitchTasks ? CpuValues.All : CpuValues.Registers, CpuValues.None, CpuValues.None,
            IrTokens.All, IrTokens.None, false, false);

    public IrEffects VisitCyclicJumpNode(CyclicJumpNode node) => IrEffects.ExitUse;

    private IrEffects Assign(ValueNode left, IVisitableAstNode right) {
        if (left is RegisterNode or SegmentRegisterNode) {
            return right.Accept(this).Then(WritingRegisters(IrValueSets.Of((RegisterNode)left)));
        }
        if (left is SegmentedPointerNode or AbsolutePointerNode) {
            return AddressPartsOf(left).Then(right.Accept(this)).Then(WriteMemory);
        }
        if (left is CpuFlagNode flag) {
            return right.Accept(this).Then(WritingFlags(flag.FlagMask));
        }
        if (left is FlagRegisterNode) {
            return right.Accept(this).Then(new IrEffects(
                CpuValues.None, CpuValues.StatusFlags | CpuValues.Direction, CpuValues.None,
                IrTokens.None, IrTokens.CpuControl, false, false));
        }
        if (left is FpuControlWordNode) {
            return right.Accept(this).Then(WriteFpuControlWord);
        }
        if (left is HaltedValueNode) {
            return right.Accept(this).Then(WriteHalted);
        }
        if (left is VariableReferenceNode or RegisterLocalNode) {
            return right.Accept(this);
        }
        return left.Accept(this).Then(right.Accept(this));
    }

    private IrEffects AddressPartsOf(ValueNode pointer) => pointer switch {
        SegmentedPointerNode segmented => AddressPartsOfSegmented(segmented),
        AbsolutePointerNode absolute => absolute.AbsoluteAddress.Accept(this),
        _ => IrEffects.None
    };

    private IrEffects AddressPartsOfSegmented(SegmentedPointerNode pointer) {
        // DefaultSegment is rendering information (the printed segment prefix); the access
        // reads the memory through Segment only.
        IrEffects effect = pointer.Segment.Accept(this);
        return effect.Then(pointer.Offset.Accept(this));
    }

    private IrEffects ArgumentsOf(MethodCallNode call) {
        IrEffects effect = IrEffects.None;
        foreach (IVisitableAstNode argument in call.Arguments) {
            effect = effect.Then(argument.Accept(this));
        }
        return effect;
    }

    private static IrEffects ReadingRegisters(CpuValues registers) =>
        new(registers, CpuValues.None, CpuValues.None, IrTokens.None, IrTokens.None, false, false);

    private static IrEffects WritingRegisters(CpuValues registers) =>
        new(CpuValues.None, registers, CpuValues.None, IrTokens.None, IrTokens.None, false, false);

    private static IrEffects ReadingFlags(ushort flagMask) =>
        new(FlagValuesOf(flagMask), CpuValues.None, CpuValues.None,
            ControlTokenOf(flagMask), IrTokens.None, false, false);

    private static IrEffects WritingFlags(ushort flagMask) =>
        new(CpuValues.None, FlagValuesOf(flagMask), CpuValues.None,
            IrTokens.None, ControlTokenOf(flagMask), false, false);

    private static IrTokens ControlTokenOf(ushort flagMask) =>
        (flagMask & (Flags.Interrupt | Flags.Trap)) != 0 ? IrTokens.CpuControl : IrTokens.None;

    private static CpuValues FlagValuesOf(ushort flagMask) {
        CpuValues values = IrValueSets.FromStatusFlags((StatusFlags)flagMask & StatusFlags.All);
        if ((flagMask & Flags.Direction) != 0) {
            values |= CpuValues.Direction;
        }
        return values;
    }

    private static IrEffects OfFlagEffect(FlagEffect flags) =>
        new(IrValueSets.FromStatusFlags(flags.Reads), IrValueSets.FromStatusFlags(flags.MustWrite),
            IrValueSets.FromStatusFlags(flags.MayWrite), IrTokens.None, IrTokens.None, false, false);

    /// <summary>The check reads its slot offsets and the SS register but no memory data. Whether it
    /// may fault is decided by the statement's observed fault edge, so its own
    /// <see cref="IrEffects.MayFault"/> stays clear.</summary>
    public IrEffects VisitStackRangeCheckNode(StackRangeCheckNode node) =>
        node.Offset.Accept(this).Then(new IrEffects(CpuValues.Ss, CpuValues.None, CpuValues.None,
            IrTokens.None, IrTokens.None, false, false));

    private static CpuValues SwapRegisters(ValueNode node) =>
        node is RegisterNode register ? IrValueSets.Of(register) : CpuValues.None;

    private static InvalidOperationException NotAnIrStatement(IVisitableAstNode node) =>
        new($"{node.GetType().Name} is not an IR statement.");

    public IrEffects VisitBlockNode(BlockNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitIfElseNode(IfElseNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitWhileNode(WhileNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitWhileWithExitNode(WhileWithExitNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitGotoNode(GotoNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitLabelNode(LabelNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitEntryDispatcherLabelNode(EntryDispatcherLabelNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitBreakNode(BreakNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitContinueNode(ContinueNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitSwitchNode(SwitchNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitInfiniteLoopNode(InfiniteLoopNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitDoWhileNode(DoWhileNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitPreTestLoopNode(PreTestLoopNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitLocalDeclarationNode(LocalDeclarationNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitRegisterLocalNode(RegisterLocalNode node) => IrEffects.None;
    public IrEffects VisitRegisterWriteBackNode(RegisterWriteBackNode node) => Assign(node.Register, node.Local);
    public IrEffects VisitCpuFaultTryCatchNode(CpuFaultTryCatchNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitInstructionBoundaryNode(InstructionBoundaryNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitInstructionNode(InstructionNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitJumpNearNode(JumpNearNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitJumpFarNode(JumpFarNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitCallNearNode(CallNearNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitCallFarNode(CallFarNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitMoveIpNextNode(MoveIpNextNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitHltNode(HltNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitSelectorNode(SelectorNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitInvalidInstructionNode(InvalidInstructionNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitCpuidNode(CpuidNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitInterruptCallNode(InterruptCallNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitReturnNearNode(ReturnNearNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitReturnFarNode(ReturnFarNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitReturnInterruptNode(ReturnInterruptNode node) => throw NotAnIrStatement(node);
    public IrEffects VisitCallbackNode(CallbackNode node) => throw NotAnIrStatement(node);
}
