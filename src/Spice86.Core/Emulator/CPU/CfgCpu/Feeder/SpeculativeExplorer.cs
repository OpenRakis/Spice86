namespace Spice86.Core.Emulator.CPU.CfgCpu.Feeder;

using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.Linker;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Parser;
using Spice86.Core.Emulator.CPU.Exceptions;
using Spice86.Core.Emulator.Memory;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

/// <summary>
/// Performs static recursive-descent exploration of the CFG along statically-knowable successor
/// edges, starting from a freshly observed instruction. All nodes created here are marked
/// <see cref="CfgInstruction.SetSpeculative"/> = <c>true</c> and inserted into
/// <see cref="CfgNodeIndex"/>; they are never placed in <see cref="CurrentInstructions"/> or
/// <see cref="PreviousInstructions"/>.
///
/// <para>The explorer emits a fully-formed live graph via <see cref="NodeLinker.Link"/>:
/// edges and blocks are built at explore time using the same reconciliation path as observed edges.
/// On promotion the edges remain in place (in-place flip); on mismatch the pruner sweeps real edges.</para>
///
/// <para>The explorer stops at:</para>
/// <list type="bullet">
///   <item><description>Addresses already holding a node with the same final-field signature (observed or
///     previously speculated): a convergence edge is wired from the predecessor to that existing node.
///     A node with a different opcode at the same address (self-modified variant) does not converge;
///     a distinct variant is minted instead.</description></item>
///   <item><description>Addresses in the <see cref="CfgNodeIndex.PoisonSet"/>.</description></item>
///   <item><description>A zero instruction (<c>00 00</c>) whose two following bytes are also zero: the
///     run is walking a zero-filled buffer. Nothing is remembered, so memory a program later fills
///     with code is decoded normally. A lone zero instruction followed by code is still decoded.</description></item>
///   <item><description>Instructions with no static successors (indirect jumps, RET, IRET, invalid).</description></item>
///   <item><description>CALL successors: the callee entry is enqueued but call-continuations are not
///     (unless under known-safe trust).</description></item>
/// </list>
///
/// <para><b>Known-safe seeding</b> (<see cref="SeedHandler"/> with <see cref="HandlerTrust.KnownSafe"/>): seeds emulator-installed interrupt
/// handler entry points with continuation-following enabled. Under trust, call/int instructions get
/// an eagerly-wired <see cref="InstructionSuccessorType.CallToReturn"/> continuation edge to their
/// <see cref="CfgInstruction.NextInMemoryAddress32"/> (computed from instruction length, never by
/// decoding through a possibly-switchable operand). Trust propagates along intra-routine successors
/// and also crosses into callees, so nested calls reached from a known-safe entry point have their
/// own continuations explored as well.</para>
/// </summary>
public class SpeculativeExplorer {
    /// <summary>
    /// Per-worklist-item data carrying the target address, predecessor, edge type, and trust flag.
    /// Trust (<see cref="FollowContinuations"/>) propagates along intra-routine successors (Normal edges)
    /// and also into callees. Only trusted items eagerly wire <see cref="InstructionSuccessorType.CallToReturn"/>
    /// continuation edges past call/int instructions.
    /// </summary>
    private readonly record struct ExploreItem(
        SegmentedAddress Target,
        CfgInstruction? Predecessor,
        InstructionSuccessorType EdgeType,
        bool FollowContinuations);

    private readonly IMemory _memory;
    private readonly InstructionParser _instructionParser;
    private readonly CfgNodeIndex _nodeIndex;
    private readonly NodeLinker _nodeLinker;
    private readonly Func<ushort, uint, byte> _readCodeByte;

    public SpeculativeExplorer(IMemory memory, InstructionParser instructionParser, CfgNodeIndex nodeIndex, NodeLinker nodeLinker) {
        _memory = memory;
        _instructionParser = instructionParser;
        _nodeIndex = nodeIndex;
        _nodeLinker = nodeLinker;
        _readCodeByte = SneakilyReadCodeByte;
    }

    /// <summary>
    /// Enqueues all statically-reachable successors of <paramref name="observed"/> that are not
    /// yet in the index or poison set, then drains the worklist by speculatively decoding each
    /// address in turn. Wires full successor/predecessor edges with block reconciliation between
    /// each predecessor and its explored target via <see cref="NodeLinker.Link"/>.
    /// All items are untrusted (no continuation-following).
    /// </summary>
    public void ExploreFrom(CfgInstruction observed) {
        Queue<ExploreItem> worklist = new();
        EnqueueStaticSuccessors(observed, worklist, followContinuations: false);
        Drain(worklist);
    }

