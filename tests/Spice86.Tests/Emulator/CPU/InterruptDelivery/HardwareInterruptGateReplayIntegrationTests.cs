namespace Spice86.Tests.Emulator.CPU.InterruptDelivery;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.Devices.ExternalInput;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Shared.Emulator.Memory;
using Spice86.Tests.AsmFixtures;

using Xunit;

/// <summary>
/// Replays a timer interrupt under a delivery hold on the <c>tickwait</c> program, whose function at F000:002F
/// spins at F000:0032 until the IRQ 0 handler increments the tick counter at 0:0000, then stores 1 at 0:0001, and
/// two timer interrupts on the <c>irqpending</c> program, whose loop at F000:0043 runs ten passes.
/// </summary>
public sealed class HardwareInterruptGateReplayIntegrationTests {
    private const byte TimerIrq = 0;
    private const byte TimerVector = 0x08;
    private const int PassToDeliverAt = 3;
    private static readonly SegmentedAddress FunctionEntry = new(0xF000, 0x002F);
    private static readonly SegmentedAddress LoopHead = new(0xF000, 0x0032);
    private static readonly SegmentedAddress CountPassesEntry = new(0xF000, 0x0040);
    private static readonly SegmentedAddress CountPassesLoopHead = new(0xF000, 0x0043);
    private static readonly SegmentedAddress TickHandlerStart = new(0xF000, 0x004A);
    private static readonly SegmentedAddress TickHandlerEnd = new(0xF000, 0x0062);

    [Fact]
    public void RecordingRunReportsTheTickThatEndedTheWaitAtTheLoopHead() {
        // Arrange
        DeliveryRecorder deliveries = new();
        AsmRunSettings settings = AsmFixtureCatalog.TickWait().Settings with {
            ConfigureMachine = machine => machine.CfgCpu.InterruptGate.InterruptDelivered += deliveries.Add
        };

        // Act
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(settings, JitMode.InterpretedOnly);

        // Assert: the IRQ 0 request the loop waited for was taken at the loop head
        run.Machine.Memory.UInt8[0, 0x0001].Should().Be(1);
        deliveries.Deliveries.Should().Contain((TimerIrq, TimerVector, LoopHead));
    }

    [Fact]
    public void InterpreterTakesTheReplayedTickAtTheChosenPass() {
        // Arrange: no timer ticks; the observer delivers IRQ 0 at the third pass through the loop head
        ReplayObserver replay = new();
        DeliveryRecorder deliveries = new();
        InterruptDeliveryHold? hold = null;
        AsmRunSettings settings = ReplaySettings(AsmFixtureCatalog.TickWait().Settings, replay, deliveries,
            createdHold => hold = createdHold);

        // Act
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(settings, JitMode.InterpretedOnly);

        // Assert
        AssertReplayed(run, replay, deliveries, hold);
    }

    [Fact]
    public void GeneratedCodeTakesTheReplayedTickAtTheChosenPass() {
        // Arrange: generate and compile the program from a discovery run with the timer ticking
        using AsmRunScope discovery = new(AsmFixtureCatalog.TickWait());
        GeneratedCodeMachineTestRunner runner = new();
        GeneratedCSharpProgram generatedProgram = runner.GenerateProgramAndSource(discovery);
        using CompiledGeneratedOverride compiled =
            runner.CompileGeneratedProgram(discovery.Fixture.Settings, generatedProgram);
        ReplayObserver replay = new();
        DeliveryRecorder deliveries = new();
        InterruptDeliveryHold? hold = null;
        AsmRunSettings settings = ReplaySettings(discovery.Fixture.Settings, replay, deliveries,
            createdHold => hold = createdHold);

        // Act
        using AsmFixtureRun run = AsmFixtureRunner.RunSettingsWithOverride(settings, compiled.Supplier);

        // Assert
        AssertReplayed(run, replay, deliveries, hold);
    }

