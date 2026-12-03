namespace Spice86.Tests.CfgCpu;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionExecutor;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionExecutor.Expressions;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.Exceptions;
using Spice86.Core.Emulator.CPU.Registers;
using Spice86.Core.Emulator.VM;
using Spice86.Shared.Emulator.Memory;
using Spice86.Tests.AsmFixtures;

using Xunit;

public sealed class FlagControlPrivilegeTest {
    [Theory]
    [InlineData(false, false, JitMode.InterpretedOnly)]
    [InlineData(true, false, JitMode.InterpretedOnly)]
    [InlineData(false, true, JitMode.InterpretedOnly)]
    [InlineData(true, true, JitMode.InterpretedOnly)]
    [InlineData(false, false, JitMode.CompiledOnly)]
    [InlineData(true, false, JitMode.CompiledOnly)]
    [InlineData(false, true, JitMode.CompiledOnly)]
    [InlineData(true, true, JitMode.CompiledOnly)]
    public void PopSsAdvancesUsingPreviousStackWidth(bool oldStackIs32Bit, bool operandIs32Bit, JitMode mode) {
        TestInstructionHelper parser = new(CpuModel.INTEL_80386);
        CfgInstruction instruction = parser.WriteAndParse(new SegmentedAddress(0, 0), writer => {
            if (operandIs32Bit) {
                writer.WriteUInt8(0x66);
            }
            writer.WriteUInt8(0x17);
        });
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        machine.Memory.UInt16[0x3010] = 0xFFFF;
        machine.Memory[0x3015] = 0x92;
        machine.Memory[0x3016] = oldStackIs32Bit ? (byte)0 : (byte)0x40;
        machine.Memory.UInt16[oldStackIs32Bit ? 0x1FFFEu : 0xFFFEu] = 0x10;
        state.Gdtr.Base = 0x3000;
        state.Gdtr.Limit = 0x17;
        state.SS = 0x28;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.SsIndex] =
            new SegmentDescriptorCache(0, 0x3FFFF, 0x92, oldStackIs32Bit, false, true);
        state.ESP = 0x1FFFE;
        state.ControlRegisters.Cr0 = 1;
        state.EIP = 0;
        ILogger logger = Substitute.For<ILogger>();
        InstructionExecutionHelper helper = new(state, machine.Memory, machine.IoPortDispatcher,
            machine.CallbackHandler, machine.EmulatorBreakpointsManager, machine.CfgCpu.ExecutionContextManager,
            false, false, false, logger);
        using CfgNodeExecutionCompiler compiler = new(new CfgNodeExecutionCompilerMonitor(logger), logger,
            mode, TestJitSettings.Rewriter, TestJitSettings.GeneratorIr);
        compiler.Compile(instruction);

        instruction.CompiledExecution(helper);

        state.SS.Should().Be(0x10);
        uint expectedStackPointer = oldStackIs32Bit ? 0x20000u : 0x10000u;
        state.ESP.Should().Be(expectedStackPointer + (operandIs32Bit ? 2u : 0u));
        state.InterruptShadowing.Should().BeTrue();
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void PopSsParsedInRealModeFaultsWithoutAdvancingStack(JitMode mode) {
        TestInstructionHelper parser = new(CpuModel.INTEL_80386);
        CfgInstruction instruction = parser.WriteAndParse(new SegmentedAddress(0, 0), writer => writer.WriteUInt8(0x17));
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        machine.Memory.UInt16[0x1000] = 0;
        state.SS = 0x28;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.SsIndex] = SegmentDescriptorCache.CreateRealMode(0);
        state.SP = 0x1000;
        state.ControlRegisters.Cr0 = 1;
        state.EIP = 0;
        ILogger logger = Substitute.For<ILogger>();
        InstructionExecutionHelper helper = new(state, machine.Memory, machine.IoPortDispatcher,
            machine.CallbackHandler, machine.EmulatorBreakpointsManager, machine.CfgCpu.ExecutionContextManager,
            false, false, false, logger);
        using CfgNodeExecutionCompiler compiler = new(new CfgNodeExecutionCompilerMonitor(logger), logger,
            mode, TestJitSettings.Rewriter, TestJitSettings.GeneratorIr);
        compiler.Compile(instruction);

