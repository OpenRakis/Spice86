namespace Spice86.Tests.CfgCpu;

using FluentAssertions;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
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
    private const ushort Handler = 0x0020;
    private const byte TimerIrq = 0;
    private const byte TimerVector = 0x08;

    // Speculative exploration is on by default in the emulator: it adds the edges of a loop when its first instruction is parsed.
    private readonly SingleStepTestMinimalMachine _machine = new(CpuModel.INTEL_80386, enableSpeculativeExploration: true);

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
        AddCycleBreakpoint(() => {
            hits++;
            State.IP = Target;
        });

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
        WriteCode(Target, 0xEB, 0xEE);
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

    [Theory]
    [InlineData(new byte[] { 0xEB, 0xFE })] // jmp to itself
    [InlineData(new byte[] { 0x41, 0xEB, 0xFD })] // inc cx / jmp to inc cx
    public void RedirectToALoopThatNothingElseReachesKeepsItInTheDump(byte[] loop) {
        // Arrange: inc ax / inc bx / jmp 0000, and the loop at the target
        StartProgram(0x40, 0x43, 0xEB, 0xFC);
        WriteCode(Target, loop);
        RunLoopOnce();

        // Act: run the loop, then leave it with another redirect
        State.IP = Target;
        _machine.Cpu.ExecuteNext();
        _machine.Cpu.ExecuteNext();
        State.IP = 0;
        RunLoopOnce();

        // Assert
        CfgBlocksTestJson.SerializePartitions(_machine.Cpu.ExecutionContextManager)
            .Should().Contain(new SegmentedAddress(Segment, Target).ToString());
    }

    [Fact]
    public void RedirectAwayFromAnIretKeepsTheContextOfTheHandler() {
        // Arrange: a timer interrupt after inc ax, whose handler is a lone iret
        StartProgram(0x40, 0x43);
        RaiseTimerInterrupt();
        _machine.Cpu.ExecuteNext();
        State.IP.Should().Be(Handler);
        int handlerDepth = ContextDepth;
        bool redirected = false;
        AddExecutionBreakpoint(Handler, () => {
            if (!redirected) {
                redirected = true;
                State.IP = 0x0001;
            }
        });

        // Act: the breakpoint skips the iret and resumes at its return address
        _machine.Cpu.ExecuteNext();
        int depthAfterRedirect = ContextDepth;
        State.IP = Handler;
        _machine.Cpu.ExecuteNext();

        // Assert
        depthAfterRedirect.Should().Be(handlerDepth, "the iret did not run");
        State.IP.Should().Be(0x0001);
        ContextDepth.Should().Be(handlerDepth - 1, "the iret ran");
    }

    [Fact]
    public void RedirectFromACycleBreakpointWhileHaltedTakesAPendingInterruptAtTheNewAddress() {
        // Arrange: a halted CPU, and a timer request raised by the breakpoint that redirects
        StartProgram(0x40, 0x43);
        _machine.Cpu.ExecuteNext();
        State.IsHalted = true;
        List<SegmentedAddress> deliveries = new();
        _machine.Cpu.InterruptGate.InterruptDelivered += delivery => deliveries.Add(delivery.Request.Point.Address);
        AddCycleBreakpoint(() => {
            State.IP = Target;
            RaiseTimerInterrupt();
        });

        // Act: the halted step, then the iret of the handler, then the target
        _machine.Cpu.ExecuteNext();
        ushort addressAfterHaltedStep = State.IP;
        _machine.Cpu.ExecuteNext();
        ushort addressAfterIret = State.IP;
        _machine.Cpu.ExecuteNext();

        // Assert
        deliveries.Should().Equal(new SegmentedAddress(Segment, Target));
        addressAfterHaltedStep.Should().Be(Handler);
        addressAfterIret.Should().Be(Target);
        State.CX.Should().Be(1);
    }

    [Fact]
    public void RedirectBetweenTwoStepsWhileHaltedRunsTheNewInstructionBeforeAPendingInterrupt() {
        // Arrange
        StartProgram(0x40, 0x43);
        _machine.Cpu.ExecuteNext();
        State.IsHalted = true;
        List<SegmentedAddress> deliveries = new();
        _machine.Cpu.InterruptGate.InterruptDelivered += delivery => deliveries.Add(delivery.Request.Point.Address);

        // Act
        State.IP = Target;
        RaiseTimerInterrupt();
        _machine.Cpu.ExecuteNext();

        // Assert: like a CPU that is not halted, it asks for an interrupt after the instruction
        State.CX.Should().Be(1);
        deliveries.Should().Equal(new SegmentedAddress(Segment, Target + 1));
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

    [Fact]
    public void RedirectTargetStaysInTheDumpWhenTheCodeThatLedToItWasNeverRunAndIsOverwritten() {
        // Arrange: jz 0004 / jmp 0000 / 0004: jmp 0010. The jz is not taken, so only a guess leads to the target.
        StartProgram(0x74, 0x02, 0xEB, 0xFC, 0xEB, 0x0A);
        RunLoopOnce();
        State.IP = Target;
        _machine.Cpu.ExecuteNext();

        // Act: 0004 becomes inc bx / jmp 0000, and the jz is taken
        WriteCode(0x0004, 0x43, 0xEB, 0xF9);
        State.IP = 0;
        State.ZeroFlag = true;
        RunLoopOnce();

        // Assert
        State.BX.Should().Be(1);
        CfgBlocksTestJson.SerializePartitions(_machine.Cpu.ExecutionContextManager)
            .Should().Contain(new SegmentedAddress(Segment, Target).ToString());
    }

    [Fact]
    public void RedirectIntoABlockRunsAnInstructionThatIsLaterOverwrittenBeforeTheTarget() {
        // Arrange: inc ax / inc bx / inc cx / jmp 0000. The redirect skips inc bx, which never ran.
        StartProgram(0x40, 0x43, 0x41, 0xEB, 0xFB);
        _machine.Cpu.ExecuteNext();
        State.IP = 0x0002;
        RunLoopOnce();

        // Act: inc bx becomes dec bx. It runs once alone, then in the loop.
        WriteCode(0x0001, 0x4B);
        State.IP = 0x0001;
        _machine.Cpu.ExecuteNext();
        State.IP = 0;
        RunLoopOnce();

        // Assert
        State.AX.Should().Be(2);
        State.BX.Should().Be(0xFFFE, "dec bx ran twice");
        State.CX.Should().Be(2);
    }

    /// <summary>Writes the program at the segment start and an <c>inc cx</c> at the redirect target.</summary>
    private void StartProgram(params byte[] code) {
        WriteCode(0, code);
        WriteCode(Target, 0x41);
        State.IpSegmentedAddress = new SegmentedAddress(Segment, 0);
        _machine.Cpu.SignalEntry();
    }

    private void WriteCode(ushort start, params byte[] code) {
        for (ushort offset = 0; offset < code.Length; offset++) {
            _machine.Memory.UInt8[Segment, (ushort)(start + offset)] = code[offset];
        }
    }

    /// <summary>Raises IRQ 0 with interrupts enabled. The handler is an <c>iret</c>.</summary>
    private void RaiseTimerInterrupt() {
        _machine.Memory.UInt8[Segment, Handler] = 0xCF;
        _machine.Memory.UInt16[TimerVector * 4] = Handler;
        _machine.Memory.UInt16[TimerVector * 4 + 2] = Segment;
        State.SS = 0x3000;
        State.SP = 0x0100;
        State.InterruptFlag = true;
        _machine.DualPic.SetIrqMask(TimerIrq, false);
        _machine.DualPic.ActivateIrq(TimerIrq);
    }

    private int ContextDepth => _machine.Cpu.ExecutionContextManager.CurrentExecutionContext.Depth;

    private void AddCycleBreakpoint(Action action) {
        _machine.EmulatorBreakpointsManager.ToggleBreakPoint(new AddressBreakPoint(
            BreakPointType.CPU_CYCLES, State.Cycles, (_, _) => action(), false), true);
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
