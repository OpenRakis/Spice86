namespace Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionExecutor;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction.Prefix;
using Spice86.Core.Emulator.CPU.Exceptions;
using Spice86.Shared.Emulator.Memory;

using InstructionNode = Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction.InstructionNode;

using System.Collections.Immutable;
using System.Linq;

/// <summary>
/// Base of all the instructions: Prefixes (optional) and an opcode that can be either one or 2 bytes.
/// </summary>
public sealed class CfgInstruction : CfgNode {
    /// <summary>
    /// Classifies the control-flow role of this instruction.
    /// </summary>
    public InstructionKind Kind { get; init; } = InstructionKind.None;

    /// <summary>True when this instruction is a RET or IRET.</summary>
    public bool IsReturn => Kind.HasFlag(InstructionKind.Return);

    /// <summary>True when this instruction is a CALL.</summary>
    public bool IsCall => Kind.HasFlag(InstructionKind.Call);

    /// <summary>True when this instruction is a call that can also fall through to the next instruction (INTO).</summary>
    public bool IsConditionalCall => Kind.HasFlag(InstructionKind.Call | InstructionKind.Conditional);

    /// <summary>True when this instruction is a JMP (any form).</summary>
    public bool IsJump => Kind.HasFlag(InstructionKind.Jump);

    /// <summary>True when this instruction represents an invalid opcode.</summary>
    public bool IsInvalid => Kind.HasFlag(InstructionKind.Invalid);

    private bool _canCauseContextRestore;

    /// <inheritdoc />
    public override bool CanCauseContextRestore => _canCauseContextRestore;

    /// <summary>Marks this instruction as one that can restore execution context (e.g., IRET).</summary>
    internal void EnableCanCauseContextRestore() => _canCauseContextRestore = true;

    /// <summary>
    /// The call that corresponds to this return instruction, with the successor type the
    /// call-to-return-target edge must carry. Only meaningful when <see cref="IsReturn"/> is <c>true</c>.
    /// </summary>
    public CorrespondingCall? CurrentCorrespondingCall { get; set; }

    /// <summary>
    /// The addresses this return instruction went to while no tracked call matched it, so it was used as a
    /// jump. The same instruction can also have returned a call to one of these addresses.
    /// </summary>
    public ISet<SegmentedAddress> ReturnJumpTargets { get; } = new HashSet<SegmentedAddress>();

    private InstructionNode? _instructionAst;
    private IVisitableAstNode? _executionAst;

    /// <summary>
    /// Attaches pre-built ASTs produced by the parser.
    /// Each specific parser calls it once, immediately after all fields are registered.
    /// <see cref="Parser.InstructionParser"/> calls it again to add the interrupt shadow to an SS write.
    /// </summary>
    internal void AttachAsts(InstructionNode instructionAst, IVisitableAstNode executionAst) {
        _instructionAst = instructionAst;
        _executionAst = executionAst;
    }

    /// <summary>
    /// Instructions are born observed (not speculative).
    /// </summary>
    private bool _isSpeculative;

    /// <summary>
    /// Instructions are born live.
    /// </summary>
    private bool _isLive = true;

    /// <summary>
    /// Explicit block-terminator flag. Set ONLY by the parser via
    /// <see cref="EndBlockAfterFallthrough"/>. Combined with <see cref="Kind"/> and the
    /// live <see cref="CfgNode.MaxSuccessorsCount"/> in <see cref="IsBlockTerminator"/>.
    /// </summary>
    private bool _explicitBlockTerminator;

    /// <summary>
    /// Stored explicit block-starter flag. Set ONLY by the parser via
    /// <see cref="MarkAsBlockStarter"/> and surfaced by <see cref="IsBlockStarter"/>.
    /// </summary>
    private bool _isBlockStarter;

    /// <summary>
    /// Forces the end of this instruction's <see cref="CfgBlock"/> while execution still falls through to the next
    /// instruction in memory (e.g. <c>STI</c>, <c>POPF</c>): marks it as a block terminator and registers that next
    /// instruction as its static successor. Intended to be called by parsers once the instruction is fully parsed.
    /// </summary>
    internal void EndBlockAfterFallthrough() {
        _explicitBlockTerminator = true;
        RegisterStaticSuccessorAddress(NextInMemoryAddress32.ToSegmentedAddress());
    }