    /// <summary>
    /// Only known-safe walks follow call continuations and poison invalid addresses.
    /// Guest handlers can change between installs, so only skip parsing when the bytes match.
    /// </summary>
    internal CfgInstruction? SeedHandler(SegmentedAddress entry, HandlerTrust trust) {
        bool knownSafe = trust == HandlerTrust.KnownSafe;
        // A reloaded emulator handler can already have a block, even if its address is poisoned.
        if (knownSafe && _nodeIndex.HasAddress(entry)) {
            return _nodeIndex.GetAtAddress(entry).FirstOrDefault(node => node.ContainingBlock is not null);
        }
        if (_nodeIndex.PoisonSet.Contains(entry)) {
            return null;
        }
        if (!knownSafe && _nodeIndex.GetAtAddressMatchingBytes(entry, _readCodeByte) is { } existing) {
            return existing;
        }
        Queue<ExploreItem> worklist = new();
        CfgInstruction? root = Decode(new ExploreItem(entry, null, InstructionSuccessorType.Normal,
            FollowContinuations: knownSafe), worklist, poisonOnInvalid: knownSafe);
        Drain(worklist, poisonOnInvalid: knownSafe);
        return root;
    }

    /// <summary>
    /// Returns false only when discovery could still supply the matching source instruction.
    /// A stale variant at the same address must not receive the edge.
    /// </summary>
    internal bool TryProcessCallTarget(SegmentedAddress source, SegmentedAddress target) {
        if (_nodeIndex.PoisonSet.Contains(source) || _nodeIndex.PoisonSet.Contains(target)) {
            return true;
        }
        CfgInstruction sourceCandidate = _instructionParser.ParseInstructionAt(source);
        if (sourceCandidate.IsInvalid) {
            return true;
        }
        CfgInstruction? sourceNode = _nodeIndex.GetAtAddressMatchingFinalSignature(source, sourceCandidate.SignatureFinal);
        if (sourceNode is null) {
            return false;
        }
        // Continuation-following, like known-safe seeding: the reported target is typically
        // emulator-installed stub code whose callback instructions must be stepped over to reach
        // the whole routine (and the next switchable call site) in one pass.
        Queue<ExploreItem> worklist = new();
        worklist.Enqueue(new ExploreItem(target, sourceNode, InstructionSuccessorType.Normal, FollowContinuations: true));
        Drain(worklist);
        return true;
    }

    // Iteratively decodes and links all reachable instructions from the worklist.
    private void Drain(Queue<ExploreItem> worklist, bool poisonOnInvalid = true) {
        while (worklist.TryDequeue(out ExploreItem item)) {
            Decode(item, worklist, poisonOnInvalid);
        }
    }

    /// <summary>
    /// Decodes one work item: converges onto the indexed node for the same instruction when there
    /// is one, otherwise inserts the freshly parsed candidate and enqueues its successors.
    /// </summary>
    /// <returns>The existing or new node at the item's address, or <see langword="null"/> when the
    /// address is poisoned, undecodable, or the start of a zero-filled region.</returns>
    private CfgInstruction? Decode(ExploreItem item, Queue<ExploreItem> worklist, bool poisonOnInvalid) {
        SegmentedAddress address = item.Target;
        if (_nodeIndex.PoisonSet.Contains(address)) {
            return null;
        }
        CfgInstruction candidate;
        try {
            candidate = _instructionParser.ParseInstructionAt(address);
        } catch (CpuGeneralProtectionFaultException) when (!poisonOnInvalid) {
            // An opcode fetch can cross the segment limit. A later install may decode successfully.
            return null;
        }
        if (candidate.IsInvalid) {
            if (poisonOnInvalid) {
                _nodeIndex.PoisonSet.Add(address);
            }
            return null;
        }
        // Converge only onto a node that is the SAME instruction (same final-field signature)
        // as the bytes currently in memory. Matching by address alone would wire a predecessor
        // to an unrelated self-modified variant living at the same address.
        // This links directly to that node rather than through a SelectorNode; that is safe
        // because a node reached this way is always non-live (speculative) or re-checked against
        // memory before execution (an observed node goes stale and gets reconciled the moment its
        // bytes actually change - see CfgNodeFeeder.DetermineToExecute), so a wrong guess here can
        // never be executed silently. SelectorNodes are only ever created between two observed
        // (non-speculative) variants once a real conflict is proven; see NodeLinker.CreateSelectorNodeBetween.
        CfgInstruction? existing = _nodeIndex.GetAtAddressMatchingFinalSignature(address, candidate.SignatureFinal);
        if (existing is not null) {
            if (item.Predecessor is not null) {
                _nodeLinker.Link(item.EdgeType, item.Predecessor, existing);
            }
            return existing;
        }
        if (StartsZeroChain(candidate)) {
            return null;
        }
        candidate.SetSpeculative(true);
        _nodeIndex.Insert(candidate);
        if (item.Predecessor is not null) {
            _nodeLinker.Link(item.EdgeType, item.Predecessor, candidate);
        }
        EnqueueSuccessorsForNode(candidate, worklist, item.FollowContinuations);
        return candidate;
    }

