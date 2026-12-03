namespace Spice86.Tests.CfgCpu;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.Registers;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.VM;
using Spice86.Tests.AsmFixtures;

using Xunit;

public sealed class ProtectedModeTssStackTest {
    [Theory]
    [InlineData(false, JitMode.InterpretedOnly)]
    [InlineData(true, JitMode.InterpretedOnly)]
    [InlineData(false, JitMode.CompiledOnly)]
    [InlineData(true, JitMode.CompiledOnly)]
    public void FarReturnToAbsentCodeSegmentRaisesNotPresentWithoutPoppingStack(bool operand32, JitMode mode) {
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
        const uint idt = 0x1000;
        const uint tss = 0x2000;
        const uint userCode = 0x3000;
        const uint kernelCode = 0x4000;
        const uint kernelStack = 0x5000;
        const uint userStack = 0x6000;
        WriteDescriptor(memory, gdt + 0x08, kernelCode, 0x9A);
        WriteDescriptor(memory, gdt + 0x10, kernelStack, 0x92);
        WriteDescriptor(memory, gdt + 0x18, userCode, 0xFA);
        WriteDescriptor(memory, gdt + 0x20, userStack, 0xF2);
        WriteDescriptor(memory, gdt + 0x28, userCode, 0x7A);
        memory.UInt16[idt + 0x0B * 8] = 0x100;
        memory.UInt16[idt + 0x0B * 8 + 2] = 0x08;
        memory.UInt8[idt + 0x0B * 8 + 5] = 0x86;
        if (operand32) {
            memory.UInt8[userCode] = 0x66;
            memory.UInt8[userCode + 1] = 0xCB;
            memory.UInt32[userStack + 0x800] = 0x1234;
            memory.UInt32[userStack + 0x804] = 0x2B;
        } else {
            memory.UInt8[userCode] = 0xCB;
            memory.UInt16[userStack + 0x800] = 0x1234;
            memory.UInt16[userStack + 0x802] = 0x2B;
        }
        memory.UInt32[tss + 4] = 0x1000;
        memory.UInt16[tss + 8] = 0x10;
        state.Gdtr.Base = gdt;
        state.Gdtr.Limit = 0x2F;
        state.Idtr.Base = idt;
        state.Idtr.Limit = 0x1FF;
        state.Tr.DescriptorCache = new SegmentDescriptorCache(tss, 0x67, 0x8B, false, false, true);
        state.CS = 0x1B;
        state.SS = 0x23;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] = new SegmentDescriptorCache(userCode, 0xFFFF, 0xFA, false, false, true);
        state.SegmentDescriptorCaches[SegmentRegisterIndex.SsIndex] = new SegmentDescriptorCache(userStack, 0xFFFF, 0xF2, false, false, true);
        state.ControlRegisters.Cr0 = 1;
        state.IP = 0;
        state.SP = 0x800;

        // Act
        machine.CfgCpu.ExecuteNext();

        // Assert
        state.CS.Should().Be(0x08);
        state.IP.Should().Be(0x100);
        state.SS.Should().Be(0x10);
        state.SP.Should().Be(0xFF4);
        memory.UInt16[kernelStack + 0xFF4].Should().Be(0x28);
        memory.UInt16[kernelStack + 0xFF6].Should().Be(0);
        memory.UInt16[kernelStack + 0xFF8].Should().Be(0x1B);
        memory.UInt16[kernelStack + 0xFFC].Should().Be(0x800);
        memory.UInt16[kernelStack + 0xFFE].Should().Be(0x23);
    }

    [Theory]
    [InlineData(false, JitMode.InterpretedOnly)]
    [InlineData(true, JitMode.InterpretedOnly)]
    [InlineData(false, JitMode.CompiledOnly)]
    [InlineData(true, JitMode.CompiledOnly)]
    public void InterruptSwitchesToTaskStackAndReturns(bool tss32, JitMode mode) {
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
        const uint idt = 0x1000;
        const uint tss = 0x2000;
        const uint userCode = 0x3000;
        const uint kernelCode = 0x4000;
        const uint kernelStack = 0x5000;
        const uint userStack = 0x6000;
        WriteDescriptor(memory, gdt + 0x08, kernelCode, 0x9A);
        WriteDescriptor(memory, gdt + 0x10, kernelStack, 0x92);
        WriteDescriptor(memory, gdt + 0x18, userCode, 0xFA);
        WriteDescriptor(memory, gdt + 0x20, userStack, 0xF2);
        memory.UInt16[idt + 0x31 * 8] = 0x100;
        memory.UInt16[idt + 0x31 * 8 + 2] = 0x08;
        memory.UInt8[idt + 0x31 * 8 + 5] = 0xE6;
        memory.UInt8[userCode] = 0xCD;
        memory.UInt8[userCode + 1] = 0x31;
        memory.UInt8[kernelCode + 0x100] = 0xCF;
        if (tss32) {
            memory.UInt32[tss + 4] = 0x1000;
            memory.UInt16[tss + 8] = 0x10;
        } else {
            memory.UInt16[tss + 2] = 0x1000;
            memory.UInt16[tss + 4] = 0x10;
        }
        state.Gdtr.Base = gdt;
        state.Gdtr.Limit = 0x27;
        state.Idtr.Base = idt;
        state.Idtr.Limit = 0x1FF;
        state.Tr.DescriptorCache = new SegmentDescriptorCache(tss, 0x67, tss32 ? (byte)0x8B : (byte)0x83, false, false, true);
        state.CS = 0x1B;
        state.SS = 0x23;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] = new SegmentDescriptorCache(userCode, 0xFFFF, 0xFA, false, false, true);
        state.SegmentDescriptorCaches[SegmentRegisterIndex.SsIndex] = new SegmentDescriptorCache(userStack, 0xFFFF, 0xF2, false, false, true);
        state.ControlRegisters.Cr0 = 1;
        state.Flags.FlagRegister16 = 0x202;
        state.IP = 0;
        state.SP = 0x800;

        // Act
        machine.CfgCpu.ExecuteNext();

        // Assert
        state.CS.Should().Be(0x08);
        state.IP.Should().Be(0x100);
        state.SS.Should().Be(0x10);
        state.SP.Should().Be(0xFF6);
        memory.UInt16[kernelStack + 0xFF6].Should().Be(2);
        memory.UInt16[kernelStack + 0xFF8].Should().Be(0x1B);
        memory.UInt16[kernelStack + 0xFFC].Should().Be(0x800);
        memory.UInt16[kernelStack + 0xFFE].Should().Be(0x23);

        machine.CfgCpu.ExecuteNext();
        state.CS.Should().Be(0x1B);
        state.IP.Should().Be(2);
        state.SS.Should().Be(0x23);
        state.SP.Should().Be(0x800);
    }

    private static void WriteDescriptor(IMemory memory, uint address, uint baseAddress, byte accessRights) {
        memory.UInt16[address] = 0xFFFF;
        memory.UInt16[address + 2] = (ushort)baseAddress;
        memory.UInt8[address + 4] = (byte)(baseAddress >> 16);
        memory.UInt8[address + 5] = accessRights;
        memory.UInt8[address + 6] = 0;
        memory.UInt8[address + 7] = (byte)(baseAddress >> 24);
    }
}