    /// <summary>
    /// Marks this instruction as forcing the start of a new <see cref="CfgBlock"/>.
    /// Intended to be called by parsers (e.g. for <c>CLI</c>) immediately after parsing
    /// the instruction. Has no effect on already-set state (the flag is monotonic).
    /// </summary>
    internal void MarkAsBlockStarter() => _isBlockStarter = true;

    public CfgInstruction(int id, SegmentedAddress address, InstructionField<ushort> opcodeField,
        List<InstructionPrefix> prefixes, int? maxSuccessorsCount)
        : base(id, address, maxSuccessorsCount) {
        InstructionPrefixes = prefixes;
        PrefixFields = prefixes.Select(prefix => prefix.PrefixField).ToList();
        foreach (InstructionPrefix prefix in prefixes) {
            if (prefix is SegmentOverrideInstructionPrefix instructionPrefix) {
                SegmentOverrideInstructionPrefix = instructionPrefix;
            } else if (prefix is OperandSize32Prefix size32Prefix) {
                OperandSize32Prefix = size32Prefix;
            } else if (prefix is AddressSize32Prefix addressSize32Prefix) {
                AddressSize32Prefix = addressSize32Prefix;
            } else if (prefix is RepPrefix repPrefix) {
                RepPrefix = repPrefix;
            } else if (prefix is LockPrefix lockPrefix) {
                LockPrefix = lockPrefix;
            }
        }

        OpcodeField = opcodeField;
        AddFields(PrefixFields);
        AddField(OpcodeField);
    }

    /// <summary>
    /// To call after constructor to calculate instruction length
    /// </summary>
    private void UpdateLength() {
        Length = (byte)FieldsInOrder.Sum(field => field.Length);
        NextInMemoryAddress32 = new(Address.Segment, (uint)Address.Offset + Length);
    }

    /// <summary>
    /// <inheritdoc />
    /// </summary>
    public Dictionary<SegmentedAddress, ICfgNode> SuccessorsPerAddress { get; private set; } = new();

    /// <summary>
    /// <inheritdoc />
    /// </summary>
    public Dictionary<InstructionSuccessorType, ISet<ICfgNode>> SuccessorsPerType { get; } = new();

    /// <summary>
    /// True once this call has had a <see cref="InstructionSuccessorType.Normal"/> edge to the instruction after it
    /// in memory: an INTO that fell through, or a call that targets that instruction. Only then can the return of
    /// the call add a second type to the edge. Kept as a flag because the linker reads it at every return.
    /// </summary>
    public bool CallReachesNextInMemoryDirectly { get; private set; }

    /// <summary>
    /// Adds <paramref name="successor"/> to the successors of the given <paramref name="type"/>.
    /// </summary>
    internal void AddSuccessorOfType(InstructionSuccessorType type, ICfgNode successor) {
        if (!SuccessorsPerType.TryGetValue(type, out ISet<ICfgNode>? successorsForType)) {
            successorsForType = new HashSet<ICfgNode>();
            SuccessorsPerType[type] = successorsForType;
        }
        successorsForType.Add(successor);
        if (type == InstructionSuccessorType.Normal && IsCall
            && successor.Address == NextInMemoryAddress32.ToSegmentedAddress()) {
            CallReachesNextInMemoryDirectly = true;
        }
    }

    /// <summary>
    /// Successors whose edge from this node was wired speculatively (created by the explorer while the
    /// target was speculative), as opposed to being observed during execution. The recorded successor
    /// type of such an edge is a speculative guess (typically a Normal fallthrough); when observed
    /// execution later reaches the same target via a different edge type, the observed type replaces
    /// the speculative one. Membership is dropped once an observed link confirms or re-types the edge.
    /// </summary>
    public ISet<ICfgNode> SpeculativelyWiredSuccessors { get; } = new HashSet<ICfgNode>();