        Action execute = () => instruction.CompiledExecution(helper);

        execute.Should().Throw<CpuGeneralProtectionFaultException>();
        state.SS.Should().Be(0x28);
        state.SP.Should().Be(0x1000);
        state.EIP.Should().Be(0);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void LssParsedInRealModeFaultsWithoutChangingRegisters(JitMode mode) {
        TestInstructionHelper parser = new(CpuModel.INTEL_80386);
        CfgInstruction instruction = parser.WriteAndParse(new SegmentedAddress(0, 0), writer => {
            writer.WriteUInt8(0x0F);
            writer.WriteUInt8(0xB2);
            writer.WriteUInt8(0x06);
            writer.WriteUInt8(0x00);
            writer.WriteUInt8(0x10);
        });
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        machine.Memory.UInt16[0x1000] = 0x1234;
        machine.Memory.UInt16[0x1002] = 0;
        state.DS = 0;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.DsIndex] = SegmentDescriptorCache.CreateRealMode(0);
        state.SS = 0x28;
        state.AX = 0x5678;
        state.ControlRegisters.Cr0 = 1;
        state.EIP = 0;
        ILogger logger = Substitute.For<ILogger>();
        InstructionExecutionHelper helper = new(state, machine.Memory, machine.IoPortDispatcher,
            machine.CallbackHandler, machine.EmulatorBreakpointsManager, machine.CfgCpu.ExecutionContextManager,
            false, false, false, logger);
        using CfgNodeExecutionCompiler compiler = new(new CfgNodeExecutionCompilerMonitor(logger), logger,
            mode, TestJitSettings.Rewriter, TestJitSettings.GeneratorIr);
        compiler.Compile(instruction);

        Action execute = () => instruction.CompiledExecution(helper);

