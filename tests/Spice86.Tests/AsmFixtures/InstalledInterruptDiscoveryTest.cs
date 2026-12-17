namespace Spice86.Tests.AsmFixtures;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Core.Emulator.VM;
using Spice86.Shared.Emulator.Memory;
using Spice86.Tests.CfgCpu;
using Spice86.Tests.Utility;

using System.Linq;

using Xunit;

using static Spice86.Tests.CfgCodeGeneration.Ir.IrTestPrograms;

/// <summary>
/// Behavioral tests of guest interrupt-handler discovery: a program that writes a far pointer
/// into a watched IVT cell (directly or through DOS AH=25h) gets the handler explored and, for a
/// machine-invocable vector, registered as a generation root and serialized as a (vector, handler)
/// installation pair, without any hardware interrupt ever being delivered. Real machines, the way
/// <see cref="MouseSwitchableCallTest"/> pins the switchable calls.
/// </summary>
public class InstalledInterruptDiscoveryTest {
    /// <summary>Physical address of the IVT cell of vector 8 (IRQ0): 4 bytes at 0x20.</summary>
    private const uint Vector8Cell = 0x8 * 4;

    private static AsmRunSettings Settings(Action<Machine>? configureMachine = null) => new() {
        BinName = "mouse_irq12",
        MaxCycles = 0x400000,
        InstallInterruptVectors = true,
        // The program is a BIOS image at F000: the BIOS handlers go to D000.
        AsmHandlersSegment = 0xD000,
        ConfigureMachine = configureMachine ?? AsmRunSettings.NoMachineConfiguration
    };

    private static uint FarValue(SegmentedAddress target) =>
        (uint)(target.Segment << 16) | target.Offset;

    private static void WriteIret(Machine machine, SegmentedAddress target) =>
        machine.Memory.UInt8[target.Linear] = 0xCF;

    private static void InstallVector8(Machine machine, SegmentedAddress target) =>
        machine.Memory.UInt32[Vector8Cell] = FarValue(target);

    private static IReadOnlyDictionary<SegmentedAddress, ISet<CfgInstruction>> EntryPoints(Machine machine) =>
        machine.CfgCpu.ExecutionContextManager.ExecutionContextEntryPoints;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DirectInstallsBeforeDumpDecodeRootsAndSerializeInstallationPairs(bool exploreOnReload) {
        using TempFile directory = new(nameof(DirectInstallsBeforeDumpDecodeRootsAndSerializeInstallationPairs));
        List<HardwareInterruptDelivery> deliveries = [];
        AsmRunSettings settings = Settings(machine => machine.CfgCpu.InterruptGate.InterruptDelivered += deliveries.Add)
            with { RecordedDataDirectory = directory.Path };
        SegmentedAddress handlerA = new(0x1234, 0x0010);
        SegmentedAddress handlerB = new(0x1234, 0x0020);
        SegmentedAddress handlerC = new(0x1234, 0x0030);
        using (AsmFixtureRun run = AsmFixtureRunner.RunSettings(settings, JitMode.InterpretedOnly)) {
            Machine machine = run.Machine;
            WriteIret(machine, handlerA);
            WriteIret(machine, handlerB);
            WriteIret(machine, handlerC);
            // A, then B over it, then only the offset word of C: the half-written
            // far pointer of C is never evaluated.
            InstallVector8(machine, handlerA);
            InstallVector8(machine, handlerB);
            machine.Memory.UInt16[Vector8Cell] = handlerC.Offset;
            // No CPU step ran: the dump-time drain is what discovers the installs.
            run.DependencyInjection.EmulatorStateSerializer.EmulationStateDataWriter.Write();

            EntryPoints(machine).Keys.Should().Contain(handlerA,
                "handler A was fully installed once, so it is a generation root");
            EntryPoints(machine).Keys.Should().Contain(handlerB,
                "handler B overwrote A with a full write, so it is a generation root");
            EntryPoints(machine).Keys.Should().NotContain(handlerC,
                "only the offset word of C was written: a half-written far pointer is never evaluated");
            deliveries.Should().BeEmpty("no hardware interrupt was ever delivered in this run");
            machine.CfgCpu.ExecutionContextManager.HardwareInterruptDispatchTargets.Should().Contain((8, handlerA),
                "the installed pair of handler A is a dispatch target even though no delivery was ever observed");
            machine.CfgCpu.ExecutionContextManager.HardwareInterruptDispatchTargets.Should().Contain((8, handlerB),
                "the installed pair of handler B is a dispatch target even though no delivery was ever observed");
        }

        AsmRunSettings reloadSettings = settings with { ReloadCfgGraph = true, EnableSpeculativeCfgExploration = exploreOnReload };
        using Spice86Creator creator = reloadSettings.CreateEmulatedCreator(JitMode.InterpretedOnly);
        using Spice86DependencyInjection di = creator.Create();
        EntryPoints(di.Machine).Keys.Should().Contain(handlerA,
            "the reloaded graph keeps the handler A generation root");
        EntryPoints(di.Machine).Keys.Should().Contain(handlerB,
            "the reloaded graph keeps the handler B generation root");
        // Re-export from the reloaded machine: the installs survive only when the reload restored
        // the dispatch targets into the manager set.
        di.EmulatorStateSerializer.EmulationStateDataWriter.Write();
        string[] reloadDumps = Directory.GetFiles(directory.Path, "*CfgReload.json", SearchOption.AllDirectories);
        reloadDumps.Should().ContainSingle("the run writes exactly one CFG reload dump");
        string reloadJson = File.ReadAllText(reloadDumps[0]);
        reloadJson.Should().Contain("\"hardwareInterruptDispatchTargets\"");
        reloadJson.Should().Contain("08=1234:0010",
            "the installation pair of handler A is serialized even though no delivery was ever observed");
        reloadJson.Should().Contain("08=1234:0020",
            "the installation pair of handler B is serialized even though no delivery was ever observed");

        di.Machine.CfgCpu.Clear();
        di.GeneratorInputsCollector.Capture(di.Machine.CfgCpu.ExecutionContextManager)
            .HardwareInterrupts.HardwareInterruptDispatchTargets.Should().BeEmpty();
    }

