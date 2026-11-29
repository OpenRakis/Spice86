namespace Spice86.Tests.Emulator.CPU.InterruptDelivery;

using FluentAssertions;

using NSubstitute;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.Devices.ExternalInput;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.ReverseEngineer;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.VM.Breakpoint;
using Spice86.Tests.AsmFixtures;

using Xunit;

/// <summary>
/// Checks <see cref="HardwareInterruptGate.HoldDelivery" /> on the <c>externalint</c> program, whose timer handler sets DX
/// to 1, and on <c>CSharpOverrideHelper.CheckExternalEvents</c>.
/// </summary>
public sealed class HardwareInterruptGateHoldIntegrationTests {
    private const byte TimerVector = 0x08;
    private static readonly SegmentedAddress ResumeAddress = new(0x1000, 0x0010);

    [Fact]
    public void EmulatedRunUnderHoldRunsNoHandlerAndListsTheRequest() {
        // Arrange
        using Spice86Creator creator = new("externalint", maxCycles: 0xFFFFFFF, enablePit: true);
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        int timerInterrupts = 0;
        machine.EmulatorBreakpointsManager.ToggleBreakPoint(
            new AddressBreakPoint(BreakPointType.CPU_INTERRUPT, TimerVector, (_, _) => timerInterrupts++, false), true);
        using InterruptDeliveryHold hold = machine.CfgCpu.InterruptGate.HoldDelivery();

        // Act
        dependencyInjection.ProgramExecutor.Run();

        // Assert: the handler never ran, and the hold lists the timer request the program left pending
        timerInterrupts.Should().Be(0);
        machine.CpuState.DX.Should().Be(0);
        hold.HeldDeliveries.Should().Contain(delivery =>
            delivery.Irq == 0 && delivery.VectorNumber == TimerVector && delivery.Point.Address.Segment == 0xF000);
        hold.HeldDeliveries[0].Point.Cycles.Should().BeGreaterThan(0);

        // Assert: the request is delivered once the hold is released
        hold.Dispose();
        machine.CfgCpu.InterruptGate.AcceptInterrupt(machine.CpuState.IpSegmentedAddress).Should().Be(TimerVector);
    }

    [Fact]
    public void OverrideRunUnderHoldRunsNoHandler() {
        // Arrange: generate and compile the program from a discovery run with interrupts delivered
        using AsmRunScope discovery = new(AsmFixtureCatalog.ExternalInt());
        GeneratedCodeMachineTestRunner runner = new();
        GeneratedCSharpProgram generatedProgram = runner.GenerateProgramAndSource(discovery);
        using CompiledGeneratedOverride compiled =
            runner.CompileGeneratedProgram(discovery.Fixture.Settings, generatedProgram);
        InterruptDeliveryHold? hold = null;
        AsmRunSettings heldSettings = discovery.Fixture.Settings with {
            ConfigureMachine = machine => hold = machine.CfgCpu.InterruptGate.HoldDelivery()
        };

        // Act
        using AsmFixtureRun run = AsmFixtureRunner.RunSettingsWithOverride(heldSettings, compiled.Supplier);

        // Assert: the handler never ran
        run.Machine.CpuState.DX.Should().Be(0);
        hold.Should().NotBeNull();
        hold!.IsReleased.Should().BeFalse();
        hold.Dispose();
        run.Machine.CfgCpu.InterruptGate.IsDeliveryHeld.Should().BeFalse();
    }

    [Fact]
    public void CheckExternalEventsUnderHoldDeliversNothingAndPumpsNoDeviceEvents() {
        // Arrange: a pending timer request, interrupts enabled, and a device event that is due
        using Spice86Creator creator = new(binName: "jump2");
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        CSharpOverrideHelper helper = new(new Dictionary<SegmentedAddress, FunctionInformation>(), machine,
            Substitute.For<ILogger>(), new Configuration { HttpApiPort = 0 });
        machine.CpuState.CS = 0x1000;
        machine.CpuState.IP = 0x0010;
        machine.CpuState.InterruptFlag = true;
        // A masked request is never listed, so unmask IRQ 0 whatever mask the machine starts with.
        machine.DualPic.SetIrqMask(0, false);
        machine.DualPic.ActivateIrq(0);
        int deviceEvents = 0;
        machine.EmulationLoopScheduler.AddEvent(_ => deviceEvents++, 0);
        using InterruptDeliveryHold hold = machine.CfgCpu.InterruptGate.HoldDelivery();

        // Act
        helper.CheckExternalEvents(0x1000, 0x0010);

        // Assert: no interrupt call happened, the event is still queued and the request is listed
        machine.CpuState.CS.Should().Be(0x1000);
        machine.CpuState.IP.Should().Be(0x0010);
        machine.CpuState.InterruptFlag.Should().BeTrue();
        deviceEvents.Should().Be(0);
        hold.HeldDeliveries.Should().ContainSingle();
        hold.HeldDeliveries[0].Irq.Should().Be(0);
        hold.HeldDeliveries[0].Point.Address.Should().Be(new SegmentedAddress(0x1000, 0x0010));

        // Act: with the hold released and interrupts disabled, the same call pumps device events again
        hold.Dispose();
        machine.CpuState.InterruptFlag = false;
        helper.CheckExternalEvents(0x1000, 0x0010);

        // Assert
        deviceEvents.Should().Be(1);
        machine.DualPic.IrqCheck.Should().BeTrue();
    }