    /// <summary>
    /// Whether <paramref name="candidate"/> is a <c>00 00</c> instruction whose two bytes in memory
    /// after it are also zero: the start of a zero-filled region rather than real code.
    /// </summary>
    private bool StartsZeroChain(CfgInstruction candidate) {
        if (candidate.Length != 2
            || candidate.Signature.SignatureValue[0] != 0
            || candidate.Signature.SignatureValue[1] != 0) {
            return false;
        }
        SegmentedAddress32 next = candidate.NextInMemoryAddress32;
        return SneakilyReadCodeByte(next.Segment, next.Offset) == 0
            && SneakilyReadCodeByte(next.Segment, next.Offset + 1) == 0;
    }

    /// <summary>Reads one byte at the physical address the CPU would fetch it from: the offset is
    /// translated like a code access (the 8086 MMU wraps it to 16 bits), the A20 gate is applied,
    /// and no memory read breakpoint fires.</summary>
    private byte SneakilyReadCodeByte(ushort segment, uint offset) {
        uint physical = _memory.Mmu.TranslateAddress(segment, offset);
        return _memory.SneakilyRead(_memory.A20Gate.TransformAddress(physical));
    }

    /// <summary>
    /// Classifies and enqueues successors of <paramref name="node"/> according to its instruction kind
    /// and the current trust level. Under trust, call/int instructions additionally get their
    /// continuation address enqueued as a <see cref="InstructionSuccessorType.CallToReturn"/> item.
    /// For callback instructions (Kind=None, MaxSuccessorsCount=null) under trust, the continuation
    /// is enqueued as a Normal successor since the parser does not register static successors for them.
    /// </summary>
    private void EnqueueSuccessorsForNode(CfgInstruction node, Queue<ExploreItem> worklist, bool followContinuations) {
        EnqueueStaticSuccessors(node, worklist, followContinuations);
        if (!followContinuations) {
            return;
        }
        if (node.IsCall) {
            EnqueueContinuation(node, worklist, InstructionSuccessorType.CallToReturn);
        } else if (node.StaticSuccessorAddresses.Count == 0 && node.MaxSuccessorsCount is null && !node.IsReturn && !node.IsJump && !node.IsInvalid) {
            EnqueueContinuation(node, worklist, InstructionSuccessorType.Normal);
        }
    }

    /// <summary>
    /// Enqueues the call/int continuation address (NextInMemoryAddress32). The continuation address
    /// is computed from instruction length, never by decoding the operand. Only reached under trust,
    /// so the item always follows continuations.
    /// </summary>
    private void EnqueueContinuation(CfgInstruction callNode, Queue<ExploreItem> worklist, InstructionSuccessorType edgeType) {
        SegmentedAddress continuation = callNode.NextInMemoryAddress32.ToSegmentedAddress();
        if (_nodeIndex.PoisonSet.Contains(continuation)) {
            return;
        }
        worklist.Enqueue(new ExploreItem(continuation, callNode, edgeType, FollowContinuations: true));
    }

    private void EnqueueStaticSuccessors(CfgInstruction instruction, Queue<ExploreItem> worklist, bool followContinuations) {
        foreach (SegmentedAddress successor in instruction.StaticSuccessorAddresses.Where(address => !_nodeIndex.PoisonSet.Contains(address))) {
            worklist.Enqueue(new ExploreItem(successor, instruction, InstructionSuccessorType.Normal, followContinuations));
        }
    }
}