        execute.Should().Throw<CpuGeneralProtectionFaultException>();
        state.AX.Should().Be(0x5678);
        state.SS.Should().Be(0x28);
        state.EIP.Should().Be(0);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void MovSsParsedInRealModeChecksProtectedSelector(JitMode mode) {
        TestInstructionHelper parser = new(CpuModel.INTEL_80386);
        CfgInstruction instruction = parser.WriteAndParse(new SegmentedAddress(0, 0), writer => {
            writer.WriteUInt8(0x8E);
            writer.WriteUInt8(0xD0);
        });
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        state.SS = 0x28;
        state.ControlRegisters.Cr0 = 1;
        state.AX = 0;
        state.EIP = 0;
        ILogger logger = Substitute.For<ILogger>();
        InstructionExecutionHelper helper = new(state, machine.Memory, machine.IoPortDispatcher,
            machine.CallbackHandler, machine.EmulatorBreakpointsManager, machine.CfgCpu.ExecutionContextManager,
            false, false, false, logger);
        using CfgNodeExecutionCompiler compiler = new(new CfgNodeExecutionCompilerMonitor(logger), logger,
            mode, TestJitSettings.Rewriter, TestJitSettings.GeneratorIr);
        compiler.Compile(instruction);

        Action execute = () => instruction.CompiledExecution(helper);

        execute.Should().Throw<CpuGeneralProtectionFaultException>();
        state.SS.Should().Be(0x28);
        state.EIP.Should().Be(0);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void ClearingCarryPreservesVirtual8086Mode(JitMode mode) {
        TestInstructionHelper parser = new(CpuModel.INTEL_80386);
        CfgInstruction instruction = parser.WriteAndParse(new SegmentedAddress(0, 0), writer => writer.WriteUInt8(0xF8));
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        state.ControlRegisters.Cr0 = 1;
        state.Flags.FlagRegister |= Flags.Virtual8086Mode | Flags.Carry;
        ILogger logger = Substitute.For<ILogger>();
        InstructionExecutionHelper helper = new(state, machine.Memory, machine.IoPortDispatcher,
            machine.CallbackHandler, machine.EmulatorBreakpointsManager, machine.CfgCpu.ExecutionContextManager,
            false, false, false, logger);
        using CfgNodeExecutionCompiler compiler = new(new CfgNodeExecutionCompilerMonitor(logger), logger,
            mode, TestJitSettings.Rewriter, TestJitSettings.GeneratorIr);
        compiler.Compile(instruction);

        instruction.CompiledExecution(helper);

        state.CarryFlag.Should().BeFalse();
        state.CpuMode.Should().Be(CpuMode.Virtual8086);
    }

    [Theory]
    [InlineData(0xEC, JitMode.InterpretedOnly)]
    [InlineData(0xEE, JitMode.InterpretedOnly)]
    [InlineData(0xEC, JitMode.CompiledOnly)]
    [InlineData(0xEE, JitMode.CompiledOnly)]
    public void RingThreePortIoFaultsBeforeChangingState(byte opcode, JitMode mode) {
        TestInstructionHelper parser = new(CpuModel.INTEL_80386);
        CfgInstruction instruction = parser.WriteAndParse(new SegmentedAddress(0, 0), writer => writer.WriteUInt8(opcode));
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        state.ControlRegisters.Cr0 = 1;
        state.CS = 0x1B;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0xFFFFFFFF, 0xFA, true, true, true);
        state.IoPrivilegeLevel = 0;
        state.DX = 0x60;
        state.AL = 0x5A;
        state.EIP = 0;
        ILogger logger = Substitute.For<ILogger>();
        InstructionExecutionHelper helper = new(state, machine.Memory, machine.IoPortDispatcher,
            machine.CallbackHandler, machine.EmulatorBreakpointsManager, machine.CfgCpu.ExecutionContextManager,
            false, false, false, logger);
        using CfgNodeExecutionCompiler compiler = new(new CfgNodeExecutionCompilerMonitor(logger), logger,
            mode, TestJitSettings.Rewriter, TestJitSettings.GeneratorIr);
        compiler.Compile(instruction);

        Action execute = () => instruction.CompiledExecution(helper);

        execute.Should().Throw<CpuGeneralProtectionFaultException>().Which.ErrorCode.Should().Be(0);
        state.AL.Should().Be(0x5A);
        state.EIP.Should().Be(0);
    }

    [Theory]
    [InlineData(0xFA, true, JitMode.InterpretedOnly)]
    [InlineData(0xFB, false, JitMode.InterpretedOnly)]
    [InlineData(0xFA, true, JitMode.CompiledOnly)]
    [InlineData(0xFB, false, JitMode.CompiledOnly)]
    public void RingThreeFlagControlFaultsBeforeChangingState(byte opcode, bool initialInterruptFlag, JitMode mode) {
        TestInstructionHelper parser = new(CpuModel.INTEL_80386);
        CfgInstruction instruction = parser.WriteAndParse(new SegmentedAddress(0, 0), writer => writer.WriteUInt8(opcode));
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        state.ControlRegisters.Cr0 = 1;
        state.CS = 0x1B;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0xFFFFFFFF, 0xFA, true, true, true);
        state.IoPrivilegeLevel = 0;
        state.InterruptFlag = initialInterruptFlag;
        state.InterruptShadowing = false;
        state.EIP = 0;
        ILogger logger = Substitute.For<ILogger>();
        InstructionExecutionHelper helper = new(state, machine.Memory, machine.IoPortDispatcher,
            machine.CallbackHandler, machine.EmulatorBreakpointsManager, machine.CfgCpu.ExecutionContextManager,
            false, false, false, logger);
        using CfgNodeExecutionCompiler compiler = new(new CfgNodeExecutionCompilerMonitor(logger), logger,
            mode, TestJitSettings.Rewriter, TestJitSettings.GeneratorIr);
        compiler.Compile(instruction);

        Action execute = () => instruction.CompiledExecution(helper);

        execute.Should().Throw<CpuGeneralProtectionFaultException>().Which.ErrorCode.Should().Be(0);
        state.InterruptFlag.Should().Be(initialInterruptFlag);
        state.InterruptShadowing.Should().BeFalse();
        state.EIP.Should().Be(0);
    }
}
