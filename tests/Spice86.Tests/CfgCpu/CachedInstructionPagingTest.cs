namespace Spice86.Tests.CfgCpu;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction.SelfModifying;
using Spice86.Core.Emulator.CPU.Registers;
using Spice86.Core.Emulator.VM;
using Spice86.Shared.Emulator.Memory;
using Spice86.Tests.AsmFixtures;

using Xunit;

public sealed class CachedInstructionPagingTest {
    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void ChangingA20RechecksRealModeInstructionMapping(JitMode mode) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        machine.Memory.A20Gate.IsEnabled = true;
        machine.Memory[0x10] = 0x40;
        machine.Memory[0x100010] = 0x48;
        machine.Memory.A20Gate.IsEnabled = false;
        state.CS = 0xFFFF;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            SegmentDescriptorCache.CreateRealMode(0xFFFF);
        state.EIP = 0x20;
        ICfgNode instruction = machine.CfgCpu.ToExecute();
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = instruction;
        machine.Memory.A20Gate.IsEnabled = true;

        // Act
        for (int i = 0; i < 3 && state.IP == 0x20; i++) {
            machine.CfgCpu.ExecuteNext();
        }

        // Assert
        state.AX.Should().Be(ushort.MaxValue);
        state.IP.Should().Be(0x21);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void ChangingTheRealModeCodeCacheRechecksInstructionMapping(JitMode mode) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        machine.Memory[0x3000] = 0x40;
        machine.Memory[0x4000] = 0x48;
        state.CS = 8;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0x3000, 0xFFFF, 0x9A, false, false, true);
        state.EIP = 0;
        ICfgNode instruction = machine.CfgCpu.ToExecute();
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = instruction;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0x4000, 0xFFFF, 0x9A, false, false, true);

        // Act
        for (int i = 0; i < 3 && state.IP == 0; i++) {
            machine.CfgCpu.ExecuteNext();
        }

        // Assert
        state.AX.Should().Be(ushort.MaxValue);
        state.IP.Should().Be(1);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void RemappingAStaleInstructionRebindsItsMutableImmediate(JitMode mode) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        const uint directory = 0x1000;
        const uint table = 0x2000;
        const uint codePageEntry = table + 3 * 4;
        const uint originalPage = 0x8000;
        const uint replacementPage = 0x9000;
        machine.Memory.UInt32[directory] = table | 3;
        machine.Memory.UInt32[codePageEntry] = originalPage | 3;
        machine.Memory[originalPage] = 0xB8;
        machine.Memory[originalPage + 1] = 0x34;
        machine.Memory[originalPage + 2] = 0x12;
        machine.Memory[replacementPage] = 0xB8;
        machine.Memory[replacementPage + 1] = 0xBC;
        machine.Memory[replacementPage + 2] = 0x9A;
        state.CS = 8;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0xFFFF, 0x9A, false, false, true);
        state.ControlRegisters.Cr3 = directory;
        state.ControlRegisters.Cr0 = 0x80000001;
        state.EIP = 0x3000;
        ICfgNode instruction = machine.CfgCpu.ToExecute();
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = instruction;
        machine.Memory[originalPage + 1] = 0x78;
        machine.Memory[originalPage + 2] = 0x56;
        machine.CfgCpu.ExecuteNext();
        state.AX.Should().Be(0x5678);
        state.EIP = 0x3000;
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph =
            machine.CfgCpu.CfgNodeFeeder.InstructionsFeeder.CurrentInstructions.GetAtAddress(new SegmentedAddress(8, 0x3000));
        machine.Memory[originalPage] = 0x90;
        machine.Memory.UInt32[codePageEntry] = replacementPage | 3;

        // Act
        machine.CfgCpu.ExecuteNext();

        // Assert
        state.AX.Should().Be(0x9ABC);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void SpeculationDoesNotMarkUnexecutedCodePageAccessed(JitMode mode) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        const uint directory = 0x1000;
        const uint table = 0x2000;
        const uint firstPage = 0x8000;
        const uint nextPage = 0x9000;
        machine.Memory.UInt32[directory] = table | 3;
        machine.Memory.UInt32[table + 3 * 4] = firstPage | 3;
        machine.Memory.UInt32[table + 4 * 4] = nextPage | 3;
        machine.Memory[firstPage + 0xFFF] = 0x90;
        machine.Memory[nextPage] = 0xF4;
        state.CS = 8;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0xFFFF, 0x9A, false, false, true);
        state.ControlRegisters.Cr3 = directory;
        state.ControlRegisters.Cr0 = 0x80000001;
        state.EIP = 0x3FFF;

        // Act
        machine.CfgCpu.ToExecute();

        // Assert
        (machine.Memory.UInt32[table + 3 * 4] & 0x20).Should().NotBe(0);
        (machine.Memory.UInt32[table + 4 * 4] & 0x20).Should().Be(0);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void ReplacingLongInstructionWithShortOneDoesNotFetchNextPage(JitMode mode) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        const uint directory = 0x1000;
        const uint table = 0x2000;
        const uint firstPage = 0x8000;
        const uint nextPage = 0x9000;
        machine.Memory.UInt32[directory] = table | 3;
        machine.Memory.UInt32[table + 3 * 4] = firstPage | 3;
        machine.Memory.UInt32[table + 4 * 4] = nextPage | 3;
        machine.Memory[firstPage + 0xFFF] = 0xB8;
        machine.Memory[nextPage] = 0x34;
        machine.Memory[nextPage + 1] = 0x12;
        state.CS = 8;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0xFFFF, 0x9A, false, false, true);
        state.ControlRegisters.Cr3 = directory;
        state.ControlRegisters.Cr0 = 0x80000001;
        state.EIP = 0x3FFF;
        ICfgNode instruction = machine.CfgCpu.ToExecute();
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = instruction;
        machine.Memory[firstPage + 0xFFF] = 0x48;
        machine.Memory.UInt32[table + 4 * 4] = 0;

        // Act
        for (int i = 0; i < 3 && state.IP == 0x3FFF; i++) {
            machine.CfgCpu.ExecuteNext();
        }

        // Assert
        state.IP.Should().Be(0x4000);
        state.AX.Should().Be(ushort.MaxValue);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly, false)]
    [InlineData(JitMode.InterpretedOnly, true)]
    [InlineData(JitMode.CompiledOnly, false)]
    [InlineData(JitMode.CompiledOnly, true)]
    public void DisablingPagingRechecksCachedInstructionMapping(JitMode mode, bool enterRealMode) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        const uint directory = 0x1000;
        const uint table = 0x2000;
        const uint mappedPage = 0x8000;
        machine.Memory.UInt32[directory] = table | 3;
        machine.Memory.UInt32[table + 3 * 4] = mappedPage | 3;
        machine.Memory[mappedPage] = 0x40;
        machine.Memory[0x3000] = 0x48;
        state.CS = 8;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0xFFFF, 0x9A, false, false, true);
        state.ControlRegisters.Cr3 = directory;
        state.ControlRegisters.Cr0 = 0x80000001;
        state.EIP = 0x3000;
        ICfgNode instruction = machine.CfgCpu.ToExecute();
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = instruction;
        state.ControlRegisters.Cr0 = enterRealMode ? 0u : 1u;

        // Act
        for (int i = 0; i < 3 && state.IP == 0x3000; i++) {
            machine.CfgCpu.ExecuteNext();
        }

        // Assert
        state.IP.Should().Be(0x3001);
        state.AX.Should().Be(ushort.MaxValue);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void RemappingSecondPageUpdatesCrossPageImmediate(JitMode mode) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        const uint directory = 0x1000;
        const uint table = 0x2000;
        const uint firstPage = 0x8000;
        const uint oldSecondPage = 0x9000;
        const uint newSecondPage = 0xA000;
        machine.Memory.UInt32[directory] = table | 3;
        machine.Memory.UInt32[table + 3 * 4] = firstPage | 3;
        machine.Memory.UInt32[table + 4 * 4] = oldSecondPage | 3;
        machine.Memory[firstPage + 0xFFE] = 0xB8;
        machine.Memory[firstPage + 0xFFF] = 0x34;
        machine.Memory[oldSecondPage] = 0x12;
        machine.Memory[newSecondPage] = 0x56;
        state.CS = 8;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0xFFFF, 0x9A, false, false, true);
        state.ControlRegisters.Cr3 = directory;
        state.ControlRegisters.Cr0 = 0x80000001;
        state.EIP = 0x3FFE;
        ICfgNode instruction = machine.CfgCpu.ToExecute();
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = instruction;
        machine.Memory.UInt32[table + 4 * 4] = newSecondPage | 3;

        // Act
        machine.CfgCpu.ExecuteNext();

        // Assert
        state.AX.Should().Be(0x5634);

        // Act
        state.EIP = 0x3FFE;
        machine.Memory[newSecondPage] = 0x78;
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph =
            machine.CfgCpu.CfgNodeFeeder.InstructionsFeeder.CurrentInstructions.GetAtAddress(new SegmentedAddress(8, 0x3FFE));
        machine.CfgCpu.ExecuteNext();

        // Assert
        state.AX.Should().Be(0x7834);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void RemappingIdenticalCodeKeepsWriteDetectionOnNewPage(JitMode mode) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        const uint directory = 0x1000;
        const uint table = 0x2000;
        const uint codePageEntry = table + 3 * 4;
        const uint originalPage = 0x8000;
        const uint replacementPage = 0x9000;
        machine.Memory.UInt32[directory] = table | 3;
        machine.Memory.UInt32[codePageEntry] = originalPage | 3;
        machine.Memory[originalPage] = 0x40;
        machine.Memory[replacementPage] = 0x40;
        state.CS = 8;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0xFFFF, 0x9A, false, false, true);
        state.ControlRegisters.Cr3 = directory;
        state.ControlRegisters.Cr0 = 0x80000001;
        state.EIP = 0x3000;
        ICfgNode instruction = machine.CfgCpu.ToExecute();
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = instruction;
        machine.Memory.UInt32[codePageEntry] = replacementPage | 3;
        machine.CfgCpu.ExecuteNext();
        state.AX.Should().Be(1);
        state.IP.Should().Be(0x3001);
        state.EIP = 0x3000;
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph =
            machine.CfgCpu.CfgNodeFeeder.InstructionsFeeder.CurrentInstructions.GetAtAddress(new SegmentedAddress(8, 0x3000));

        // Act
        machine.Memory[replacementPage] = 0x48;
        for (int i = 0; i < 3 && state.IP == 0x3000; i++) {
            machine.CfgCpu.ExecuteNext();
        }

        // Assert
        state.IP.Should().Be(0x3001);
        state.AX.Should().Be(0);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly, false)]
    [InlineData(JitMode.InterpretedOnly, true)]
    [InlineData(JitMode.CompiledOnly, false)]
    [InlineData(JitMode.CompiledOnly, true)]
    public void RemappingCodePageExecutesNewInstruction(JitMode mode, bool sameOpcode) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        const uint directory = 0x1000;
        const uint table = 0x2000;
        const uint codePageEntry = table + 3 * 4;
        const uint originalPage = 0x8000;
        const uint replacementPage = 0x9000;
        machine.Memory.UInt32[directory] = table | 3;
        machine.Memory.UInt32[codePageEntry] = originalPage | 3;
        machine.Memory[originalPage] = sameOpcode ? (byte)0xB8 : (byte)0x40;
        machine.Memory[originalPage + 1] = 0x34;
        machine.Memory[originalPage + 2] = 0x12;
        machine.Memory[replacementPage] = sameOpcode ? (byte)0xB8 : (byte)0x48;
        machine.Memory[replacementPage + 1] = 0x78;
        machine.Memory[replacementPage + 2] = 0x56;
        state.CS = 8;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0xFFFF, 0x9A, false, false, true);
        state.ControlRegisters.Cr3 = directory;
        state.ControlRegisters.Cr0 = 0x80000001;
        state.EIP = 0x3000;
        ICfgNode instruction = machine.CfgCpu.ToExecute();
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = instruction;
        machine.Memory.UInt32[codePageEntry] = replacementPage | 3;

        // Act
        for (int i = 0; i < 3 && state.IP == 0x3000; i++) {
            machine.CfgCpu.ExecuteNext();
        }

        // Assert
        state.IP.Should().Be(sameOpcode ? (ushort)0x3003 : (ushort)0x3001);
        state.AX.Should().Be(sameOpcode ? (ushort)0x5678 : ushort.MaxValue);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly, false, false, false)]
    [InlineData(JitMode.InterpretedOnly, false, true, false)]
    [InlineData(JitMode.InterpretedOnly, true, false, false)]
    [InlineData(JitMode.InterpretedOnly, true, true, false)]
    [InlineData(JitMode.CompiledOnly, false, false, false)]
    [InlineData(JitMode.CompiledOnly, false, true, false)]
    [InlineData(JitMode.CompiledOnly, true, false, false)]
    [InlineData(JitMode.CompiledOnly, true, true, false)]
    [InlineData(JitMode.InterpretedOnly, true, true, true)]
    [InlineData(JitMode.CompiledOnly, true, true, true)]
    public void InstructionFetchOnUnmappedPageFaultsBeforeExecution(JitMode mode, bool crossesPage, bool cached, bool selector) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        const uint directory = 0x1000;
        const uint table = 0x2000;
        const uint dataPage = 0xA000;
        const uint stackPage = 0xB000;
        const uint codePageEntry = table + 3 * 4;
        const uint codePage = 0x8000;
        const uint nextCodePage = 0x9000;
        machine.Memory.UInt32[directory] = table | 3;
        machine.Memory.UInt32[table] = dataPage | 3;
        machine.Memory.UInt32[table + 4] = stackPage | 3;
        machine.Memory.UInt32[codePageEntry] = codePage | 3;
        machine.Memory.UInt32[codePageEntry + 4] = nextCodePage | 3;
        if (selector) {
            machine.Memory[codePage + 0xFFF] = 0x0F;
            machine.Memory[nextCodePage] = 0x20;
            machine.Memory[nextCodePage + 1] = 0xC0;
        } else if (crossesPage) {
            machine.Memory[codePage + 0xFFE] = 0xB8;
            machine.Memory[codePage + 0xFFF] = 0x34;
            machine.Memory[nextCodePage] = 0x12;
        } else {
            machine.Memory[codePage] = 0x40;
        }
        machine.Memory.UInt32[dataPage + 0x108] = 0x0000FFFF;
        machine.Memory.UInt32[dataPage + 0x10C] = 0x00009A00;
        machine.Memory.UInt32[dataPage + 0x110] = 0x0000FFFF;
        machine.Memory.UInt32[dataPage + 0x114] = 0x00009200;
        machine.Memory.UInt16[dataPage + 0x270] = 0x500;
        machine.Memory.UInt16[dataPage + 0x272] = 8;
        machine.Memory.UInt16[dataPage + 0x274] = 0x8600;
        state.Gdtr.Base = 0x100;
        state.Gdtr.Limit = 0x17;
        state.Idtr.Base = 0x200;
        state.Idtr.Limit = 0x77;
        state.CS = 8;
        state.SS = 0x10;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0xFFFF, 0x9A, false, false, true);
        state.SegmentDescriptorCaches[SegmentRegisterIndex.SsIndex] =
            new SegmentDescriptorCache(0, 0xFFFF, 0x92, false, false, true);
        state.SP = 0x1800;
        state.ControlRegisters.Cr3 = directory;
        state.ControlRegisters.Cr0 = 0x80000001;
        uint faultIp = crossesPage ? 0x3FFEu : 0x3000u;
        if (selector) {
            faultIp = 0x3FFF;
        }
        state.EIP = faultIp;
        if (cached) {
            ICfgNode instruction = machine.CfgCpu.ToExecute();
            machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = instruction;
            if (selector) {
                machine.Memory[nextCodePage + 1] = 0xC3;
                ICfgNode selectorNode = machine.CfgCpu.ToExecute();
                selectorNode.Should().BeOfType<SelectorNode>();
                machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = selectorNode;
            }
        }
        machine.Memory.UInt32[crossesPage ? codePageEntry + 4 : codePageEntry] = 0;

        // Act
        machine.CfgCpu.ExecuteNext();

        // Assert
        state.AX.Should().Be(0);
        state.ControlRegisters.Cr2.Should().Be(crossesPage ? 0x4000u : 0x3000u);
        state.IP.Should().Be(0x500);
        machine.Memory.UInt16[stackPage + 0x7F8].Should().Be(0);
        machine.Memory.UInt16[stackPage + 0x7FA].Should().Be((ushort)faultIp);
        if (!cached && crossesPage) {
            machine.Memory.UInt32[codePageEntry + 4] = nextCodePage | 3;
            state.EIP = 0x3FFE;
            machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.LastExecuted = null;
            machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = null;
            machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.CpuFault = false;

            machine.CfgCpu.ExecuteNext();

            state.AX.Should().Be(0x1234);
            state.IP.Should().Be(0x4001);
        }
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void RestoringCodeSegmentLimitAllowsPreviouslyFaultingInstructionToDecode(JitMode mode) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        machine.Memory.UInt32[0x108] = 0x0000FFFF;
        machine.Memory.UInt32[0x10C] = 0x00009A00;
        machine.Memory.UInt32[0x110] = 0x0000FFFF;
        machine.Memory.UInt32[0x114] = 0x00009200;
        machine.Memory.UInt16[0x268] = 0x500;
        machine.Memory.UInt16[0x26A] = 8;
        machine.Memory.UInt16[0x26C] = 0x8600;
        machine.Memory[0x3000] = 0xB8;
        machine.Memory[0x3001] = 0x34;
        machine.Memory[0x3002] = 0x12;
        state.Gdtr.Base = 0x100;
        state.Gdtr.Limit = 0x17;
        state.Idtr.Base = 0x200;
        state.Idtr.Limit = 0x77;
        state.CS = 8;
        state.SS = 0x10;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0x3001, 0x9A, false, false, true);
        state.SegmentDescriptorCaches[SegmentRegisterIndex.SsIndex] =
            new SegmentDescriptorCache(0, 0xFFFF, 0x92, false, false, true);
        state.SP = 0x1800;
        state.ControlRegisters.Cr0 = 1;
        state.EIP = 0x3000;

        // Act
        machine.CfgCpu.ExecuteNext();

        // Assert
        state.IP.Should().Be(0x500);
        state.AX.Should().Be(0);

        // Act
        state.EIP = 0x3000;
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.LastExecuted = null;
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = null;
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.CpuFault = false;
        machine.CfgCpu.ExecuteNext();

        // Assert
        state.IP.Should().Be(0x3003);
        state.AX.Should().Be(0x1234);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly)]
    [InlineData(JitMode.CompiledOnly)]
    public void SpeculationDoesNotDeliverAnUnexecutedSegmentLimitFault(JitMode mode) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        machine.Memory[0x3000] = 0x74;
        machine.Memory[0x3001] = 0xFE;
        state.CS = 8;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0x3001, 0x9A, false, false, true);
        state.ControlRegisters.Cr0 = 1;
        state.ZeroFlag = true;
        state.EIP = 0x3000;

        // Act
        machine.CfgCpu.ExecuteNext();

        // Assert
        state.IP.Should().Be(0x3000);
    }

    [Theory]
    [InlineData(JitMode.InterpretedOnly, false)]
    [InlineData(JitMode.InterpretedOnly, true)]
    [InlineData(JitMode.CompiledOnly, false)]
    [InlineData(JitMode.CompiledOnly, true)]
    public void ExecutingCachedInstructionMarksItsCodePagesAccessed(JitMode mode, bool crossesPage) {
        // Arrange
        AsmRunSettings settings = new() { BinName = "protectedmode_entry", CpuModel = CpuModel.INTEL_80386 };
        using AsmRunScope scope = new();
        using AsmFixtureRun run = new(settings.CreateEmulatedCreator(mode), scope);
        Machine machine = run.Machine;
        State state = machine.CpuState;
        const uint directory = 0x1000;
        const uint table = 0x2000;
        const uint codePageEntry = table + 3 * 4;
        const uint codePage = 0x8000;
        const uint nextCodePage = 0x9000;
        machine.Memory.UInt32[directory] = table | 3;
        machine.Memory.UInt32[codePageEntry] = codePage | 3;
        machine.Memory.UInt32[codePageEntry + 4] = nextCodePage | 3;
        if (crossesPage) {
            machine.Memory[codePage + 0xFFE] = 0xB8;
            machine.Memory[codePage + 0xFFF] = 0x34;
            machine.Memory[nextCodePage] = 0x12;
        } else {
            machine.Memory[codePage] = 0x40;
        }
        state.CS = 8;
        state.SegmentDescriptorCaches[SegmentRegisterIndex.CsIndex] =
            new SegmentDescriptorCache(0, 0xFFFF, 0x9A, false, false, true);
        state.ControlRegisters.Cr3 = directory;
        state.ControlRegisters.Cr0 = 0x80000001;
        state.EIP = crossesPage ? 0x3FFEu : 0x3000u;
        ICfgNode instruction = machine.CfgCpu.ToExecute();
        machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.NodeToExecuteNextAccordingToGraph = instruction;
        machine.Memory.UInt32[codePageEntry] = codePage | 3;
        machine.Memory.UInt32[codePageEntry + 4] = nextCodePage | 3;

        // Act
        machine.CfgCpu.ExecuteNext();

        // Assert
        state.AX.Should().Be(crossesPage ? (ushort)0x1234 : (ushort)1);
        (machine.Memory.UInt32[codePageEntry] & 0x20).Should().NotBe(0);
        if (crossesPage) {
            (machine.Memory.UInt32[codePageEntry + 4] & 0x20).Should().NotBe(0);
        }
    }
}
