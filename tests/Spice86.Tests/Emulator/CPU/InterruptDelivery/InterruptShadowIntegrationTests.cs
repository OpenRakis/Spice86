namespace Spice86.Tests.Emulator.CPU.InterruptDelivery;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.VM.Breakpoint;
using Spice86.Shared.Utils;
using Spice86.Tests.AsmFixtures;

using Xunit;

/// <summary>
/// Checks on the loops of variants 5 and 6 of the <c>cc_irq_shadow</c> program that the interpreter does not ask
/// for an interrupt before a real instruction ran after the one that started the interrupt shadow.
/// </summary>
public sealed class InterruptShadowIntegrationTests {
    private const int HitsBeforeRedirect = 5;
    private static readonly SegmentedAddress SelectorLoop = new(0xF000, 0x0200);
    private static readonly SegmentedAddress SpLoad = new(0xF000, 0x0212);
    private static readonly SegmentedAddress SiLoad = new(0xF000, 0x0241);
    private static readonly SegmentedAddress RedirectedSpLoad = new(0xF000, 0x0262);
    private static readonly SegmentedAddress OtherSpLoad = new(0xF000, 0x0280);

    [Fact]
    public void SelfModifiedInstructionAfterAnSsLoadOrStiRunsBeforeTheInterpreterAsks() {
        // Arrange
        PointRecorder recorder = new();

        // Act
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(
            RecordingSettings(AsmFixtureCatalog.IrqShadowModified(), recorder, _ => { }), JitMode.InterpretedOnly);

        // Assert: the loops ran, and no ask came between the shadowing instruction and the one it covers
        recorder.Points.Should().Contain(SelectorLoop);
        recorder.Points.Should().NotContain(SpLoad);
        recorder.Points.Should().NotContain(SiLoad);
    }

    [Fact]
    public void InstructionABreakpointJumpsToAfterAnSsLoadRunsBeforeTheInterpreterAsks() {
        // Arrange: once the loop's block has run as a whole, a breakpoint on its mov sp jumps to another one
        PointRecorder recorder = new();
        int hits = 0;
        AsmRunSettings settings = RecordingSettings(AsmFixtureCatalog.IrqShadowRedirect(), recorder, machine =>
            machine.EmulatorBreakpointsManager.ToggleBreakPoint(
                new AddressBreakPoint(BreakPointType.CPU_EXECUTION_ADDRESS,
                    MemoryUtils.ToPhysicalAddress(RedirectedSpLoad.Segment, RedirectedSpLoad.Offset), (_, _) => {
                        hits++;
                        if (hits > HitsBeforeRedirect) {
                            machine.CpuState.IP = OtherSpLoad.Offset;
                        }
                    }, false), true));

        // Act
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(settings, JitMode.InterpretedOnly);

        // Assert
        hits.Should().BeGreaterThan(HitsBeforeRedirect);
        recorder.Points.Should().NotContain(OtherSpLoad);
    }

    private static AsmRunSettings RecordingSettings(AsmFixture fixture, PointRecorder recorder,
        Action<Machine> configure) {
        return fixture.Settings with {
            ConfigureMachine = machine => {
                fixture.Settings.ConfigureMachine(machine);
                machine.CfgCpu.InterruptGate.HoldDelivery(recorder);
                configure(machine);
            }
        };
    }

    private sealed class PointRecorder : IInterruptDeliveryPointObserver {
        public HashSet<SegmentedAddress> Points { get; } = new();

        public void OnDeliveryPoint(InterruptDeliveryHold hold, InterruptDeliveryPoint point) {
            Points.Add(point.Address);
        }
    }
}
