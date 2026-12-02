namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Keyboard;
using Spice86.Shared.Emulator.VM.Breakpoint;
using Spice86.Tests.AsmFixtures;

using Xunit;

public sealed class InputEventHubTests {
    [Fact]
    public void ReleaseAllKeysReachesTheProgramAsABreakCode() {
        // Arrange
        AsmRunSettings settings = new() {
            BinName = "input_timer_keys",
            InstructionTimeScale = 100000,
            MaxCycles = 400000,
            HeadlessKeyInjections = [
                new HeadlessKeyInjection(5000, gui => gui.SimulateKeyPress(PhysicalKey.A)),
                new HeadlessKeyInjection(150000, gui => gui.SimulateKeyPress(PhysicalKey.C))
            ],
            ConfigureMachine = machine => machine.EmulatorBreakpointsManager.ToggleBreakPoint(
                new AddressBreakPoint(BreakPointType.CPU_CYCLES, 30000,
                    (_, _) => machine.InputEventHub.ReleaseAllKeys(), isRemovedOnTrigger: true), true)
        };

        // Act
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(settings, JitMode.InterpretedOnly);

        // Assert
        byte[] scanCodes = [run.Machine.Memory.UInt8[0x500], run.Machine.Memory.UInt8[0x502], run.Machine.Memory.UInt8[0x504]];
        scanCodes.Should().Equal(0x1E, 0x9E, 0x2E);
    }
}