    [Fact]
    public void RecordedInterruptCanTargetProgramEntry() {
        CfgBlock block = Linear(new TestInstructionHelper(), (0x0100, [0xCF]));
        SegmentedAddress entry = block.Entry.Address;
        CfgCodePartition partition = new() {
            Id = 1, Kind = CfgCodePartitionKind.Observed, Name = "test",
            Blocks = [block],
            Entries = [new CfgCodePartitionEntry { Node = block.Entry, Kind = CfgCodePartitionEntryKind.ExecutionContextEntry }]
        };
        CfgPartitionedProgram program = new() {
            Partitions = [partition], Transfers = [],
            Inputs = GeneratorInputs.Empty with {
                ProgramEntryPoint = entry,
                HardwareInterrupts = GeneratorInputs.Empty.HardwareInterrupts with {
                    HardwareInterruptDispatchTargets = [((byte)8, entry)]
                }
            }
        };
        string source = new CfgCSharpGenerator().Generate(program).SourceText;
        source.Should().Contain("(0x08, 0xF000, 0x0100) =>");
        source.Should().NotContain("(0x09, 0xF000, 0x0100) =>");
    }

    [Fact]
    public void DisabledSpeculationDiscoversNoInstall() {
        AsmRunSettings settings = Settings() with { EnableSpeculativeCfgExploration = false };
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(settings, JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        SegmentedAddress handler = new(0x1234, 0x0010);
        WriteIret(machine, handler);
        InstallVector8(machine, handler);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();

        EntryPoints(machine).Keys.Should().NotContain(handler,
            "with speculative exploration off the IVT is not watched");
    }

    [Fact]
    public void ByteWritesSegmentFirstAcrossDrainsComplete() {
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(Settings(), JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        SegmentedAddress handler = new(0x1234, 0x0010);
        WriteIret(machine, handler);

        // Segment word first, byte by byte; a drain in the middle must not lose the partial mask.
        machine.Memory.UInt8[Vector8Cell + 2] = (byte)handler.Segment;
        machine.Memory.UInt8[Vector8Cell + 3] = (byte)(handler.Segment >> 8);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        EntryPoints(machine).Keys.Should().NotContain(handler, "the offset word is not written yet");
        machine.Memory.UInt8[Vector8Cell] = (byte)handler.Offset;
        machine.Memory.UInt8[Vector8Cell + 1] = (byte)(handler.Offset >> 8);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        EntryPoints(machine).Keys.Should().Contain(handler,
            "the cell completed once its fourth byte was written, in any order");
    }

    [Fact]
    public void BiosDataAndTerminateVectorsAreNotWatched() {
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(Settings(), JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        SegmentedAddress target = new(0x1234, 0x0010);
        WriteIret(machine, target);
        // Vectors 0x1D..0x1F point at BIOS data tables, 0x22 is the DOS terminate
        // address store, 0x41/0x43/0x46 are disk parameter tables: none holds code.
        foreach (byte vector in new byte[] { 0x1D, 0x1E, 0x1F, 0x22, 0x41, 0x43, 0x46 }) {
            machine.Memory.UInt32[(uint)(vector * 4)] = FarValue(target);
        }
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();

        machine.CfgCpu.CfgNodeFeeder.NodeIndex.HasAddress(target).Should().BeFalse(
            "data-table and terminate-store vectors are never watched, so the target is not even decoded");
    }

    [Fact]
    public void InvalidBytesThenValidReinstallAtSameAddressDecodes() {
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(Settings(), JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        SegmentedAddress target = new(0x1234, 0x0010);
        // 0xFF 0xFF is not a decodable instruction entry.
        machine.Memory.UInt8[target.Linear] = 0xFF;
        machine.Memory.UInt8[target.Linear + 1] = 0xFF;

        InstallVector8(machine, target);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        EntryPoints(machine).Keys.Should().NotContain(target,
            "an undecodable target never becomes a generation root");

        // Overwrite the target bytes with a valid iret after the first drain, then reinstall the
        // SAME address: the failed first decode must not poison the target.
        WriteIret(machine, target);
        InstallVector8(machine, target);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        EntryPoints(machine).Keys.Should().Contain(target,
            "the reinstall at the same address decodes once the bytes are valid");
    }

    [Fact]
    public void CallInHandlerDiscoversCalleeButInventsNoContinuation() {
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(Settings(), JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        // Handler at 1234:0010: CALL rel16 (+3) to the RET at 1234:0016, then IRET at 1234:0013.
        // Guest installs are not trusted code: the callee is a static successor and decodes,
        // but no continuation past the call is invented, so the IRET is never explored.
        SegmentedAddress handler = new(0x1234, 0x0010);
        SegmentedAddress iret = new(0x1234, 0x0013);
        SegmentedAddress callee = new(0x1234, 0x0016);
        machine.Memory.UInt8[handler.Linear] = 0xE8;      // CALL rel16
        machine.Memory.UInt16[handler.Linear + 1] = 0x0003; // +3 from end of call -> 0016
        machine.Memory.UInt8[iret.Linear] = 0xCF;         // IRET right after the call
        machine.Memory.UInt8[callee.Linear] = 0xC3;       // RET

        InstallVector8(machine, handler);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();

        machine.CfgCpu.CfgNodeFeeder.NodeIndex.HasAddress(callee).Should().BeTrue(
            "the direct call target inside the handler is a static successor and decodes");
        machine.CfgCpu.CfgNodeFeeder.NodeIndex.HasAddress(iret).Should().BeFalse(
            "guest exploration invents no continuation past a call");
    }

    [Fact]
    public void OverwritingAcceptedCodeRetainsTheSpeculativeNode() {
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(Settings(), JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        SegmentedAddress handler = new(0x1234, 0x0010);
        WriteIret(machine, handler);
        InstallVector8(machine, handler);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        machine.CfgCpu.CfgNodeFeeder.NodeIndex.HasAddress(handler).Should().BeTrue();

        // Speculative code is not monitored: overwriting its bytes does not invalidate the node.
        machine.Memory.UInt8[handler.Linear] = 0x90;
        machine.CfgCpu.CfgNodeFeeder.NodeIndex.HasAddress(handler).Should().BeTrue(
            "a write over accepted speculative code does not invalidate the node");
    }

    [Fact]
    public void ProgramLoadDropsPartiallyWrittenCells() {
        SegmentedAddress handler = new(0x1234, 0x0010);
        using AsmRunScope scope = AsmScenarioCatalog.ExecEnvironmentIsolation().Prepare();
        AsmRunSettings settings = scope.Fixture.Settings with {
            ConfigureMachine = parent => parent.Memory.UInt16[Vector8Cell] = handler.Offset
        };
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(settings, JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        WriteIret(machine, handler);
        machine.Memory.UInt16[Vector8Cell + 2] = handler.Segment;
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        EntryPoints(machine).Keys.Should().NotContain(handler);

        machine.Memory.UInt16[Vector8Cell] = handler.Offset;
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        EntryPoints(machine).Keys.Should().Contain(handler);
    }

    [Theory]
    [InlineData(0x60)]
    [InlineData(0x1B)]
    [InlineData(0x23)]
    [InlineData(0x24)]
    public void SoftwareVectorInstallDecodesButIsNoGenerationRoot(byte vector) {
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(Settings(), JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        // Offset zero is a legal handler offset.
        SegmentedAddress handler = new(0x1234, 0x0000);
        WriteIret(machine, handler);
        machine.Memory.UInt32[(uint)vector * 4] = FarValue(handler);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();

        machine.CfgCpu.CfgNodeFeeder.NodeIndex.HasAddress(handler).Should().BeTrue(
            "a software vector install is real code the program can call, so it decodes");
        EntryPoints(machine).Keys.Should().NotContain(handler,
            "a software vector is not machine-invocable, so its handler is no generation root");
    }

    [Theory]
    [InlineData(0x1C)]
    [InlineData(0x28)]
    public void ChainedVectorInstallIsAGenerationRootButNoHardwareDispatchTarget(byte vector) {
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(Settings(), JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        SegmentedAddress handler = new(0x1234, 0x0010);
        WriteIret(machine, handler);
        machine.Memory.UInt32[(uint)vector * 4] = FarValue(handler);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();

        EntryPoints(machine).Keys.Should().Contain(handler,
            "a chained vector is machine-invocable: the emulator raises it itself");
        machine.CfgCpu.ExecutionContextManager.HardwareInterruptDispatchTargets.Should().NotContain((vector, handler),
            "a chained vector is not hardware-triggered, so its install is no dispatch target");
    }

    [Fact]
    public void PointerInsideIvtIsIgnoredButSegmentZeroAboveIvtInstalls() {
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(Settings(), JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        // 0002:0002 is linear 0x22: inside the IVT itself, which never holds handler code.
        SegmentedAddress insideIvt = new(0x0002, 0x0002);
        InstallVector8(machine, insideIvt);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        machine.CfgCpu.CfgNodeFeeder.NodeIndex.HasAddress(insideIvt).Should().BeFalse(
            "a pointer back into the IVT itself is data, not handler code");

        // 0000:0400 is linear 0x400: the start of the BIOS data area, which never holds
        // handler code either.
        SegmentedAddress biosDataArea = new(0x0000, 0x0400);
        InstallVector8(machine, biosDataArea);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        machine.CfgCpu.CfgNodeFeeder.NodeIndex.HasAddress(biosDataArea).Should().BeFalse(
            "a pointer into the BIOS data area is data, not handler code");

        // Segment zero above the IVT and BIOS data area (linear >= 0x500) is a legal real-mode target.
        SegmentedAddress lowHandler = new(0x0000, 0x0500);
        WriteIret(machine, lowHandler);
        InstallVector8(machine, lowHandler);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        EntryPoints(machine).Keys.Should().Contain(lowHandler,
            "a segment-zero pointer above the IVT and BIOS data area is a legal install");
    }

    [Theory]
    [InlineData(0xFFFF, 0x0001)]
    [InlineData(0x1234, 0xFFFF)]
    public void HandlerWithMaximumSegmentOrOffsetIsDiscovered(int segment, int offset) {
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(Settings(), JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        SegmentedAddress handler = new((ushort)segment, (ushort)offset);
        WriteIret(machine, handler);
        InstallVector8(machine, handler);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();

        EntryPoints(machine).Keys.Should().Contain(handler);
    }

    [Theory]
    [InlineData(0xFFFE)]
    [InlineData(0xFFFD)]
    public void GuestDecodeFaultDoesNotAbortDiscoveryOrPoisonReinstall(int offset) {
        AsmRunSettings settings = Settings() with { CpuModel = CpuModel.INTEL_80386 };
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(settings, JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        SegmentedAddress entry = new(0x1234, (ushort)offset);
        SegmentedAddress faulting = new(0x1234, 0xFFFE);
        machine.Memory.UInt8[faulting.Linear - 1] = 0x90; // NOP before the faulting successor
        machine.Memory.UInt16[faulting.Linear] = 0x0F66; // Two-byte opcode fetch at FFFF crosses the segment limit.
        InstallVector8(machine, entry);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        machine.CfgCpu.CfgNodeFeeder.NodeIndex.HasAddress(faulting).Should().BeFalse();
        WriteIret(machine, faulting);
        InstallVector8(machine, faulting);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();
        EntryPoints(machine).Keys.Should().Contain(faulting);
    }

    [Fact]
    public void HardwareEntryInsideSoftwareWalkBecomesBlockEntry() {
        using AsmFixtureRun run = AsmFixtureRunner.RunSettings(Settings(), JitMode.InterpretedOnly);
        Machine machine = run.Machine;
        SegmentedAddress software = new(0x3000, 0x0100);
        SegmentedAddress irq = new(0x3000, 0x0101);
        // nop, nop, iret: the software-vector walk from 0100 continues straight through 0101.
        machine.Memory.UInt8[software.Linear] = 0x90;
        machine.Memory.UInt8[software.Linear + 1] = 0x90;
        machine.Memory.UInt8[software.Linear + 2] = 0xCF;
        machine.Memory.UInt32[0x60 * 4] = FarValue(software);
        InstallVector8(machine, irq);
        machine.CfgCpu.CfgNodeFeeder.DiscoveryQueue.Drain();

        machine.CfgCpu.CfgNodeFeeder.NodeIndex.HasAddress(software).Should().BeTrue(
            "the software vector install decodes its target");
        CfgInstruction handler = EntryPoints(machine)[irq].Should().ContainSingle(
            "the IRQ0 install at 0101 is a machine-invocable generation root").Which;
        handler.ContainingBlock.Should().NotBeNull(
            "a generation root belongs to a block");
        (handler.ContainingBlock?.Entry).Should().BeSameAs(handler,
            "a hardware interrupt dispatches to a block entry, so the root cannot stay mid-block");
    }
}
