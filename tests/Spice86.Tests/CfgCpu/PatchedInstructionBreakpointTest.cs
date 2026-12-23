namespace Spice86.Tests.CfgCpu;

using FluentAssertions;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction.SelfModifying;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.VM.Breakpoint;
using Spice86.Shared.Utils;
using Spice86.Tests.CpuTests.SingleStepTests;

using System.Linq;

using Xunit;

/// <summary>
/// Checks execution breakpoints on an instruction whose opcode changes. The program is a loop of that instruction,
/// at offset 0, and a jump back to it.
/// </summary>
public sealed class PatchedInstructionBreakpointTest : IDisposable {
    private const ushort Segment = 0x2000;
    private const ushort Target = 0x0010;
    private const byte IncAx = 0x40;
    private const byte IncBx = 0x43;
    private const byte IncCx = 0x41;
    private const byte Iret = 0xCF;

    private readonly SingleStepTestMinimalMachine _machine = new(CpuModel.INTEL_80386);
    private int _hits;

    private State State => _machine.State;

    public PatchedInstructionBreakpointTest() {
        Patch(IncAx);
        _machine.Memory.UInt8[Segment, 1] = 0xEB;
        _machine.Memory.UInt8[Segment, 2] = 0xFD;
        _machine.Memory.UInt8[Segment, Target] = IncCx;
        State.IpSegmentedAddress = new SegmentedAddress(Segment, 0);
        _machine.Cpu.SignalEntry();
    }

    public void Dispose() {
        _machine.Dispose();
    }

    [Fact]
    public void BreakpointFiresOncePerExecution() {
        // Arrange
        RunWithBothOpcodes();
        AddBreakpoint(() => { });
        int cycleHits = 0;
        long cyclesBefore = State.Cycles;
        _machine.EmulatorBreakpointsManager.ToggleBreakPoint(
            new UnconditionalBreakPoint(BreakPointType.CPU_CYCLES, (_, _) => cycleHits++, false), true);

        // Act
        Patch(IncAx);
        RunLoopOnce();
        RunLoopOnce();
        Patch(IncBx);
        RunLoopOnce();

        // Assert
        _hits.Should().Be(3);
        cycleHits.Should().Be((int)(State.Cycles - cyclesBefore), "every cycle is still checked");
    }

    [Fact]
    public void ActionThatRedirectsSkipsThePatchedInstruction() {
        // Arrange
        RunWithBothOpcodes();
        (ushort ax, ushort bx) = (State.AX, State.BX);
        AddBreakpoint(() => State.IP = Target);

        // Act
        while (State.CX == 0) {
            _machine.Cpu.ExecuteNext();
        }

        // Assert
        _hits.Should().Be(1);
        (State.AX, State.BX).Should().Be((ax, bx));
    }

    [Fact]
    public void ActionThatPatchesAnAlreadyPatchedInstructionRunsTheNewOne() {
        // Arrange
        RunWithBothOpcodes();
        Patch(IncAx);
        (ushort ax, ushort bx) = (State.AX, State.BX);
        AddBreakpoint(() => Patch(IncBx));

        // Act
        RunLoopOnce();

        // Assert
        _hits.Should().Be(1);
        (State.AX, State.BX).Should().Be((ax, (ushort)(bx + 1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ActionThatPatchesAnUnchangedInstructionRunsTheNewOne(int previousRuns) {
        // Arrange
        for (int i = 0; i < previousRuns; i++) {
            RunLoopOnce();
        }
        AddBreakpoint(() => Patch(IncBx));

        // Act
        RunLoopOnce();
        RunLoopOnce();

        // Assert
        _hits.Should().Be(2);
        (State.AX, State.BX).Should().Be(((ushort)previousRuns, (ushort)2));
    }

    [Fact]
    public void ActionThatPatchesAnUnchangedInstructionLinksTheNewOneToThePreviousInstruction() {
        // Arrange: the jump already leads to the old instruction, and accepts one successor only
        RunLoopOnce();
        RunLoopOnce();
        AddBreakpoint(() => Patch(IncBx));

        // Act
        RunLoopOnce();

        // Assert
        SegmentedAddress patched = new(Segment, 0);
        ICfgNode jump = _machine.Cpu.CfgNodeFeeder.NodeIndex.GetAtAddress(new SegmentedAddress(Segment, 1)).Single();
        SelectorNode selector = jump.Successors.Should().ContainSingle().Which.Should().BeOfType<SelectorNode>().Subject;
        selector.Successors.Should().BeEquivalentTo(_machine.Cpu.CfgNodeFeeder.NodeIndex.GetAtAddress(patched))
            .And.HaveCount(2);
    }

    [Fact]
    public void ActionThatPatchesAnIretInItsPlaceEndsTheInterruptContext() {
        // Arrange: an interrupt handler that starts at offset 0 and returns to the target
        SegmentedAddress returnAddress = new(Segment, Target);
        int depth = _machine.Cpu.ExecutionContextManager.CurrentExecutionContext.Depth;
        _machine.Cpu.ExecutionContextManager.SignalHardwareInterrupt(State.IpSegmentedAddress, returnAddress);
        State.SS = 0x3000;
        State.SP = 0x0100;
        _machine.Memory.UInt16[0x3000, 0x0100] = returnAddress.Offset;
        _machine.Memory.UInt16[0x3000, 0x0102] = returnAddress.Segment;
        AddBreakpoint(() => Patch(Iret));

        // Act
        _machine.Cpu.ExecuteNext();

        // Assert
        State.IpSegmentedAddress.Should().Be(returnAddress);
        _machine.Cpu.ExecutionContextManager.CurrentExecutionContext.Depth.Should().Be(depth);
        _machine.Cpu.ExecutionContextManager.ExecutionContextEntryPoints[new SegmentedAddress(Segment, 0)]
            .Should().Contain(entry => entry.IsReturn, "the iret is what the handler ran");
    }

    /// <summary>Runs the instruction with both opcodes, so that a selector node chooses between them.</summary>
    private void RunWithBothOpcodes() {
        RunLoopOnce();
        RunLoopOnce();
        Patch(IncBx);
        RunLoopOnce();
        _machine.Cpu.CfgNodeFeeder.NodeIndex.GetAtAddress(new SegmentedAddress(Segment, 0))
            .SelectMany(node => node.Predecessors).Should().Contain(node => node is SelectorNode);
    }

    private void RunLoopOnce() {
        do {
            _machine.Cpu.ExecuteNext();
        } while (_machine.Cpu.ExecutionContextManager.CurrentExecutionContext.LastExecuted?.Address.Offset != 1);
    }

    private void Patch(byte opcode) {
        _machine.Memory.UInt8[Segment, 0] = opcode;
    }

    private void AddBreakpoint(Action action) {
        _machine.EmulatorBreakpointsManager.ToggleBreakPoint(new AddressBreakPoint(
            BreakPointType.CPU_EXECUTION_ADDRESS, MemoryUtils.ToPhysicalAddress(Segment, 0), (_, _) => {
                _hits++;
                action();
            }, false), true);
    }
}