    public override void UpdateSuccessorCache() {
        SuccessorsPerAddress = Successors.ToDictionary(node => node.Address);
    }

    public override ICfgNode? GetNextSuccessor(InstructionExecutionHelper helper) {
        if (UniqueSuccessor is not null) {
            return UniqueSuccessor;
        }
        SuccessorsPerAddress.TryGetValue(helper.State.IpSegmentedAddress, out ICfgNode? res);
        return res;
    }

    public override bool IsLive => _isLive;

    /// <inheritdoc />
    public override bool IsSpeculative => _isSpeculative;

    /// <inheritdoc />
    /// <remarks>
    /// Re-evaluated on every read so that any change to <see cref="CfgNode.MaxSuccessorsCount"/>
    /// (e.g. via <see cref="IncreaseMaxSuccessorsCount"/>) is automatically reflected without
    /// callers needing to refresh anything. The <see cref="CfgNode.MaxSuccessorsCount"/> portion
    /// treats <c>null</c> (unbounded) as "not equal to 1" and therefore terminator.
    /// </remarks>
    public override bool IsBlockTerminator =>
        _explicitBlockTerminator
        || (Kind & (InstructionKind.Jump | InstructionKind.Call | InstructionKind.Return)) != 0
        || MaxSuccessorsCount != 1;

    /// <inheritdoc />
    public override bool IsBlockStarter => _isBlockStarter;

    /// <inheritdoc />
    /// <remarks>
    /// Set exclusively by <see cref="Linker.NodeLinker"/> when this instruction is appended to a
    /// <see cref="CfgBlock"/>. Never cleared on eviction from the current-instructions cache.
    /// </remarks>
    public override CfgBlock? ContainingBlock { get; set; }

    public List<FieldWithValue> FieldsInOrder { get; } = new();

    internal void AddField(FieldWithValue fieldWithValue) {
        FieldsInOrder.Add(fieldWithValue);
        UpdateLength();
    }

    internal void AddFields(IEnumerable<FieldWithValue> fieldWithValues) {
        fieldWithValues.ToList().ForEach(AddField);
    }

    public SegmentOverrideInstructionPrefix? SegmentOverrideInstructionPrefix { get; }
    public OperandSize32Prefix? OperandSize32Prefix { get; }
    public AddressSize32Prefix? AddressSize32Prefix { get; }
    public RepPrefix? RepPrefix { get; }

    public LockPrefix? LockPrefix { get; }
    public byte Length { get; private set; }

    /// <summary>The 32-bit segmented address of the instruction that follows this one in memory.
    /// The offset is the raw sum of the instruction's offset and its length, and may exceed 0xFFFF
    /// for instructions that cross the 64 KB real-mode segment boundary.
    /// Callers that need a real-mode IP value must cast the offset to <see cref="ushort"/>.
    /// </summary>
    public SegmentedAddress32 NextInMemoryAddress32 { get; private set; }

    public List<InstructionPrefix> InstructionPrefixes { get; }

    /// <summary>
    /// List of prefixes for this instruction
    /// </summary>
    public List<InstructionField<byte>> PrefixFields { get; }

    /// <summary>
    /// Opcode
    /// </summary>
    public InstructionField<ushort> OpcodeField { get; }

    /// <summary>
    /// What allows to uniquely identify the instruction among other at the same address.
    /// Usually all the fields except in some cases when they are modified (example imm value or disp), in this case instead of bytes there will be nulls
    /// </summary>
    public Signature Signature {
        get {
            ImmutableList<byte?> signatureBytes = ComputeSignatureBytes(FieldsInOrder);
            return new Signature(signatureBytes);
        }
    }

    /// <summary>
    /// Same as Signature but only aggregates final fields, ignoring those that can change.
    /// </summary>
    public Signature SignatureFinal {
        get {
            ImmutableList<byte?> signatureBytes = ComputeSignatureBytes(FieldsInOrder
                .Where(x => x.Final));
            return new Signature(signatureBytes);
        }
    }

