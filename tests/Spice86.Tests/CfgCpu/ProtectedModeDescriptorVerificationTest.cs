namespace Spice86.Tests.CfgCpu;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.Registers;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.VM;
using Spice86.Tests.AsmFixtures;

using Xunit;

public sealed class ProtectedModeDescriptorVerificationTest {
    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void LarReadsAccessRightsOfNotPresentDescriptor(JitMode mode) {
        // Arrange
        AsmRunSettings settings = new() {
            BinName = "protectedmode_entry",
            CpuModel = CpuModel.INTEL_80386,
            EnableSpeculativeCfgExploration = false
        };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        IMemory memory = machine.Memory;
        const uint gdt = 0x800;
        const uint code = 0x3000;
        memory.UInt16[gdt + 0x10] = 0x047E;
        memory.UInt8[gdt + 0x15] = 0x72;
        memory.UInt8[code] = 0x0F;
        memory.UInt8[code + 1] = 0x02;
        memory.UInt8[code + 2] = 0xC8;
        state.Gdtr.Base = gdt;
        state.Gdtr.Limit = 0x17;
        state.CS = 0x08;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] = new SegmentDescriptorCache(code, 0xFFFF, 0x9A, false, false, true);
        state.ControlRegisters.Cr0 = 1;
        state.IP = 0;
        state.AX = 0x10;
        state.CX = 0xFFFF;

        // Act
        machine.CfgCpu.ExecuteNext();

        // Assert
        state.ZeroFlag.Should().BeTrue();
        state.CX.Should().Be(0x7200);
    }
}
