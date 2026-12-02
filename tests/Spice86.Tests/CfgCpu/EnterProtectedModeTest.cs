namespace Spice86.Tests.CfgCpu;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.Registers;
using Spice86.Core.Emulator.VM;
using Spice86.Tests.AsmFixtures;

using Xunit;

public sealed class EnterProtectedModeTest {
    private const uint CodeAddress = 0x1000;
    private const uint InitialStackPointer = 0x10000;
    private const uint InitialBasePointer = 0x200F0;
    private const uint FirstFrameValue = 0x1234;
    private const uint SecondFrameValue = 0x5678;

    [Theory]
    [InlineData(false, false, JitMode.InterpretedOnly)]
    [InlineData(false, true, JitMode.InterpretedOnly)]
    [InlineData(true, false, JitMode.InterpretedOnly)]
    [InlineData(true, true, JitMode.InterpretedOnly)]
    [InlineData(false, false, JitMode.CompiledOnly)]
    [InlineData(false, true, JitMode.CompiledOnly)]
    [InlineData(true, false, JitMode.CompiledOnly)]
    [InlineData(true, true, JitMode.CompiledOnly)]
    public void CachedEnterUsesCurrentCpuMode(bool protectedFirst, bool operand32, JitMode mode) {
        const ushort codeSelector = 0x08;
        const ushort stackSelector = 0x20;
        const uint codeBase = codeSelector * 16;
        const uint stackBase = stackSelector * 16;
        AsmRunSettings settings = new() {
            BinName = "protectedmode_entry",
            CpuModel = CpuModel.INTEL_80386,
            EnableSpeculativeCfgExploration = false
        };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        uint code = codeBase + CodeAddress;
        if (operand32) {
            machine.Memory.UInt8[code++] = 0x66;
        }
        machine.Memory.UInt8[code++] = 0xC8;
        machine.Memory.UInt16[code] = 4;
        code += 2;
        machine.Memory.UInt8[code] = 0;
        state.CS = codeSelector;
        state.SS = stackSelector;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(codeBase, 0xFFFF, 0x9A, false, false, true);

        PrepareEnterMode(state, protectedFirst, stackBase);
        machine.CfgCpu.ExecuteNext();
        AssertEnterMode(state, protectedFirst, operand32);
        state.EIP = CodeAddress;
        CfgInstruction first = machine.CfgCpu.CfgNodeFeeder.GetInstructionFromMemoryAtIp();

        PrepareEnterMode(state, !protectedFirst, stackBase);
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = null;
        CfgInstruction second = machine.CfgCpu.CfgNodeFeeder.GetInstructionFromMemoryAtIp();
        second.Should().BeSameAs(first);
        machine.CfgCpu.ExecuteNext();

        AssertEnterMode(state, !protectedFirst, operand32);
    }

