namespace Spice86.Tests.CfgCpu;

using FluentAssertions;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.VM.Breakpoint;
using Spice86.Shared.Utils;
using Spice86.Tests.CpuTests.SingleStepTests;
using Spice86.Tests.Utility;

using System.Linq;

using Xunit;

/// <summary>
/// Checks that the CPU runs the instruction at CS:IP after a debugger or a tool changed CS:IP between two steps.
/// </summary>
public sealed class ExternalRedirectTest : IDisposable {
    private const ushort Segment = 0x2000;
    private const ushort Target = 0x0010;

    private readonly SingleStepTestMinimalMachine _machine = new(CpuModel.INTEL_80386);

    private State State => _machine.State;

    public void Dispose() {
        _machine.Dispose();
    }

    [Fact]
    public void RedirectRunsTheNewInstructionInsteadOfTheQueuedNode() {
        // Arrange: inc ax / inc bx / jmp 0000 ran twice, so the loop block is queued again
        StartProgram(0x40, 0x43, 0xEB, 0xFC);
        RunLoopOnce();
        RunLoopOnce();
        ushort axBefore = State.AX;

        // Act
        State.IpSegmentedAddress = new SegmentedAddress(Segment, Target);
        _machine.Cpu.ExecuteNext();

        // Assert
        State.CX.Should().Be(1, "the instruction at the new CS:IP must run");
        State.AX.Should().Be(axBefore, "the queued node must not run");
        NodeAt(Target).Predecessors.Should().BeEmpty("the program itself never jumped there");
    }

    [Fact]
    public void RedirectBeforeTheNextNodeIsKnownDoesNotLinkTheLastInstructionToTheNewAddress() {
        // Arrange: inc ax ran once, so its successor is not known yet
        StartProgram(0x40, 0x43);
        _machine.Cpu.ExecuteNext();

        // Act: jump elsewhere, then run the start of the program again
        State.IP = Target;
        _machine.Cpu.ExecuteNext();
        State.IP = 0;
        _machine.Cpu.ExecuteNext();
        _machine.Cpu.ExecuteNext();

        // Assert
        State.AX.Should().Be(2);
        State.BX.Should().Be(1, "inc bx follows inc ax");
        State.CX.Should().Be(1);
        NodeAt(0).Successors.Select(node => node.Address.Offset).Should().Equal(0x0001);
    }

    [Fact]
    public void RedirectDoesNotFireTheBreakpointOfTheQueuedAddress() {
        // Arrange
        StartProgram(0x40, 0x43, 0xEB, 0xFC);
        RunLoopOnce();
        RunLoopOnce();
        int oldAddressHits = 0;
        int newAddressHits = 0;
        AddExecutionBreakpoint(0x0000, () => oldAddressHits++);
        AddExecutionBreakpoint(Target, () => newAddressHits++);

        // Act
        State.IP = Target;
        _machine.Cpu.ExecuteNext();

        // Assert
        oldAddressHits.Should().Be(0);
        newAddressHits.Should().Be(1);
        State.CX.Should().Be(1);
    }

    [Fact]
    public void RedirectFromABreakpointDoesNotLinkThePreviousInstructionToTheNewAddress() {
        // Arrange: jz is not taken, and a conditional jump accepts a second successor
        StartProgram(0x74, 0x05, 0x43);
        AddExecutionBreakpoint(0x0002, () => State.IP = Target);

        // Act
        _machine.Cpu.ExecuteNext();
        _machine.Cpu.ExecuteNext();
        _machine.Cpu.ExecuteNext();

        // Assert
        State.BX.Should().Be(0);
        State.CX.Should().Be(1);
        NodeAt(0).Successors.Select(node => node.Address.Offset).Should().Equal(0x0002);
    }

    [Fact]
    public void RedirectWhileHaltedEndsTheHalt() {
        // Arrange
        StartProgram(0x40, 0x43);
        _machine.Cpu.ExecuteNext();
        State.IsHalted = true;
        _machine.Cpu.ExecuteNext();
        State.BX.Should().Be(0, "a halted CPU runs nothing");

        // Act
        State.IP = Target;
        _machine.Cpu.ExecuteNext();

        // Assert
        State.IsHalted.Should().BeFalse();
        State.CX.Should().Be(1);
    }

    [Fact]
    public void RedirectFromACycleBreakpointWhileHaltedEndsTheHalt() {
        // Arrange
        StartProgram(0x40, 0x43);
        _machine.Cpu.ExecuteNext();
        State.IsHalted = true;
        int hits = 0;
        _machine.EmulatorBreakpointsManager.ToggleBreakPoint(new AddressBreakPoint(
            BreakPointType.CPU_CYCLES, State.Cycles, (_, _) => {
                hits++;
                State.IP = Target;
            }, false), true);

        // Act
        _machine.Cpu.ExecuteNext();
        _machine.Cpu.ExecuteNext();

        // Assert
        hits.Should().Be(1, "the breakpoint is for one cycle");
        State.IsHalted.Should().BeFalse();
        State.CX.Should().Be(1);
    }

    [Fact]
    public void RedirectToCodeThatNothingElseReachesKeepsTheGraphPartitionable() {
        // Arrange: inc ax / jmp 0000, and a lone jmp 0000 at the target
        StartProgram(0x40, 0xEB, 0xFD);
        _machine.Memory.UInt8[Segment, Target] = 0xEB;
        _machine.Memory.UInt8[Segment, Target + 1] = 0xEE;
        RunLoopOnce();

        // Act: run the target, which joins the known loop
        State.IP = Target;
        RunLoopOnce();
        RunLoopOnce();

        // Assert
        State.AX.Should().Be(2);
        CfgBlocksTestJson.SerializePartitions(_machine.Cpu.ExecutionContextManager)
            .Should().Contain(new SegmentedAddress(Segment, Target).ToString());
    }

    [Fact]
    public void RedirectToKnownCodeDoesNotAddAnEntryPoint() {
        // Arrange: inc ax / inc bx / jmp 0000
        StartProgram(0x40, 0x43, 0xEB, 0xFC);
        RunLoopOnce();

        // Act
        State.IP = 0x0001;
        RunLoopOnce();

        // Assert
        State.BX.Should().Be(2);
        _machine.Cpu.ExecutionContextManager.ExecutionContextEntryPoints.Keys
            .Should().Equal(new SegmentedAddress(Segment, 0));
    }

    /// <summary>Writes the program at the segment start and an <c>inc cx</c> at the redirect target.</summary>
    private void StartProgram(params byte[] code) {
        for (ushort offset = 0; offset < code.Length; offset++) {
            _machine.Memory.UInt8[Segment, offset] = code[offset];
        }
        _machine.Memory.UInt8[Segment, Target] = 0x41;
        State.IpSegmentedAddress = new SegmentedAddress(Segment, 0);
        _machine.Cpu.SignalEntry();
    }

    private void RunLoopOnce() {
        do {
            _machine.Cpu.ExecuteNext();
        } while (State.IP != 0);
    }

    private void AddExecutionBreakpoint(ushort offset, Action action) {
        _machine.EmulatorBreakpointsManager.ToggleBreakPoint(new AddressBreakPoint(
            BreakPointType.CPU_EXECUTION_ADDRESS, MemoryUtils.ToPhysicalAddress(Segment, offset),
            (_, _) => action(), false), true);
    }

    private ICfgNode NodeAt(ushort offset) =>
        _machine.Cpu.CfgNodeFeeder.NodeIndex.GetAtAddress(new SegmentedAddress(Segment, offset)).Single();
}
