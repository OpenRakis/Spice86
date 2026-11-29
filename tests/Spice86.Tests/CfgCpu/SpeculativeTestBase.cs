namespace Spice86.Tests.CfgCpu;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionExecutor.Expressions;
using Spice86.Core.Emulator.CPU.CfgCpu.Linker;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Parser;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.LoadableFile;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.Mmu;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Utils;

using System;

/// <summary>
/// Shared base class for speculative execution tests providing common infrastructure
/// (memory, state, parser, node index, linker, compiler) and utility helpers.
/// </summary>
public abstract class SpeculativeTestBase : IDisposable {
    private const byte Nop = 0x90;

    protected readonly Memory Memory;
    protected readonly WatchedPointerCells WatchedCells;
    protected readonly AddressReadWriteBreakpoints MemoryBreakpoints;
    protected readonly State State;
    protected readonly InstructionParser Parser;
    protected readonly InstructionReplacerRegistry ReplacerRegistry;
    protected readonly CfgNodeIndex NodeIndex;
    protected readonly NodeLinker NodeLinker;
    protected readonly SequentialIdAllocator IdAllocator;
    protected readonly CfgNodeExecutionCompiler Compiler;
    protected readonly ILogger LoggerService;
    protected readonly LoadedImageRegistry ImageRegistry;
    protected readonly ChangedMemoryMap ChangedMemoryMap;
    protected readonly InstalledInterruptHandlers InstalledInterrupts;
    protected readonly InterruptVectorTable InterruptVectors;
    protected readonly FunctionCatalogue Catalogue = new();

    protected SpeculativeTestBase() {
        IdAllocator = new SequentialIdAllocator();
        MemoryBreakpoints = new AddressReadWriteBreakpoints();
        Memory = new Memory(MemoryBreakpoints, new Ram(0x100000), new A20Gate(), new RealModeMmu8086(), false);
        WatchedCells = new WatchedPointerCells(Memory, MemoryBreakpoints);
        State = new State(CpuModel.INTEL_80286);
        Parser = new InstructionParser(Memory, State, IdAllocator);
        ReplacerRegistry = new InstructionReplacerRegistry();
        NodeIndex = new CfgNodeIndex(ReplacerRegistry);
        LoggerService = Substitute.For<ILogger>();
        Compiler = new CfgNodeExecutionCompiler(new CfgNodeExecutionCompilerMonitor(LoggerService), LoggerService, JitMode.InterpretedOnly, TestJitSettings.Rewriter, TestJitSettings.GeneratorIr);
        NodeLinker = new NodeLinker(ReplacerRegistry, Compiler, IdAllocator);
        ImageRegistry = new LoadedImageRegistry();
        ChangedMemoryMap = new ChangedMemoryMap(Memory, MemoryBreakpoints, ImageRegistry);
        InstalledInterrupts = new InstalledInterruptHandlers([]);
        InterruptVectors = new InterruptVectorTable(Memory);
    }

    protected SpeculativeExplorer CreateExplorer() =>
        new(ReplacerRegistry, Memory, Parser, NodeIndex, NodeLinker, ChangedMemoryMap, InstalledInterrupts, InterruptVectors, Catalogue,
            WatchedCells, State, LoggerService);