    private static void PrepareEnterMode(State state, bool protectedMode, uint stackBase) {
        state.ControlRegisters.Cr0 = protectedMode ? 1u : 0u;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.SsIndex] =
            new SegmentDescriptorCache(stackBase, 0x3FFFF, 0x92, protectedMode, true, true);
        state.EIP = CodeAddress;
        state.ESP = InitialStackPointer;
        state.EBP = InitialBasePointer;
    }

    private static void AssertEnterMode(State state, bool protectedMode, bool operand32) {
        uint pointerSize = operand32 ? 4u : 2u;
        uint expectedEsp = InitialStackPointer - pointerSize - 4;
        if (!protectedMode) {
            expectedEsp = (InitialStackPointer & 0xFFFF0000) | (ushort)expectedEsp;
        }
        uint expectedEbp = InitialStackPointer - pointerSize;
        if (!operand32) {
            expectedEbp = (InitialBasePointer & 0xFFFF0000) | (ushort)expectedEbp;
        }
        state.ESP.Should().Be(expectedEsp);
        state.EBP.Should().Be(expectedEbp);
    }

    [Theory]
    [InlineData(false, false, JitMode.InterpretedOnly)]
    [InlineData(false, true, JitMode.InterpretedOnly)]
    [InlineData(true, false, JitMode.InterpretedOnly)]
    [InlineData(true, true, JitMode.InterpretedOnly)]
    [InlineData(false, false, JitMode.CompiledOnly)]
    [InlineData(false, true, JitMode.CompiledOnly)]
    [InlineData(true, false, JitMode.CompiledOnly)]
    [InlineData(true, true, JitMode.CompiledOnly)]
    public void EnterUsesStackAddressSizeAndOperandSizeIndependently(
        bool stack32, bool operand32, JitMode mode) {
        AsmRunSettings settings = new() {
            BinName = "protectedmode_entry",
            CpuModel = CpuModel.INTEL_80386,
            EnableSpeculativeCfgExploration = false
        };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        uint code = CodeAddress;
        if (operand32) {
            machine.Memory.UInt8[code++] = 0x66;
        }
        machine.Memory.UInt8[code++] = 0xC8;
        machine.Memory.UInt16[code] = 4;
        code += 2;
        machine.Memory.UInt8[code++] = 0x23;
        state.CS = 0x08;
        state.SS = 0x10;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0x3FFFF, 0x9A, false, true, true);
        state.SegmentDescriptorCaches[SegmentRegisterIndex.SsIndex] =
            new SegmentDescriptorCache(0, 0x3FFFF, 0x92, stack32, true, true);
        state.ControlRegisters.Cr0 = 1;
        state.EIP = CodeAddress;
        state.ESP = InitialStackPointer;
        state.EBP = InitialBasePointer;
        uint pointerSize = operand32 ? 4u : 2u;
        uint chainBase = stack32 ? InitialBasePointer : unchecked((ushort)InitialBasePointer);
        if (operand32) {
            machine.Memory.UInt32[chainBase - pointerSize] = FirstFrameValue;
            machine.Memory.UInt32[chainBase - 2 * pointerSize] = SecondFrameValue;
        } else {
            machine.Memory.UInt16[chainBase - pointerSize] = (ushort)FirstFrameValue;
            machine.Memory.UInt16[chainBase - 2 * pointerSize] = (ushort)SecondFrameValue;
        }

        machine.CfgCpu.ExecuteNext();

        uint frameOffset = InitialStackPointer - pointerSize;
        uint expectedEsp = InitialStackPointer - 4 * pointerSize - 4;
        if (!stack32) {
            expectedEsp = (InitialStackPointer & 0xFFFF0000) | (ushort)expectedEsp;
        }
        uint expectedEbp = operand32 ? frameOffset : (InitialBasePointer & 0xFFFF0000) | (ushort)frameOffset;
        if (operand32 && !stack32) {
            expectedEbp = (InitialStackPointer & 0xFFFF0000) | (ushort)frameOffset;
        }
        state.EIP.Should().Be(code);
        state.ESP.Should().Be(expectedEsp);
        state.EBP.Should().Be(expectedEbp);
        if (operand32) {
            machine.Memory.UInt32[frameOffset].Should().Be(InitialBasePointer);
            machine.Memory.UInt32[frameOffset - pointerSize].Should().Be(FirstFrameValue);
            machine.Memory.UInt32[frameOffset - 2 * pointerSize].Should().Be(SecondFrameValue);
            machine.Memory.UInt32[frameOffset - 3 * pointerSize].Should().Be(expectedEbp);
        } else {
            machine.Memory.UInt16[frameOffset].Should().Be(unchecked((ushort)InitialBasePointer));
            machine.Memory.UInt16[frameOffset - pointerSize].Should().Be((ushort)FirstFrameValue);
            machine.Memory.UInt16[frameOffset - 2 * pointerSize].Should().Be((ushort)SecondFrameValue);
            machine.Memory.UInt16[frameOffset - 3 * pointerSize].Should().Be((ushort)expectedEbp);
        }
    }
}