    [Fact]
    public void BothFormsAskAtTheSamePointsAfterADeliveryAtTheLoopHead() {
        // Arrange: irqpending's countpasses loops ten times whether interrupts arrive or not. The observer
        // delivers IRQ 0 at the third and the fifth ask at its loop head.
        using AsmRunScope discovery = new(AsmFixtureCatalog.IrqPending());
        GeneratedCodeMachineTestRunner runner = new();
        GeneratedCSharpProgram generatedProgram = runner.GenerateProgramAndSource(discovery);
        using CompiledGeneratedOverride compiled =
            runner.CompileGeneratedProgram(discovery.Fixture.Settings, generatedProgram);
        TwoTickReplayObserver interpretedReplay = new();
        TwoTickReplayObserver generatedReplay = new();

        // Act
        using AsmFixtureRun interpretedRun = AsmFixtureRunner.RunSettings(
            TwoTickSettings(discovery.Fixture.Settings, interpretedReplay), JitMode.InterpretedOnly);
        using AsmFixtureRun generatedRun = AsmFixtureRunner.RunSettingsWithOverride(
            TwoTickSettings(discovery.Fixture.Settings, generatedReplay), compiled.Supplier);

        // Assert: the function entry, then the loop head: ten passes and one ask after each handler's return.
        // The handler runs with interrupts disabled, so it adds no point.
        string expectedPoints = string.Join(' ', Enumerable.Repeat(CountPassesLoopHead, 12).Prepend(CountPassesEntry));
        string.Join(' ', interpretedReplay.Points).Should().Be(expectedPoints);
        string.Join(' ', generatedReplay.Points).Should().Be(expectedPoints);

        // Each handler run stored the number of finished passes: two at the third ask, three at the fifth
        interpretedRun.Machine.Memory.ReadRam(2, 0x10).Should().Equal(2, 3);
        generatedRun.Machine.Memory.ReadRam(2, 0x10).Should().Equal(2, 3);
    }

    private static AsmRunSettings TwoTickSettings(AsmRunSettings settings, TwoTickReplayObserver replay) {
        return settings with {
            ConfigureMachine = machine => machine.CfgCpu.InterruptGate.HoldDelivery(replay)
        };
    }

    private static AsmRunSettings ReplaySettings(AsmRunSettings settings, ReplayObserver replay,
        DeliveryRecorder deliveries, Action<InterruptDeliveryHold> holdCreated) {
        return settings with {
            EnablePit = false,
            ConfigureMachine = machine => {
                machine.CfgCpu.InterruptGate.InterruptDelivered += deliveries.Add;
                holdCreated(machine.CfgCpu.InterruptGate.HoldDelivery(replay));
            }
        };
    }

    private static void AssertReplayed(AsmFixtureRun run, ReplayObserver replay, DeliveryRecorder deliveries,
        InterruptDeliveryHold? hold) {
        // The handler ran once, and the function saw the tick and returned
        run.Machine.Memory.UInt8[0, 0x0000].Should().Be(1);
        run.Machine.Memory.UInt8[0, 0x0001].Should().Be(1);

        // The only interrupt taken is the replayed one, at the loop head
        deliveries.Deliveries.Should().Equal((TimerIrq, TimerVector, LoopHead));
        run.Machine.CfgCpu.ExecutionContextManager.HardwareInterruptDeliveries
            .Select(pair => pair.Vector).Should().Equal(TimerVector);
        hold.Should().NotBeNull();
        hold?.HeldDeliveries.Should().BeEmpty();

        // Both forms ask at the function entry once and at the loop head on every pass before the tick
        replay.FunctionPointsUntilDelivery.Should().Equal(FunctionEntry, LoopHead, LoopHead, LoopHead);
    }

    private sealed class ReplayObserver : IInterruptDeliveryPointObserver {
        private int _loopHeadPasses;
        private bool _delivered;

        public List<SegmentedAddress> FunctionPointsUntilDelivery { get; } = new();

        public void OnDeliveryPoint(InterruptDeliveryHold hold, InterruptDeliveryPoint point) {
            if (_delivered || (point.Address != FunctionEntry && point.Address != LoopHead)) {
                return;
            }

            FunctionPointsUntilDelivery.Add(point.Address);
            if (point.Address == LoopHead && ++_loopHeadPasses == PassToDeliverAt) {
                hold.Deliver(TimerIrq);
                _delivered = true;
            }
        }
    }

    private sealed class TwoTickReplayObserver : IInterruptDeliveryPointObserver {
        private int _loopHeadAsks;

        public List<SegmentedAddress> Points { get; } = new();

        public void OnDeliveryPoint(InterruptDeliveryHold hold, InterruptDeliveryPoint point) {
            // Keeps only the entry and the loop head of countpasses and the handler. Elsewhere the two forms
            // can ask at different points.
            bool inHandler = point.Address.Segment == TickHandlerStart.Segment
                && point.Address.Offset >= TickHandlerStart.Offset && point.Address.Offset <= TickHandlerEnd.Offset;
            if (point.Address != CountPassesEntry && point.Address != CountPassesLoopHead && !inHandler) {
                return;
            }

            Points.Add(point.Address);
            if (point.Address == CountPassesLoopHead && ++_loopHeadAsks is 3 or 5) {
                hold.Deliver(TimerIrq);
            }
        }
    }

    private sealed class DeliveryRecorder {
        public List<(byte Irq, byte Vector, SegmentedAddress Address)> Deliveries { get; } = new();

        public void Add(HardwareInterruptDelivery delivery) {
            Deliveries.Add((delivery.Request.Irq, delivery.Request.VectorNumber, delivery.Request.Point.Address));
        }
    }
}