    private ImmutableList<byte?> ComputeSignatureBytes(IEnumerable<FieldWithValue> bytes) {
        return bytes
            .Select(field => field.SignatureValue)
            .SelectMany(i => i)
            .ToImmutableList();
    }
    
    /// <summary>
    /// Updates the live state of this instruction.
    /// </summary>
    /// <remarks>
    /// On an actual transition (when <paramref name="isLive"/> differs from the current value),
    /// notifies the <see cref="ContainingBlock"/> exactly once via
    /// <see cref="CfgBlock.OnContainedInstructionLiveChanged"/> so the block's non-live
    /// instruction counter stays in sync. No-op if the live state is unchanged.
    /// </remarks>
    public void SetLive(bool isLive) {
        if (_isLive == isLive) {
            return;
        }
        _isLive = isLive;
        ContainingBlock?.OnContainedInstructionLiveChanged(isLive);
    }

    /// <summary>
    /// Updates the speculative state of this instruction.
    /// </summary>
    /// <remarks>
    /// On an actual transition notifies the <see cref="ContainingBlock"/> exactly once via
    /// <see cref="CfgBlock.OnContainedInstructionSpeculativeChanged"/> so the block's speculative
    /// counter stays in sync. A speculative instruction is always non-live; promotion (clearing the
    /// speculative flag) is the only direction that matters for <see cref="SetLive"/>.
    /// No-op if the speculative state is unchanged.
    /// </remarks>
    public override void SetSpeculative(bool isSpeculative) {
        if (_isSpeculative == isSpeculative) {
            return;
        }
        _isSpeculative = isSpeculative;
        if (isSpeculative) {
            SetLive(false);
        }
        ContainingBlock?.OnContainedInstructionSpeculativeChanged(isSpeculative);
    }

    /// <summary>
    /// Returns the pre-built display AST set by <see cref="AttachAsts"/>.
    /// </summary>
    public override InstructionNode DisplayAst {
        get {
            if (_instructionAst is not null) {
                return _instructionAst;
            }
            throw new InvalidOperationException(
                $"AttachAsts must be called before accessing DisplayAst for {GetType().Name} at {Address}");
        }
    }

    /// <summary>
    /// Returns the pre-built execution AST set by <see cref="AttachAsts"/>.
    /// </summary>
    public override IVisitableAstNode ExecutionAst {
        get {
            if (_executionAst is not null) {
                return _executionAst;
            }
            throw new InvalidOperationException(
                $"AttachAsts must be called before accessing ExecutionAst for {GetType().Name} at {Address}");
        }
    }

    /// <summary>
    /// Statically-known successor addresses derived from the instruction's decode-time operands.
    /// Populated by parsers for instructions with immediate branch
    /// targets (Jcc, Jcxz, Loop, near/short jmp imm, near/far call imm). Empty for indirect, RET,
    /// IRET, and other forms where the target is not statically knowable.
    /// For conditional jumps and loops this contains two entries (taken, fall-through);
    /// for unconditional direct jumps/calls it contains the single target.
    /// For non-terminator instructions it contains the single fall-through (NextInMemoryAddress32).
    /// Every static successor is a Normal control-flow edge; runtime-only classifications
    /// (call continuations, misaligned returns, CPU faults) are wired elsewhere, never here.
    /// </summary>
    public IReadOnlyList<SegmentedAddress> StaticSuccessorAddresses => _staticSuccessorAddresses;

    private readonly List<SegmentedAddress> _staticSuccessorAddresses = new();

    /// <summary>
    /// Records a statically-known successor address. Called by parsers at creation time.
    /// </summary>
    internal void RegisterStaticSuccessorAddress(SegmentedAddress address) {
        _staticSuccessorAddresses.Add(address);
    }

    public void IncreaseMaxSuccessorsCount(SegmentedAddress target) {
        if (MaxSuccessorsCount is not null && !SuccessorsPerAddress.ContainsKey(target)) {
            // Ensure the subsequent link attempt will be done
            CanHaveMoreSuccessors = true;
            MaxSuccessorsCount++;
            // Reset it. Will not be used anymore if MaxSuccessorsCount is now more than 1 or null.
            UniqueSuccessor = null;
        }
    }
}