    protected CfgInstruction CreateSpeculativeNode(SegmentedAddress address) {
        uint physAddr = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset);
        Memory.UInt8[physAddr] = Nop;
        CfgInstruction node = Parser.ParseInstructionAt(address);
        node.SetSpeculative(true);
        NodeIndex.Insert(node);
        return node;
    }

    protected CfgInstruction CreateObservedNode(SegmentedAddress address) {
        uint physAddr = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset);
        Memory.UInt8[physAddr] = Nop;
        CfgInstruction node = Parser.ParseInstructionAt(address);
        NodeIndex.Insert(node);
        return node;
    }

    /// <summary>Segment of the routines <see cref="DecodeRoutine"/> writes.</summary>
    protected const ushort Seg = 0xF000;

    /// <summary>Writes <paramref name="bytes"/> at <paramref name="offset"/> in segment
    /// <see cref="Seg"/>, decodes each instruction in order and inserts it into the node index.
    /// Returns the decoded nodes in address order.</summary>
    protected List<CfgInstruction> DecodeRoutine(ushort offset, params byte[] bytes) {
        uint physical = MemoryUtils.ToPhysicalAddress(Seg, offset);
        for (int i = 0; i < bytes.Length; i++) {
            Memory.UInt8[physical + (uint)i] = bytes[i];
        }
        List<CfgInstruction> nodes = [];
        ushort cursor = offset;
        ushort end = (ushort)(offset + bytes.Length);
        while (cursor < end) {
            CfgInstruction node = Parser.ParseInstructionAt(new SegmentedAddress(Seg, cursor));
            NodeIndex.Insert(node);
            nodes.Add(node);
            cursor += (ushort)node.Length;
        }
        return nodes;
    }

    protected static SegmentedAddress At(ushort offset) => new(Seg, offset);

    /// <summary>Plays the CPU side of an observed near <c>call</c> at <paramref name="callOffset"/>
    /// (segment F000) to <paramref name="calleeOffset"/>: writes and decodes the call, reports it
    /// to <paramref name="preservation"/> as executed, and leaves SP and IP as the call does.
    /// Returns the instruction after the call.</summary>
    private protected CfgInstruction EnterObservedCall(ObservedCallPreservation preservation, ushort callOffset,
        ushort calleeOffset) {
        const ushort segment = 0xF000;
        ushort continuationOffset = (ushort)(callOffset + 3);
        ushort relative = (ushort)(calleeOffset - continuationOffset);
        uint physical = MemoryUtils.ToPhysicalAddress(segment, callOffset);
        Memory.UInt8[physical] = 0xE8;
        Memory.UInt16[physical + 1] = relative;
        Memory.UInt8[physical + 3] = Nop;
        CfgInstruction call = Parser.ParseInstructionAt(new SegmentedAddress(segment, callOffset));
        CfgInstruction continuation = Parser.ParseInstructionAt(new SegmentedAddress(segment, continuationOffset));
        State.CS = segment;
        State.IP = callOffset;
        preservation.BeforeTransfer(call);
        State.SP = (ushort)(State.SP - 2);
        State.IP = calleeOffset;
        preservation.AfterTransfer(call, faulted: false);
        return continuation;
    }

    /// <summary>Plays a <c>ret</c> (decoded at F000:0E00) to <paramref name="continuation"/>: pops the
    /// return address plus <paramref name="extraPop"/> bytes and reports the return as executed.</summary>
    private protected void ReturnFromObservedCall(ObservedCallPreservation preservation, CfgInstruction continuation,
        ushort extraPop = 0) {
        SegmentedAddress retAddress = new(0xF000, 0x0E00);
        Memory.UInt8[MemoryUtils.ToPhysicalAddress(retAddress.Segment, retAddress.Offset)] = 0xC3;
        CfgInstruction ret = Parser.ParseInstructionAt(retAddress);
        preservation.BeforeTransfer(ret);
        State.SP = (ushort)(State.SP + 2 + extraPop);
        State.IP = continuation.Address.Offset;
        preservation.AfterTransfer(ret, faulted: false);
    }

    protected static void WireEdge(ICfgNode from, ICfgNode to) {
        from.Successors.Add(to);
        to.Predecessors.Add(from);
        SuccessorInvariant.Refresh(from);
        from.UpdateSuccessorCache();
    }

    protected void WriteNop(SegmentedAddress address) {
        uint physAddr = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset);
        Memory.UInt8[physAddr] = Nop;
    }

    protected void WriteRet(SegmentedAddress address) {
        uint physAddr = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset);
        Memory.UInt8[physAddr] = 0xC3;
    }

    protected void WriteJmpShort(SegmentedAddress address, sbyte relativeOffset) {
        uint physAddr = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset);
        Memory.UInt8[physAddr] = 0xEB;
        Memory.Int8[physAddr + 1] = relativeOffset;
    }

    protected CfgInstruction WriteNopAndParse(SegmentedAddress address) {
        uint physAddr = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset);
        Memory.UInt8[physAddr] = Nop;
        CfgInstruction instruction = Parser.ParseInstructionAt(address);
        return instruction;
    }

    protected CfgInstruction WriteConditionalJnzAndParse(SegmentedAddress address, sbyte relativeOffset) {
        uint physAddr = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset);
        Memory.UInt8[physAddr] = 0x75;
        Memory.Int8[physAddr + 1] = relativeOffset;
        CfgInstruction instruction = Parser.ParseInstructionAt(address);
        return instruction;
    }

    /// <summary>
    /// Builds a fully-wired <see cref="InstructionsFeeder"/> over the shared memory and state with
    /// speculative exploration enabled and a reachability pruner installed, mirroring the production
    /// wiring. Lets cold-path tests drive the real promote/discard flow without repeating the
    /// breakpoint/feeder/pruner bootstrap.
    /// </summary>
    protected InstructionsFeeder CreateSpeculativeFeeder() {
        AddressReadWriteBreakpoints ioBreakpoints = new();
        EmulatorBreakpointsManager breakpointsManager =
            new(new PauseHandler(LoggerService), State, Memory, MemoryBreakpoints, ioBreakpoints);
        InstructionsFeeder feeder = new(breakpointsManager, Memory, State, ReplacerRegistry,
            Compiler, IdAllocator, nodeLinker: NodeLinker, ChangedMemoryMap, InstalledInterrupts, InterruptVectors, Catalogue,
            new WatchedPointerCells(Memory, MemoryBreakpoints), LoggerService);
        return feeder;
    }

    public virtual void Dispose() {
        Compiler.Dispose();
    }
}