    [Fact]
    public void CheckExternalEventsAdvancesCyclesBeforeEachRepeatedAsk() {
        // Arrange: a C# handler that checks no events, and an observer that delivers IRQ 0 at the first three asks
        using Spice86Creator creator = new(binName: "jump2");
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        CSharpOverrideHelper helper = CreateHelperReadyForInterrupts(machine);
        DefineHandler(machine, helper, 0, () => { });
        RepeatedDeliveryObserver observer = new();
        using InterruptDeliveryHold hold = machine.CfgCpu.InterruptGate.HoldDelivery(observer);
        long startCycles = machine.CpuState.Cycles;

        // Act
        helper.CheckExternalEvents(ResumeAddress.Segment, ResumeAddress.Offset);

        // Assert: three deliveries and the ask that ends the check, one cycle apart
        observer.CyclesAtAsks.Select(cycles => cycles - startCycles).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public void CheckExternalEventsTakesAnInterruptRaisedByADeviceEventDueDuringTheHandler() {
        // Arrange: while the IRQ 0 handler runs, a device event that raises IRQ 1 becomes due
        using Spice86Creator creator = new(binName: "jump2");
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        CSharpOverrideHelper helper = CreateHelperReadyForInterrupts(machine);
        int keyboardInterrupts = 0;
        DefineHandler(machine, helper, 0,
            () => machine.EmulationLoopScheduler.AddEvent(_ => machine.DualPic.ActivateIrq(1), 0));
        DefineHandler(machine, helper, 1, () => keyboardInterrupts++);
        machine.DualPic.ActivateIrq(0);

        // Act
        helper.CheckExternalEvents(ResumeAddress.Segment, ResumeAddress.Offset);

        // Assert
        keyboardInterrupts.Should().Be(1);
    }

    private static CSharpOverrideHelper CreateHelperReadyForInterrupts(Machine machine) {
        machine.CpuState.CS = ResumeAddress.Segment;
        machine.CpuState.IP = ResumeAddress.Offset;
        machine.CpuState.SS = 0x3000;
        machine.CpuState.SP = 0x100;
        machine.CpuState.InterruptFlag = true;
        return new CSharpOverrideHelper(new Dictionary<SegmentedAddress, FunctionInformation>(), machine,
            Substitute.For<ILogger>(), new Configuration { HttpApiPort = 0 });
    }

    /// <summary>Registers a C# handler that runs <paramref name="body"/>, sends EOI and returns.</summary>
    private static void DefineHandler(Machine machine, CSharpOverrideHelper helper, byte irq, Action body) {
        SegmentedAddress handler = new(0x2000, (ushort)(0x10 * irq));
        machine.InterruptVectorTable[(byte)(TimerVector + irq)] = handler;
        machine.DualPic.SetIrqMask(irq, false);
        helper.DefineFunction(handler.Segment, handler.Offset, _ => {
            body();
            machine.DualPic.AcknowledgeInterrupt(irq);
            return helper.InterruptRet();
        }, name: $"irq{irq}");
    }

    private sealed class RepeatedDeliveryObserver : IInterruptDeliveryPointObserver {
        private const int Deliveries = 3;

        public List<long> CyclesAtAsks { get; } = new();

        public void OnDeliveryPoint(InterruptDeliveryHold hold, InterruptDeliveryPoint point) {
            CyclesAtAsks.Add(point.Cycles);
            if (CyclesAtAsks.Count <= Deliveries) {
                hold.Deliver(0);
            }
        }
    }
}
