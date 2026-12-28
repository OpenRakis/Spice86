namespace Spice86.Tests.AsmFixtures;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.OperatingSystem.Structures;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.VM.Breakpoint;
using Spice86.Shared.Utils;

using Spice86.Tests.Dos;
using Spice86.Tests.Utility;

/// <summary>
/// Enumerable catalogue of the runnable ASM test scenarios: the CPU fixtures and the prepared DOS
/// scenarios. Both the interpreted and the generated entry points run a scenario from here through the
/// same preparation, the same oracle and the same golden comparisons. A scenario owns its identity,
/// its resource dependencies, its fresh-run preparation and one oracle; helper programs such as
/// child.com run under their parent scenario and are resource dependencies, not standalone entries.
/// </summary>
internal static class AsmScenarioCatalog {
    private const string LargestFreeBlockObservation = "largestFreeBlock";
    private const string TestPortResultsObservation = "testPortResults";
    private const byte TestPortSuccess = 0x00;
    private const byte TestPortFailure = 0xFF;
    private const ushort MinFreeParagraphsAfterTsr = 0x8000;

    /// <summary>Every registered scenario: the CPU fixtures first, then the DOS scenarios, then the
    /// BIOS, video and sound scenarios.</summary>
    public static IReadOnlyList<AsmScenario> All =>
        [.. BuildCpuScenarios(), .. DosScenarios, .. BiosDeviceScenarios];

    /// <summary>Every DOS program scenario, so one entry point can cover them all.</summary>
    public static IReadOnlyList<AsmScenario> DosScenarios => [
        .. TsrScenarios,
        .. ExecScenarios,
        .. ReallocScenarios,
        .. EmsScenarios,
        .. XmsScenarios,
        .. Int21Scenarios,
        .. BatchScenarios,
        .. BootstrapScenarios,
        .. ConsoleProgramScenarios,
        CompiledCompilerIdioms(GenerationPolicy.Strict),
        CompiledCompilerIdioms(RelaxedSavedSlotsPolicy)
    ];

    /// <summary>Batch scripts routed through COMMAND.COM: redirection, labels, subroutines, call expansion,
    /// FOR loops, CHOICE and IF routing, TSR continuation and the script effects on the filesystem.</summary>
    public static IReadOnlyList<AsmScenario> BatchScenarios => DosBatchScenarioCatalog.BatchScenarios;

    /// <summary>Boot-time scripts: AUTOEXEC.BAT content, the boot-time batch execution and the
    /// slash-path bootstrap under a live shell.</summary>
    public static IReadOnlyList<AsmScenario> BootstrapScenarios => DosBatchScenarioCatalog.BootstrapScenarios;

    /// <summary>Console programs: IOCTL subfunctions, INT 21h console character and string services, the
    /// unsupported call matrix and the INT 16h extended-key services.</summary>
    public static IReadOnlyList<AsmScenario> ConsoleProgramScenarios => ConsoleProgramScenarioCatalog.Scenarios;

    /// <summary>DOS INT 21h programs: simple resources, wildcard/short-name searches, file attributes, seek
    /// offsets, environment/PSP checks, program arguments, child return codes, redirected stdin, mounted
    /// CD-ROM and floppy images, and the Ctrl-C/Ctrl-Break keyboard cases.</summary>
    public static IReadOnlyList<AsmScenario> Int21Scenarios => Int21ScenarioCatalog.Scenarios;

    /// <summary>BIOS, RTC, video and sound programs: CMOS/RTC port access, INT 1A/15h/70h time services,
    /// DOS date/time services, the VGA scroll-up and the OPL and Sound Blaster timing programs.</summary>
    public static IReadOnlyList<AsmScenario> BiosDeviceScenarios => BiosDeviceScenarioCatalog.Scenarios;

    /// <summary>Finds a BIOS, video or sound scenario by its stable identity.</summary>
    /// <param name="identity">Identity of the scenario.</param>
    /// <returns>The scenario with that identity.</returns>
    /// <exception cref="InvalidOperationException">No BIOS or device scenario has that identity.</exception>
    public static AsmScenario BiosDeviceScenario(string identity) => BiosDeviceScenarioCatalog.Scenario(identity);

    /// <summary>TSR programs: the exit-code cases, the parent-PSP allocation regression and the batch that
    /// continues after the resident program terminated.</summary>
    public static IReadOnlyList<AsmScenario> TsrScenarios => [
        TsrExitCode("tsr22h.com", 0),
        TsrExitCode("tsr_basic.com", 0),
        TsrExitCode("tsr_zero_paragraphs.com", 0, DosProgramSegmentPrefix.PspSizeInParagraphs),
        TsrExitCode("tsr_valid_paragraphs.com", 0),
        TsrExitCode("tsr_return_code.com", 66),
        TsrExitCode("tsr_large_paragraphs.com", 0),
        TsrExitCode("tsr_interrupt_vector.com", 0),
        TsrInt27("tsr_int27_minimum", "0", 6),
        TsrInt27("tsr_int27_aligned", "1", 0x20),
        TsrInt27("tsr_int27_rounded", "2", 0x21),
        TsrInt27("tsr_int27_maximum", "3", 0x1000),
        TsrInt27McbSp(),
        TsrParentPspAllocation(),
        TsrBatchContinues()
    ];

    /// <summary>EXEC scenarios: the master program with its overlay, the FCB parent with its child and
    /// the environment isolation parent with its child.</summary>
    public static IReadOnlyList<AsmScenario> ExecScenarios => [
        ExecModesAndOverlays().WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DosExecModesAndOverlays),
        FcbChild().WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DosFcbChild),
        ExecEnvironmentIsolation()
    ];

    /// <summary>DOS reallocation programs, one per padding size, each checking the carry flag of AH=4Ah.</summary>
    public static IReadOnlyList<AsmScenario> ReallocScenarios => [
        ReallocPadding("realloc_test_pad0.com"),
        ReallocPadding("realloc_test_pad1.com"),
        ReallocPadding("realloc_test_pad12.com"),
        ReallocPadding("realloc_test_pad13.com"),
        ReallocPadding("realloc_test_pad15.com"),
        ReallocPadding("realloc_test_pad16.com")
    ];

    /// <summary>EMS programs, run with EMS enabled and XMS disabled.</summary>
    public static IReadOnlyList<AsmScenario> EmsScenarios => [
        EmsResource("ems_detection_interrupt_vector.com"),
        EmsResource("ems_detection_device_name.com"),
        EmsResource("ems_get_status.com"),
        EmsResource("ems_get_page_frame_segment.com"),
        EmsResource("ems_get_unallocated_page_count.com"),
        EmsResource("ems_allocate_pages.com"),
        EmsResource("ems_map_handle_page.com"),
        EmsResource("ems_memory_access_mapped_pages.com"),
        EmsResource("ems_deallocate_pages.com"),
        EmsResource("ems_get_version.com"),
        EmsResource("ems_save_page_map.com"),
        EmsResource("ems_restore_page_map.com"),
        EmsResource("ems_get_handle_count.com"),
        EmsResource("ems_get_handle_pages.com"),
        EmsResource("ems_allocate_zero_pages.com"),
        EmsResource("ems_map_invalid_handle.com"),
        EmsResource("ems_logical_pages_independent.com"),
        EmsResource("ems_map_physical_page_4.com"),
        EmsResource("ems_handle_allocation_after_deallocation.com")
    ];

    /// <summary>XMS programs, run with XMS enabled and the A20 gate closed.</summary>
    public static IReadOnlyList<AsmScenario> XmsScenarios => [
        XmsResource("xms_installation_check.com"),
        XmsResource("xms_entry_point.com"),
        XmsResource("xms_request_release_umb.com"),
        TestPortResourceScenario("XmsTests", "xms_umb_disabled.com", enableEms: false, enableXms: true,
            enableUmb: false)
    ];

    /// <summary>Finds a DOS scenario by its stable identity.</summary>
    /// <param name="identity">Identity of the scenario.</param>
    /// <returns>The scenario with that identity.</returns>
    /// <exception cref="InvalidOperationException">No DOS scenario has that identity.</exception>
    public static AsmScenario DosScenario(string identity) {
        return DosScenarios.FirstOrDefault(scenario => scenario.Identity == identity)
            ?? throw new InvalidOperationException($"No DOS scenario with identity '{identity}'.");
    }

    /// <summary>A simple CPU fixture: the bin run and its typed memory expectations checked as the oracle.</summary>
    /// <param name="binName">Bin name under Resources/cpuTests.</param>
    /// <param name="expectations">Factory for the expected memory image.</param>
    /// <returns>The scenario for that bin.</returns>
    public static AsmScenario CpuBin(string binName, Func<MemoryExpectations> expectations) =>
        AsmScenario.FromFixture(binName, () => AsmFixtureCatalog.CpuFixture(binName, expectations()));

    /// <summary>
    /// Runs a TSR program that terminates; DOS keeps its exit code in the SDA. Each run prepares an
    /// independent directory holding the program, so discovery and generated execution never share a
    /// host file.
    /// </summary>
    /// <param name="programName">File name of the TSR program under Resources/DosTsrTests.</param>
    /// <param name="expectedExitCode">Exit code the program terminates with.</param>
    /// <param name="expectedResidentBlockParagraphs">When set, the size in paragraphs of the MCB
    /// block the resident program keeps.</param>
    /// <returns>The scenario for that program.</returns>
    public static AsmScenario TsrExitCode(string programName, byte expectedExitCode,
        ushort? expectedResidentBlockParagraphs = null) {
        string identity = Path.GetFileNameWithoutExtension(programName);
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string target = CopyResourceFile("DosTsrTests", programName, directory);
            AsmRunSettings settings = new() {
                BinName = target,
                ScenarioName = identity,
                MaxCycles = 200000L,
                InstallInterruptVectors = true,
                EnableA20Gate = true
            };
            return new AsmFixture(settings, [], result => {
                ushort returnCode = result.Memory.UInt16[
                    DosSwappableDataArea.BaseSegment, DosSwappableDataArea.ReturnCodeOffset];
                ((byte)(returnCode & 0xFF)).Should().Be(expectedExitCode,
                    $"{programName} leaves its exit code in DOS's SDA");
                if (expectedResidentBlockParagraphs is { } expectedParagraphs) {
                    SegmentedAddress entry =
                        result.Observations.Get<SegmentedAddress>(AsmRunScope.EntryPointObservation);
                    DosMemoryControlBlock block = new(result.Memory,
                        MemoryUtils.ToPhysicalAddress((ushort)(entry.Segment - 1), 0));
                    block.Size.Should().Be(expectedParagraphs,
                        $"{programName} keeps {expectedParagraphs} paragraphs resident");
                }
            });
        }, [$"DosTsrTests/{programName}"]);
    }

    private static AsmScenario TsrInt27(string identity, string argument, ushort expectedParagraphs) {
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string target = CopyResourceFile("DosTsrTests", "tsr_int27.com", directory);
            AsmRunSettings settings = new() {
                BinName = target,
                ScenarioName = identity,
                ExeArgs = argument,
                MaxCycles = 200000L,
                InstallInterruptVectors = true,
                EnableA20Gate = true
            };
            return new AsmFixture(settings, [], result => {
                SegmentedAddress entry = result.Observations.Get<SegmentedAddress>(AsmRunScope.EntryPointObservation);
                ushort psp = entry.Segment;
                DosMemoryControlBlock block = new(result.Memory, MemoryUtils.ToPhysicalAddress((ushort)(psp - 1), 0));
                block.Size.Should().Be(expectedParagraphs);
                block.PspSegment.Should().Be(psp);
                result.Memory.UInt16[DosSwappableDataArea.BaseSegment, DosSwappableDataArea.ReturnCodeOffset]
                    .Should().Be(0x0300);
            });
        }, ["DosTsrTests/tsr_int27.com"]) { PrimaryResourceFileName = "tsr_int27.com" };
    }

    /// <summary>
    /// Runs INT 27h with SP parked at 0066h, so the interrupt frame the terminate path pushes lands
    /// exactly where the free MCB of the resized allocation must appear (segment PSP+6). The MCB
    /// chain after the run must still be valid.
    /// </summary>
    /// <returns>The scenario whose oracle reads the free MCB created by the resize.</returns>
    private static AsmScenario TsrInt27McbSp() {
        const string identity = "tsr_int27_mcb_sp";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string target = CopyResourceFile("DosTsrTests", "tsr_int27_mcb_sp.com", directory);
            AsmRunSettings settings = new() {
                BinName = target,
                ScenarioName = identity,
                MaxCycles = 200000L,
                InstallInterruptVectors = true,
                EnableA20Gate = true
            };
            return new AsmFixture(settings, [], result => {
                SegmentedAddress entry = result.Observations.Get<SegmentedAddress>(AsmRunScope.EntryPointObservation);
                ushort psp = entry.Segment;
                DosMemoryControlBlock resident = new(result.Memory, MemoryUtils.ToPhysicalAddress((ushort)(psp - 1), 0));
                resident.Size.Should().Be(6);
                resident.PspSegment.Should().Be(psp);
                DosMemoryControlBlock free = new(result.Memory, MemoryUtils.ToPhysicalAddress((ushort)(psp + 6), 0));
                new byte[] { (byte)'M', (byte)'Z' }.Should().Contain(free.TypeField,
                    "the frame pushed for INT 27h must not overwrite the free MCB of the resized allocation");
                free.IsFree.Should().BeTrue();
            });
        }, ["DosTsrTests/tsr_int27_mcb_sp.com"]) { PrimaryResourceFileName = "tsr_int27_mcb_sp.com" };
    }

    /// <summary>
    /// Reproduces the Maupiti Island bug: the game reads the parent (COMMAND.COM) PSP[0x02]
    /// ("first segment beyond parent's allocation") and uses it directly as the TSR paragraph
    /// count (DX). In Spice86 the fake COMMAND.COM PSP had CurrentSize set to
    /// LastFreeSegment (0x9FFF), so DX became 0x9FFF - exhausting all conventional memory.
    /// After the fix, COMMAND.COM PSP[0x02] = CommandComSegment + PspSizeInParagraphs = 0x70,
    /// so DX = 0x70, and nearly all of conventional memory remains free afterwards.
    /// </summary>
    /// <returns>The scenario, whose oracle reads the DOS allocation map of the finished run.</returns>
    public static AsmScenario TsrParentPspAllocation() {
        const string identity = "tsr_parent_psp_size";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string target = CopyResourceFile("DosTsrTests", "tsr_parent_psp_size.com", directory);
            scope.AddObservationProvider(LargestFreeBlockObservation,
                machine => machine.Dos.MemoryManager.FindLargestFree());
            AsmRunSettings settings = new() {
                BinName = target,
                ScenarioName = identity,
                MaxCycles = 200000L,
                InstallInterruptVectors = true,
                EnableA20Gate = true
            };
            return new AsmFixture(settings, [], result => {
                DosMemoryControlBlock largestFree =
                    result.Observations.Get<DosMemoryControlBlock>(LargestFreeBlockObservation);
                largestFree.IsFree.Should().BeTrue(
                    "after a TSR that uses parent PSP[0x02] as DX, conventional memory must have a large free block");
                largestFree.Size.Should().BeGreaterThan(MinFreeParagraphsAfterTsr,
                    "after TSR the bulk of conventional memory must still be free;" +
                    " if only 2 paragraphs (the env block) are free the bug is still present");
            });
        }, ["DosTsrTests/tsr_parent_psp_size.com"]);
    }

    /// <summary>
    /// Runs START.BAT, which launches a resident program and then a second program. The batch interpreter
    /// must continue with the next command after the TSR terminated, so the second program writes its
    /// marker to the first video cell.
    /// </summary>
    /// <returns>The scenario, with tsr_basic.com as a resource dependency.</returns>
    public static AsmScenario TsrBatchContinues() {
        const string identity = "tsr_batch_continues";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            CopyResourceFile("DosTsrTests", "tsr_basic.com", "TSR_BASIC.COM", directory);
            CopyResourceFile("DosConsoleProgramTests", "video_writer_z_0.com", "WRITER.COM", directory);
            string startBatch = Path.Join(directory, "START.BAT");
            File.WriteAllText(startBatch, "TSR_BASIC.COM\r\nWRITER.COM\r\n");
            DosTestFiles.SetFixedTimes(startBatch);
            AsmRunSettings settings = new() {
                BinName = startBatch,
                ScenarioName = identity,
                MaxCycles = 300000L,
                InstallInterruptVectors = true,
                CDrive = directory
            };
            return new AsmFixture(settings, [], result =>
                VideoMemoryReader.ReadCells(result.Memory, 1).Should().Be("Z",
                    "the batch must continue to WRITER.COM after the TSR terminated"));
        }, ["DosTsrTests/tsr_basic.com"]);
    }

    /// <summary>The master program EXECs children in several modes and reads back an overlay; generated
    /// code must follow every child entry and unwind back to the parent on terminate.</summary>
    /// <returns>The scenario, with child.com, tsr_hook.com and the overlay as resource dependencies.</returns>
    public static AsmScenario ExecModesAndOverlays() {
        return new AsmScenario("dos_exec_modes_and_overlays", scope => {
            string directory = scope.CreateWorkingDirectory("dos_exec_modes_and_overlays");
            CopyResourceFile("DosExecTests", "dos_exec_master.com", directory);
            CopyResourceFile("DosExecTests", "child.com", directory);
            CopyResourceFile("DosExecTests", "tsr_hook.com", directory);
            CopyResourceFile("DosExecTests", "overlay_driver.bin", directory);
            File.Move(Path.Join(directory, "overlay_driver.bin"), Path.Join(directory, "dos_exec_master.000"));
            AsmRunSettings settings = ExecSettings("dos_exec_modes_and_overlays", directory, "dos_exec_master.com");
            return new AsmFixture(settings, [], result =>
                VideoMemoryReader.ReadCells(result.Memory, 80 * 25).Should().Contain("SEMJCTLOAV"));
        }, [
            "DosExecTests/dos_exec_master.com",
            "DosExecTests/child.com",
            "DosExecTests/tsr_hook.com",
            "DosExecTests/overlay_driver.bin"
        ]);
    }

    /// <summary>An FCB-using parent EXECs a child and keeps its own FCB state; generated code must follow the
    /// child entry and unwind back to the parent on terminate.</summary>
    /// <returns>The scenario, with fcbchild.com as a resource dependency.</returns>
    public static AsmScenario FcbChild() {
        return new AsmScenario("dos_fcb_child", scope => {
            string directory = scope.CreateWorkingDirectory("dos_fcb_child");
            CopyResourceFile("DosFcbTests", "fcb_process_isolation.com", directory);
            CopyResourceFile("DosFcbTests", "fcbchild.com", directory);
            AsmRunSettings settings = ExecSettings("dos_fcb_child", directory, "fcb_process_isolation.com");
            return new AsmFixture(settings, [], result =>
                VideoMemoryReader.ReadCells(result.Memory, 80 * 25).Should().Contain("SCWOXER"));
        }, [
            "DosFcbTests/fcb_process_isolation.com",
            "DosFcbTests/fcbchild.com"
        ]).WithTimingDependentState("FCB writes stamp the cycle-based emulated clock, and generated execution consumes different cycles than the interpreter, so the DOS timestamps in memory differ");
    }

    /// <summary>The parent supplies its own environment block through the EXEC parameter block; the child
    /// mutates the supplied value in its child-owned copy and the parent verifies the supplied block
    /// survives the child termination untouched.</summary>
    /// <returns>The scenario, with exec_env_child.com as a resource dependency.</returns>
    public static AsmScenario ExecEnvironmentIsolation() {
        return new AsmScenario("dos_exec_env_isolation", scope => {
            string directory = scope.CreateWorkingDirectory("dos_exec_env_isolation");
            CopyResourceFile("DosExecTests", "exec_env_parent.com", directory);
            CopyResourceFile("DosExecTests", "exec_env_child.com", directory);
            AsmRunSettings settings = ExecSettings("dos_exec_env_isolation", directory, "exec_env_parent.com");
            return new AsmFixture(settings, [], result =>
                VideoMemoryReader.ReadCells(result.Memory, 80 * 25).Should().Contain("EJCI"));
        }, [
            "DosExecTests/exec_env_parent.com",
            "DosExecTests/exec_env_child.com"
        ]);
    }

    private static AsmRunSettings ExecSettings(string scenarioName, string cDrive, string programName) {
        return new AsmRunSettings {
            BinName = Path.Join(cDrive, programName),
            ScenarioName = scenarioName,
            MaxCycles = 300000L,
            InstallInterruptVectors = true,
            EnableXms = true,
            EnableEms = true,
            CDrive = cDrive,
            ConfigureMachine = machine => machine.CpuState.Flags.CpuModel = CpuModel.INTEL_80286
        };
    }

    /// <summary>
    /// Runs INT 21h, AH=4Ah with the padding the program was assembled with. The program reports the
    /// outcome through the carry flag when the machine stops, so the scenario captures CF at the stop
    /// breakpoint exactly as the original test did.
    /// </summary>
    /// <param name="fileName">File name of the program under Resources/DosReallocTest.</param>
    /// <returns>The scenario for that program.</returns>
    private static AsmScenario ReallocPadding(string fileName) {
        string identity = Path.GetFileNameWithoutExtension(fileName);
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string target = CopyResourceFile("DosReallocTest", fileName, directory);
            bool reallocSucceeded = false;
            AsmRunSettings settings = new() {
                BinName = target,
                ScenarioName = identity,
                MaxCycles = 50000L,
                InstallInterruptVectors = true,
                ConfigureMachine = machine => machine.EmulatorBreakpointsManager.ToggleBreakPoint(
                    new AddressBreakPoint(BreakPointType.MACHINE_STOP, 0,
                        (_, _) => reallocSucceeded = !machine.CpuState.CarryFlag, true), true)
            };
            return new AsmFixture(settings, [], result => reallocSucceeded.Should().BeTrue(
                $"DOS INT 21h AH=4Ah (realloc) should succeed (CF=0) for {fileName}"));
        }, [$"DosReallocTest/{fileName}"]);
    }

    private static AsmScenario EmsResource(string fileName) {
        return TestPortResourceScenario("EmsTests", fileName, enableEms: true, enableXms: false,
            enableUmb: true);
    }

    private static AsmScenario XmsResource(string fileName) {
        return TestPortResourceScenario("XmsTests", fileName, enableEms: false, enableXms: true,
            enableUmb: true);
    }

    /// <summary>
    /// Runs a DOS program that reports every checked call through the shared test result ports 0x999 and
    /// 0x998. Each run installs its own handler on the fresh machine, and the oracle requires at least one
    /// success byte and no failure byte.
    /// </summary>
    /// <param name="resourceSubDirectory">Resource folder holding the program.</param>
    /// <param name="fileName">File name of the program.</param>
    /// <param name="enableEms">Whether the run provides EMS.</param>
    /// <param name="enableXms">Whether the run provides XMS.</param>
    /// <param name="enableUmb">Whether the run provides DOS upper memory blocks.</param>
    /// <returns>The scenario for that program.</returns>
    private static AsmScenario TestPortResourceScenario(string resourceSubDirectory, string fileName,
        bool enableEms, bool enableXms, bool enableUmb) {
        string identity = Path.GetFileNameWithoutExtension(fileName);
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string target = CopyResourceFile(resourceSubDirectory, fileName, directory);
            AsmRunSettings settings = new() {
                BinName = target,
                ScenarioName = identity,
                MaxCycles = 100000L,
                InstallInterruptVectors = true,
                EnableEms = enableEms,
                EnableXms = enableXms,
                EnableUmb = enableUmb,
                ConfigureMachine = machine => scope.Register(TestPortResultsObservation,
                    new TestIoPortHandler(machine.CpuState, Substitute.For<ILogger>(), machine.IoPortDispatcher))
            };
            return new AsmFixture(settings, [], result => {
                TestIoPortHandler testHandler =
                    result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
                testHandler.Results.Should().Contain(TestPortSuccess, $"{fileName} must report success");
                testHandler.Results.Should().NotContain(TestPortFailure, $"{fileName} must not report failure");
            });
        }, [$"{resourceSubDirectory}/{fileName}"]);
    }

    /// <summary>Runs the Open Watcom-compiled `compiler_idioms.exe` with argument 7: the console
    /// oracle checks the `total * 2 + w` long fold, the long `/10`, the signed `/2`, the `!count`
    /// boolean and the `1..9` range result of real compiler codegen.</summary>
    /// <returns>The scenario, with the compiled program as its primary resource.</returns>
    private static AsmScenario CompiledCompilerIdioms(GenerationPolicy policy) {
        return new AsmScenario("compiled_compiler_idioms", scope => {
            DosProgramRun run = new(scope, "compiled_compiler_idioms");
            run.ResourceCopy("NativeDosTests", "compiler_idioms.exe", "IDIOMS.EXE");
            AsmRunSettings settings = run.Settings("IDIOMS.EXE") with {
                ExeArgs = "7", MaxCycles = 3000000,
                GenerationPolicy = policy
            };
            return run.RunCustomSettings(settings, result =>
                DosProgramRun.ScreenText(result).Should().Contain("581 58 -3 0 1"));
        }, ["NativeDosTests/compiler_idioms.exe"]) {
            PrimaryResourceFileName = "NativeDosTests/compiler_idioms.exe"
        };
    }

    private static string CopyResourceFile(string resourceSubDirectory, string fileName, string targetDirectory) {
        return CopyResourceFile(resourceSubDirectory, fileName, fileName, targetDirectory);
    }

    private static string CopyResourceFile(string resourceSubDirectory, string sourceFileName, string targetFileName,
        string targetDirectory) {
        string source = Path.Join(AppContext.BaseDirectory, "Resources", resourceSubDirectory, sourceFileName);
        string target = Path.Join(targetDirectory, targetFileName);
        File.Copy(source, target, overwrite: true);
        DosTestFiles.SetFixedTimes(target);
        return target;
    }

    private static IReadOnlyList<AsmScenario> BuildCpuScenarios() {
        List<AsmScenario> scenarios = [
            AsmScenario.FromFixture("idiom_dead_store", () => AsmFixtureCatalog.Idiom("idiom_dead_store",
                (0x600, 0x01), (0x601, 0x22)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomDeadStore),
            AsmScenario.FromFixture("idiom_div16_named", () => AsmFixtureCatalog.Idiom("idiom_div16_named",
                (0x600, 0x01), (0x601, 0xAA)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomDiv16Named),
            AsmScenario.FromFixture("idiom_wide_values", () => AsmFixtureCatalog.Idiom("idiom_wide_values",
                (0x600, 0x01), (0x601, 0x12), (0x602, 0x34), (0x610, 0x34), (0x611, 0x12),
                (0x612, 0x78), (0x613, 0x56), (0x614, 0x34), (0x615, 0x12)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomWideValues),
            AsmScenario.FromFixture("idiom_flag_idioms", () => AsmFixtureCatalog.Idiom("idiom_flag_idioms",
                (0x600, 0x01), (0x601, 0x01), (0x602, 0x01)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomFlagIdioms),
            AsmScenario.FromFixture("idiom_locals_naming", () => AsmFixtureCatalog.Idiom("idiom_locals_naming",
                (0x600, 0x01), (0x601, 0x04), (0x610, 0xAA), (0x611, 0xAA), (0x612, 0xAA), (0x613, 0xAA)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomLocalsNaming),
            AsmScenario.FromFixture("idiom_typed_signature", () => AsmFixtureCatalog.Idiom("idiom_typed_signature",
                (0x600, 0x01), (0x601, 0x35), (0x602, 0x45)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomTypedSignature),
            AsmScenario.FromFixture("idiom_stack_save_restore", () => AsmFixtureCatalog.Idiom("idiom_stack_save_restore",
                (0x600, 0x01), (0x601, 0xDD), (0x602, 0x11)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomStackSaveRestore),
            AsmScenario.FromFixture("idiom_call_sites", () => AsmFixtureCatalog.Idiom("idiom_call_sites",
                (0x600, 0x01), (0x601, 0x42), (0x602, 0x55)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomCallSites),
            AsmScenario.FromFixture("idiom_dead_store", () => AsmFixtureCatalog.Idiom("idiom_dead_store",
                (0x600, 0x01), (0x601, 0x22)).WithGenerationPolicy(AsmExactPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomDeadStoreAsmExact),
            AsmScenario.FromFixture("idiom_typed_signature", () => AsmFixtureCatalog.Idiom("idiom_typed_signature",
                (0x600, 0x01), (0x601, 0x35), (0x602, 0x45)).WithGenerationPolicy(AsmExactPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomTypedSignatureAsmExact),
            AsmScenario.FromFixture("idiom_stack_save_restore", () => AsmFixtureCatalog.Idiom("idiom_stack_save_restore",
                (0x600, 0x01), (0x601, 0xDD), (0x602, 0x11)).WithGenerationPolicy(AsmExactPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomStackSaveRestoreAsmExact),
            AsmScenario.FromFixture("idiom_call_sites", () => AsmFixtureCatalog.Idiom("idiom_call_sites",
                (0x600, 0x01), (0x601, 0x42), (0x602, 0x55)).WithGenerationPolicy(AsmExactPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomCallSitesAsmExact),
            AsmScenario.FromFixture("idiom_contracts", () => AsmFixtureCatalog.Idiom("idiom_contracts",
                (0x600, 0x01), (0x601, 0xDD), (0x602, 0x42)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomContracts),
            AsmScenario.FromFixture("idiom_jump_table_switch", () => AsmFixtureCatalog.Idiom("idiom_jump_table_switch",
                (0x600, 0x01), (0x601, 0xD0), (0x602, 0xD1)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomJumpTableSwitch),
            AsmScenario.FromFixture("idiom_fail_as_untested", () => AsmFixtureCatalog.Idiom("idiom_fail_as_untested",
                (0x600, 0x01), (0x601, 0xDD)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomFailAsUntested),
            AsmScenario.FromFixture("idiom_memory_accessors", () => AsmFixtureCatalog.Idiom("idiom_memory_accessors",
                (0x600, 0x01), (0x601, 0x78), (0x602, 0x42), (0x603, 0x42)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomMemoryAccessors),
            AsmScenario.FromFixture("idiom_stack_frames", () => AsmFixtureCatalog.Idiom("idiom_stack_frames",
                (0x600, 0x01), (0x601, 0x43)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomStackFrames),
            AsmScenario.FromFixture("idiom_fault_dispatch", () => AsmFixtureCatalog.Idiom("idiom_fault_dispatch",
                (0x600, 0x01), (0x601, 0x42)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomFaultDispatch),
            AsmScenario.FromFixture("idiom_strict_abandoned_stack_slots",
                () => AsmFixtureCatalog.Idiom("idiom_relaxation_stack", "idiom_strict_abandoned_stack_slots", (0x600, 0x01), (0x601, 0x34), (0x602, 0x78)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomStrictStack),
            AsmScenario.FromFixture("idiom_strict_unknown_memory_is_ram",
                () => AsmFixtureCatalog.Idiom("idiom_relaxation_base", "idiom_strict_unknown_memory_is_ram", (0x600, 0x01), (0x601, 0x42)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomStrictRam),
            AsmScenario.FromFixture("idiom_strict_accesses_stay_in_segment",
                () => AsmFixtureCatalog.Idiom("idiom_relaxation_segment", "idiom_strict_accesses_stay_in_segment",
                    (0x600, 0x01), (0x601, 0x34), (0x602, 0x12), (0x603, 0x78), (0x604, 0x56)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomStrictSegment),
            AsmScenario.FromFixture("idiom_strict_saved_slots",
                () => AsmFixtureCatalog.Idiom("idiom_relaxation_saved",
                    "idiom_strict_saved_slots", (0x600, 0x01), (0x601, 0x11), (0x603, 0x22)))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomStrictSaved),
            AsmScenario.FromFixture("idiom_relaxation_unknown_memory_is_ram",
                () => AsmFixtureCatalog.Idiom("idiom_relaxation_base", "idiom_relaxation_unknown_memory_is_ram", (0x600, 0x01), (0x601, 0x42))
                    .WithGenerationPolicy(RelaxedRamPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomRelaxationRam),
            AsmScenario.FromFixture("idiom_relaxation_accesses_stay_in_segment",
                () => AsmFixtureCatalog.Idiom("idiom_relaxation_segment", "idiom_relaxation_accesses_stay_in_segment",
                    (0x600, 0x01), (0x601, 0x34), (0x602, 0x12), (0x603, 0x78), (0x604, 0x56))
                    .WithGenerationPolicy(RelaxedSegmentPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomRelaxationSegment),
            AsmScenario.FromFixture("idiom_relaxation_abandoned_stack_slots",
                () => AsmFixtureCatalog.Idiom("idiom_relaxation_stack", "idiom_relaxation_abandoned_stack_slots", (0x600, 0x01), (0x601, 0x34), (0x602, 0x78))
                    .WithGenerationPolicy(RelaxedStackPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomRelaxationStack),
            AsmScenario.FromFixture("idiom_relaxation_saved_slots",
                () => AsmFixtureCatalog.Idiom("idiom_relaxation_saved",
                    "idiom_relaxation_saved_slots", (0x600, 0x01), (0x601, 0x11), (0x603, 0x22))
                    .WithGenerationPolicy(RelaxedSavedSlotsPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IdiomRelaxationSaved),
            AsmScenario.FromFixture("fpuinit", AsmFixtureCatalog.FpuInit),
            CpuBin("add", ArithmeticResults.Add),
            CpuBin("bcdcnv", ArithmeticResults.BcdConvert),
            CpuBin("cmpneg", ArithmeticResults.CompareNegate),
            CpuBin("datatrnf", CpuResults.DataTransfer),
            AsmScenario.FromFixture("div", () => AsmFixtureCatalog.ScratchFixture(
                "div", DivisionResults.Div(), expectDivideVector: true)),
            CpuBin("interrupt", CpuResults.InterruptFlow),
            CpuBin("jump1", CpuResults.Jump1).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.Jump1Spec),
            // jump2 exercises a runtime far-call dispatch; it must transfer explicitly on a matched
            // observed target instead of falling through to the trailing untested-target failure.
            CpuBin("jump2", CpuResults.Jump2).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.Jump2),
            CpuBin("rep", CpuResults.Repeat),
            AsmScenario.FromFixture("rotate", () => AsmFixtureCatalog.ScratchFixture(
                "rotate", ShiftResults.Rotate())),
            // segpr contains a direct call whose callee never returns during discovery, so there is no observed
            // continuation edge. The generator must still emit the call helper with the statically-known expected
            // return address, then guard the unobserved post-call path with an explicit untested failure.
            AsmScenario.FromFixture("segpr", () => AsmFixtureCatalog.CpuFixture("segpr", CpuResults.Segments())
                .WithEngineAssertions(AsmScenarioEngineAssertions.Segpr))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.Segpr),
            // shifts prints the count of a shift or rotate in the short 8-bit form, whatever the
            // parameter's C# type.
            CpuBin("shifts", ShiftResults.Shifts).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.Shifts),
            CpuBin("strings", CpuResults.Strings)
                .WithUncomparedRam(0x0FFFA, 2,
                    "the IRQ 0 frame's pushed return IP: on a back edge the generated loop header checks events after its first instruction, one instruction later than the interpreter delivers, so the frame returns to the next instruction"),
            CpuBin("sub", ArithmeticResults.Sub),
            CpuBin("bitwise", ArithmeticResults.Bitwise),
            CpuBin("control", CpuResults.Control),
            CpuBin("mul", ArithmeticResults.Multiply),
            AsmScenario.FromFixture("div2", AsmFixtureCatalog.Div2),
            // jmpmov exercises a runtime far-jump dispatch; it must transfer explicitly on a matched
            // observed target instead of falling through to the trailing untested-target failure.
            AsmScenario.FromFixture("jmpmov", () => AsmFixtureCatalog.JmpMov()
                .WithEngineAssertions(AsmScenarioEngineAssertions.JmpMov))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.Jmpmov),
            AsmScenario.FromFixture("returnedterminator", AsmFixtureCatalog.ReturnedTerminator),
            // The LOCK prefix validation correctly fires INT 6 (#UD) for architecturally invalid
            // uses of LOCK and does NOT fire it for valid uses.
            // Three valid cases (FASM assembles them directly, no INT 6 expected):
            //   LOCK ADD [mem], ax   -- ADD with memory destination
            //   LOCK INC word [mem]  -- INC with memory destination
            //   LOCK DEC word [mem]  -- DEC with memory destination
            // Three invalid cases (raw bytes, FASM refuses to assemble them, INT 6 expected):
            //   LOCK MOV [mem], ax   -- MOV is not in the LOCK-allowed instruction set
            //   LOCK ADD ax, bx      -- ADD allowed but destination is a register, not memory
            //   LOCK INC ax          -- INC allowed but destination is a register, not memory
            AsmScenario.FromFixture("lockprefix", AsmFixtureCatalog.LockPrefix),
            AsmScenario.FromFixture("selfmodifyvalue", () => AsmFixtureCatalog.SelfModifyValue()
                .WithEngineAssertions(AsmScenarioEngineAssertions.SelfModifyValue)),
            AsmScenario.FromFixture("selfmodifyshift", () => AsmFixtureCatalog.SelfModifyShift()
                .WithEngineAssertions(AsmScenarioEngineAssertions.SelfModifyShift)),
            AsmScenario.FromFixture("selfmodifyinstructions", AsmFixtureCatalog.SelfModifyInstructions),
            AsmScenario.FromFixture("selfmodifyrep", AsmFixtureCatalog.SelfModifyRep),
            AsmScenario.FromFixture("selfmodifyterminator", () => AsmFixtureCatalog.SelfModifyTerminator()
                .WithEngineAssertions(AsmScenarioEngineAssertions.SelfModifyTerminator)),
            AsmScenario.FromFixture("selfmodifyje", () => AsmFixtureCatalog.SelfModifyJe()
                .WithEngineAssertions(AsmScenarioEngineAssertions.SelfModifyJe)),
            AsmScenario.FromFixture("selfmodifycall", () => AsmFixtureCatalog.SelfModifyCall()
                .WithEngineAssertions(AsmScenarioEngineAssertions.SelfModifyCall)),
            // selfmodifycalltarget reproduces the Dune2 "unknown_3409_0025" failure: one CALL-target address
            // is self-modified between calls so several distinct instruction variants live at that one address.
            // The function partitioner promotes each variant into its own partition, all sharing the same entry
            // address. Before the fix this produced several C# methods with the identical name (CS0111) and
            // several DefineFunction registrations at the identical address (an UnrecoverableException when the
            // override is installed). Compiling the generated source and installing the override proves both
            // are resolved: unique method names and a single registration per address.
            AsmScenario.FromFixture("selfmodifycalltarget", AsmFixtureCatalog.SelfModifyCallTarget),
            // multimisalignedcall has a single shared CALL node whose callee discards its real return address
            // and returns to a different continuation on each run (an overlay/trampoline thunk). The returns
            // are stack-balanced: each ret consumes the call's own frame, so the call node accumulates
            // CallToRedirectedReturn successors. The continuations stay in the caller's method, and the
            // generated code runs them by dispatching to the actual landing address when
            // NearCallReturnedElsewhere reports a redirected return.
            AsmScenario.FromFixture("multimisalignedcall", AsmFixtureCatalog.MultiMisalignedCall),
            AsmScenario.FromFixture("redirectedreturn", AsmFixtureCatalog.RedirectedReturn),
            // call_returns_into_other_function lands past the operand byte too, but the landing is the entry
            // of another method: the calling method goes there when the call has returned.
            AsmScenario.FromFixture("call_returns_into_other_function", AsmFixtureCatalog.CallReturnsIntoOtherFunction),
            // call_next_instruction calls the address its return would go to, but never returns there: the edge
            // to that address is the call.
            AsmScenario.FromFixture("call_next_instruction", AsmFixtureCatalog.CallNextInstruction),
            AsmScenario.FromFixture("stalestackframes", AsmFixtureCatalog.StaleStackFrames),
            // The return_jump fixtures use a return as a jump to the instruction after a call that has already
            // returned. No call expects that return, so the target must be an entry of a generated method.
            AsmScenario.FromFixture("return_jump_same_function", AsmFixtureCatalog.ReturnJumpSameFunction).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.ReturnJumpSameFunction),
            AsmScenario.FromFixture("return_jump_other_function", AsmFixtureCatalog.ReturnJumpOtherFunction),
            AsmScenario.FromFixture("return_jump_shared_return", AsmFixtureCatalog.ReturnJumpSharedReturn),
            AsmScenario.FromFixture("return_jump_top_level", AsmFixtureCatalog.ReturnJumpTopLevel),
            AsmScenario.FromFixture("return_jump_interrupt32", AsmFixtureCatalog.ReturnJumpInterrupt32),
            AsmScenario.FromFixture("return_jump_in_recursion", AsmFixtureCatalog.ReturnJumpInRecursion),
            // stack_esp_high_bits proves the stack helpers write only the low 16 bits of ESP:
            // the mov esp write of the high half must survive push/pop and 16-bit and 32-bit
            // enter/leave pairs.
            AsmScenario.FromFixture("stack_esp_high_bits", AsmFixtureCatalog.StackEspHighBits).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.StackEspHighBits),
            // convention_conditional_flag_input proves a may-write does not kill demand: the
            // callee reads the caller's CF through shl's conditional write.
            AsmScenario.FromFixture("convention_conditional_flag_input", AsmFixtureCatalog.ConventionConditionalFlagInput).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.ConventionConditionalFlagInput),
            // convention_return_outputs proves a return exit reads the method's outputs and its
            // landings' inputs: dead flags and writes go, needed ones stay.
            AsmScenario.FromFixture("convention_return_outputs", AsmFixtureCatalog.ConventionReturnOutputs).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.ConventionReturnOutputs),
            // convention_landing_outputs proves an UnknownWay entry outputs what its returns'
            // resolved call-continuation landings read.
            AsmScenario.FromFixture("convention_landing_outputs", AsmFixtureCatalog.ConventionLandingOutputs),
            // convention_resolved_calls proves a resolved call takes the callee's convention as its
            // summary; a fault-reachable or redirected call keeps Unknown.
            AsmScenario.FromFixture("convention_resolved_calls", AsmFixtureCatalog.ConventionResolvedCalls).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.ConventionResolvedCalls),
            AsmScenario.FromFixture("pushcs_callnear_retfar", AsmFixtureCatalog.PushCsCallNearRetFar),
            AsmScenario.FromFixture("externalint", AsmFixtureCatalog.ExternalInt)
                .WithTimingDependentState("the oracle counts a timer tick interrupt arriving while the program waits, so the IRQ0 landing point is timing-dependent"),
            AsmScenario.FromFixture("stipending", AsmFixtureCatalog.StiPending),
            // irqpending starts with IRQ 0 and IRQ 1 pending and enables interrupts for one boundary:
            // the second IRQ is taken right after the handler of the first one returns.
            AsmScenario.FromFixture("irqpending", AsmFixtureCatalog.IrqPending),
            // tickwait calls a function that spins on a tick counter until the IRQ 0 handler increments it.
            AsmScenario.FromFixture("tickwait", AsmFixtureCatalog.TickWait)
                .WithUncomparedRam(0x00FC, 2,
                    "the IRQ 0 delivery pushes the interrupted wait loop's FLAGS here; generated code does not compute status flags nothing reads, and the oracle checks the tick counter and the return flag"),
            // hlt runs with the real-hardware HLT (HLT with interrupts enabled waits for the timer tick
            // instead of ending the run): the discovered listing spans both HLTs, the generated code
            // waits for the IRQ0 handler at the first HLT and stores the handler's DX past it, and the
            // second HLT (interrupts disabled) ends the run.
            AsmScenario.FromFixture("hlt", AsmFixtureCatalog.HltWaitsForHardwareInterrupt),
            AsmScenario.FromFixture("ioports", AsmFixtureCatalog.IoPorts),
            AsmScenario.FromFixture("device_operations", AsmFixtureCatalog.DeviceOperations),
            AsmScenario.FromFixture("interior_entry", AsmFixtureCatalog.InteriorEntry)
                .WithTimingDependentState("the fixture's purpose is an IRQ delivered at varying interior entry points, which is timing-dependent"),
            AsmScenario.FromFixture("interrupt_handler_changes_register", AsmFixtureCatalog.InterruptHandlerChangesRegister).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.InterruptHandlerChangesRegister)
                .WithTimingDependentState("the oracle counts a timer tick interrupt arriving while the program waits, so the IRQ0 landing stack frame is timing-dependent"),
            AsmScenario.FromFixture("interrupt_handler_chain_preserves_ax", AsmFixtureCatalog.InterruptHandlerChainPreservesAx).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.InterruptHandlerChainPreservesAx)
                .WithTimingDependentState("the oracle counts timer tick interrupts arriving while the program waits, so the IRQ0 landing stack frame is timing-dependent"),
            // mouse_irq12 posts a move before the run so IRQ 12 is delivered while the program
            // waits; with no user routine registered the driver's before/after callbacks take their
            // no-routine contracts, and the delivery reaches vector 0x74. The oracle reads the frame
            // the delivery pushes at the top of the program stack: CS:IP and FLAGS stay there after
            // the handler returns, so the RAM image alone proves the IRQ arrived.
            AsmScenario.FromFixture("mouse_irq12", () => {
                AsmFixture fixture = AsmFixtureCatalog.MouseIrq12NoRoutine();
                return new AsmFixture(fixture.Settings, fixture.ExpectedMemory, result => {
                    fixture.AssertResult(result);
                    result.Memory.UInt16[0x20FFA].Should().Be(0x0029,
                        "the IRQ 12 delivery pushes the IP of the loop that follows sti; mov cx");
                    result.Memory.UInt16[0x20FFC].Should().Be(0xF000,
                        "the IRQ 12 delivery pushes CS on the program stack");
                    (result.Memory.UInt16[0x20FFE] & 0x0200).Should().NotBe(0,
                        "the IRQ 12 delivery pushes FLAGS with the interrupt flag set");
                });
            }).WithUncomparedRam(0x20FFE, 2,
                "the IRQ 12 delivery pushes the interrupted code's FLAGS here; generated code does not compute status flags, and the oracle checks the frame each run pushed"),
            // The registered variant registers the routine through INT 33h AX=000Ch before the wait
            // loop; the discovery snapshot keeps both callback contracts Unknown then, and the
            // routine's 0xCAFE store is the oracle.
            AsmScenario.FromFixture("mouse_irq12.registered", AsmFixtureCatalog.MouseIrq12RegisteredRoutine).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.MouseIrq12Registered),
            // cc_irq_delivered_flags installs the program's own int 74h handler before the wait
            // loop; the handler observes the delivered FLAGS image, so the event check must keep
            // the interrupted code's flag work live.
            AsmScenario.FromFixture("cc_irq_delivered_flags", AsmFixtureCatalog.IrqDeliveredFlags),
            AsmScenario.FromFixture("cc_irq_delivered_flags.branch", AsmFixtureCatalog.IrqDeliveredFlagsBranch)
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcIrqDeliveredFlagsBranch)
                .WithUncomparedRam(0x20FFE, 2,
                    "the IRQ 12 delivery pushes the interrupted code's FLAGS here; generated code does not compute status flags no handler reads from the image, and the oracle checks what the handler observed"),
            AsmScenario.FromFixture("cc_irq_delivered_flags.patch", AsmFixtureCatalog.IrqDeliveredFlagsPatch),
            // The hlt variant does sti right before the wait hlt: the sti emits no check of its
            // own (a fallthrough hlt checks events in its wait loop), so generated code delivers
            // while halted with the return address after the hlt, like the interpreter's shadow.
            // The oracle counts the deliveries.
            AsmScenario.FromFixture("cc_irq_delivered_flags.hlt", AsmFixtureCatalog.IrqDeliveredFlagsHlt)
                .WithUncomparedRam(0x20FFE, 2,
                    "the IRQ 12 delivery pushes the interrupted code's FLAGS here; generated code does not compute status flags nothing reads, and the handler only counts deliveries"),
            // cc_irq_shadow: the IRQ 12 posted before the run is pending at an sti. No event check may
            // run inside the interrupt shadow of sti, mov ss or pop ss; the handler records SS, SP and the pushed
            // IP, and the program stores the values the interpreter gives next to them.
            AsmScenario.FromFixture("cc_irq_shadow", AsmFixtureCatalog.IrqShadowSsLoad)
                .WithUncomparedRam(0x287FE, 2,
                    "the IRQ 12 delivery pushes the interrupted code's FLAGS here; generated code does not compute status flags nothing reads, and the handler reads only the pushed IP"),
            AsmScenario.FromFixture("cc_irq_shadow.ss_loop", AsmFixtureCatalog.IrqShadowSsLoop)
                .WithUncomparedRam(0x287FE, 2,
                    "the IRQ 12 delivery pushes the interrupted code's FLAGS here; generated code does not compute status flags nothing reads, and the handler reads only the pushed IP"),
            AsmScenario.FromFixture("cc_irq_shadow.sti_loop", AsmFixtureCatalog.IrqShadowStiLoop)
                .WithUncomparedRam(0x20FFE, 2,
                    "the IRQ 12 delivery pushes the interrupted code's FLAGS here; generated code does not compute status flags nothing reads, and the handler reads only the pushed IP"),
            AsmScenario.FromFixture("cc_irq_shadow.pop_ss", AsmFixtureCatalog.IrqShadowPopSs)
                .WithUncomparedRam(0x287FE, 2,
                    "the IRQ 12 delivery pushes the interrupted code's FLAGS here; generated code does not compute status flags nothing reads, and the handler reads only the pushed IP"),
            // The shadow of mov ss ends inside the loop's block.
            AsmScenario.FromFixture("cc_irq_shadow.ss_block", AsmFixtureCatalog.IrqShadowSsBlock)
                .WithUncomparedRam(0x287FE, 2,
                    "the IRQ 12 delivery pushes the interrupted code's FLAGS here; generated code does not compute status flags nothing reads, and the handler reads only the pushed IP"),
            // The loops of InterruptShadowIntegrationTests, with IRQ 12 masked.
            AsmScenario.FromFixture("cc_irq_shadow.modified", AsmFixtureCatalog.IrqShadowModified),
            AsmScenario.FromFixture("cc_irq_shadow.redirect", AsmFixtureCatalog.IrqShadowRedirect),
            AsmScenario.FromFixture("divfaultloop", () => AsmFixtureCatalog.DivFaultLoop()
                .WithEngineAssertions(AsmScenarioEngineAssertions.DivFaultLoop)),
            AsmScenario.FromFixture("flagconditions", () => AsmFixtureCatalog.ScratchFixture(
                    "flagconditions", ConditionResults.FlagConditions())
                .WithSettings(settings => settings with { EnableSpeculativeCfgExploration = false })),
            AsmScenario.FromFixture("linearsamesegmenteddifferent", AsmFixtureCatalog.LinearSameSegmentedDifferent),
            // The oracle checks the value the program writes: mov [si], ax stores AX at DS:SI.
            // (The generated Hlt() helper exits via HaltRequestedException, so CpuState.IsRunning is not
            // the relevant invariant there, unlike the emulated-mode CPU HLT path the engine assertions check.)
            AsmScenario.FromFixture("sticli", () => AsmFixtureCatalog.StiCli()
                .WithEngineAssertions(AsmScenarioEngineAssertions.StiCli)),
            AsmScenario.FromFixture("ownerlesscallcycle", () => AsmFixtureCatalog.OwnerlessCallCycle()
                .WithEngineAssertions(AsmScenarioEngineAssertions.OwnerlessCallCycle)),
            // sameretloop's function returns to its own entry address on every iteration, so the dispatcher
            // must recognize each unchanged-CS:IP return as a control transfer and dispatch the override
            // again; the fallback guard rejects any iteration the interpreter would run instead.
            AsmScenario.FromFixture("sameretloop", () => AsmFixtureCatalog.SameretLoop()
                .WithEngineAssertions(AsmScenarioEngineAssertions.SameretLoop)),
            AsmScenario.FromFixture("intchain", () => AsmFixtureCatalog.IntChain()
                .WithEngineAssertions(AsmScenarioEngineAssertions.IntChain)),
            // Test 386 but not protected mode. test386.asm was assembled with 'make' which invokes
            // NASM; the environment was GNU/Linux Ubuntu 24.04.1, and make and NASM were installed
            // from the software repositories with apt package manager. The assembled binary must be
            // installed at physical address 0xf0000 and aliased at physical address 0xffff0000. The
            // jump at resetVector should align with the CPU reset address 0xfffffff0, which will
            // transfer control to f000:0045. All memory accesses remain within the first 1MB.
            AsmScenario.FromFixture("test386", AsmFixtureCatalog.Test386),
            // jump1 contains conditional jumps that were always taken during discovery (e.g. `clc; ja j01`),
            // so their fallthrough (next-in-memory) edge was never observed. With speculation off, each such
            // jump must lower to an `if` that guards the unobserved fallthrough with FailAsUntested, not
            // silently collapse to an unconditional transfer to the taken target. The guarded `if` with
            // FailAsUntested is visible in the `jump1` golden (no suffix); the run checks the `jump1`
            // memory expectations.
            AsmScenario.FromFixture("jump1", AsmFixtureCatalog.Jump1WithoutSpeculation).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.Jump1NoSpec),
            AsmScenario.FromFixture("speculative_branch", () => AsmFixtureCatalog.SpeculativeBranch(SpeculativeArm.Observed)),
            AsmScenario.FromFixture("speculative_branch", () => AsmFixtureCatalog.SpeculativeBranch(SpeculativeArm.Unobserved)),
            AsmScenario.FromFixture("speculative_branch", AsmFixtureCatalog.SpeculativeBranchWithoutSpeculation),
            AsmScenario.FromFixture("speculative_run_same_offset", () => AsmFixtureCatalog.SpeculativeRunSameOffset(SpeculativeArm.Observed)),
            AsmScenario.FromFixture("speculative_run_same_offset", () => AsmFixtureCatalog.SpeculativeRunSameOffset(SpeculativeArm.Unobserved)),
            AsmScenario.FromFixture("speculative_run_same_offset", () => AsmFixtureCatalog.SpeculativeRunSameOffset(SpeculativeArm.Observed)
                .WithGenerationPolicy(AsmExactPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.SpeculativeRunAsmExact),
            AsmScenario.FromFixture("speculative_closure", () => AsmFixtureCatalog.SpeculativeClosure(SpeculativeArm.Observed)),
            AsmScenario.FromFixture("speculative_closure", () => AsmFixtureCatalog.SpeculativeClosure(SpeculativeArm.Unobserved)),
            AsmScenario.FromFixture("speculative_convergence", () => AsmFixtureCatalog.SpeculativeConvergence(SpeculativeArm.Observed)),
            AsmScenario.FromFixture("speculative_convergence", () => AsmFixtureCatalog.SpeculativeConvergence(SpeculativeArm.Unobserved)),
            AsmScenario.FromFixture("speculative_mixed_block", () => AsmFixtureCatalog.SpeculativeMixedBlock(SpeculativeArm.Observed)),
            AsmScenario.FromFixture("speculative_mixed_block", () => AsmFixtureCatalog.SpeculativeMixedBlock(SpeculativeArm.Unobserved)),
            AsmScenario.FromFixture("speculative_call_entry", AsmFixtureCatalog.SpeculativeCallEntry).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.SpeculativeCallEntry),
            // No Unobserved variants: invalid_opcode, zero_memory and transfer_into_data execute data or
            // invalid opcodes on the unobserved arm; the smc guards patch the next instruction into an
            // undefined opcode; a20_smc_guard stays valid but writes no result bytes beyond its setup.
            AsmScenario.FromFixture("speculative_invalid_opcode", AsmFixtureCatalog.SpeculativeInvalidOpcode).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.SpeculativeInvalidOpcode),
            AsmScenario.FromFixture("speculative_zero_memory", AsmFixtureCatalog.SpeculativeZeroMemory).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.SpeculativeZeroMemory),
            // Each never-taken arm ends in a direct jump or call whose target holds invalid opcodes, so the
            // transfer has no successor in the CFG. The generator must fail that transfer as untested at run
            // time instead of throwing while it generates the whole program.
            AsmScenario.FromFixture("speculative_transfer_into_data", AsmFixtureCatalog.SpeculativeTransferIntoData).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.SpeculativeTransferIntoData),
            AsmScenario.FromFixture("speculative_smc_guard", AsmFixtureCatalog.SpeculativeSmcGuard),
            AsmScenario.FromFixture("speculative_smc_lowram", AsmFixtureCatalog.SpeculativeSmcLowRam),
            AsmScenario.FromFixture("speculative_discard", AsmFixtureCatalog.SpeculativeDiscard),
            AsmScenario.FromFixture("speculative_discard", AsmFixtureCatalog.SpeculativeDiscardUnobserved),
            AsmScenario.FromFixture("speculative_a20_smc_guard", AsmFixtureCatalog.SpeculativeA20SmcGuard),
            AsmScenario.FromFixture("callstackunwind",
                () => AsmFixtureCatalog.CallStackUnwind(SpeculativeArm.Observed)),
            AsmScenario.FromFixture("callstackunwind",
                () => AsmFixtureCatalog.CallStackUnwind(SpeculativeArm.Unobserved)),
            PartitionScenario("partition_jump_into_function_middle", AsmScenarioEngineAssertions.PartitionJumpIntoFunctionMiddle).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.PartitionJumpIntoFunctionMiddle),
            AsmScenario.FromFixture("partition_shared_tail", () => AsmFixtureCatalog.Partition("partition_shared_tail")
                .WithEngineAssertions(AsmScenarioEngineAssertions.PartitionSharedTail)),
            PartitionScenario("partition_multi_entry_dominated_shared", AsmScenarioEngineAssertions.PartitionMultiEntryDominatedShared),
            PartitionScenario("partition_multi_entry_irreducible_shared", AsmScenarioEngineAssertions.PartitionMultiEntryIrreducibleShared),
            // Two entries of one method at the same offset in two segments: the load offset of the second entry
            // equals the offset of the primary one, which is entered with load offset 0.
            AsmScenario.FromFixture("partition_multi_entry_same_offset", AsmFixtureCatalog.PartitionMultiEntrySameOffset),
            // The shared region's two exits are each reached from both entries and do not reach each other, so
            // the blocks no single entry dominates form two unconnected regions. Partitioning must keep both.
            PartitionScenario("partition_multi_entry_disconnected_shared", AsmScenarioEngineAssertions.PartitionMultiEntryDisconnectedShared),
            PartitionScenario("partition_cross_function_loop", AsmScenarioEngineAssertions.PartitionCrossFunctionLoop),
            PartitionScenario("partition_mixed_activation_cycle", AsmScenarioEngineAssertions.PartitionMixedActivationCycle),
            AsmScenario.FromFixture("partition_indirect_call_jump", () => AsmFixtureCatalog.Partition("partition_indirect_call_jump")
                .WithEngineAssertions(AsmScenarioEngineAssertions.PartitionIndirectCallJump)),
            PartitionScenario("partition_jump_table", AsmScenarioEngineAssertions.PartitionJumpTable),
            PartitionScenario("partition_untested_indirect", AsmScenarioEngineAssertions.PartitionUntestedIndirect),
            PartitionScenario("partition_jump_table_mixed", AsmScenarioEngineAssertions.PartitionJumpTableMixed),
            AsmScenario.FromFixture("partition_far_dispatch", () => AsmFixtureCatalog.Partition("partition_far_dispatch").WithEngineAssertions(AsmScenarioEngineAssertions.PartitionFarDispatch)),
            AsmScenario.FromFixture("partition_shared_return_landings", () => AsmFixtureCatalog.Partition("partition_shared_return_landings")
                .WithEngineAssertions(AsmScenarioEngineAssertions.PartitionSharedReturnLandings)),
            PartitionScenario("partition_far_call_chain", AsmScenarioEngineAssertions.PartitionFarCallChain),
            PartitionScenario("partition_far_jump_segment_change", AsmScenarioEngineAssertions.PartitionFarJumpSegmentChange),
            PartitionScenario("partition_sign_conditions", AsmScenarioEngineAssertions.PartitionSignConditions),
            PartitionScenario("partition_untested_far_indirect", AsmScenarioEngineAssertions.PartitionUntestedFarIndirect),
            PartitionScenario("partition_untaken_cpuid", AsmScenarioEngineAssertions.PartitionUntakenCpuid),
            PartitionScenario("partition_signed_min_compare", AsmScenarioEngineAssertions.PartitionSignedMinCompare),
            PartitionScenario("partition_back_edge_fallthrough", AsmScenarioEngineAssertions.PartitionBackEdgeFallthrough),
            PartitionScenario("partition_jump_to_next", AsmScenarioEngineAssertions.PartitionJumpToNext),
            PartitionScenario("partition_two_fault_handlers", AsmScenarioEngineAssertions.PartitionTwoFaultHandlers).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.PartitionTwoFaultHandlers),
            PartitionScenario("cc_copy_in_observers"),
            PartitionScenario("cc_recursive_summary"),
            PartitionScenario("cc_nested_calls").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcNestedCalls),
            PartitionScenario("cc_register_leaf"),
            PartitionScenario("cc_dispatch_targets").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcDispatchTargets),
            PartitionScenario("cc_call_32bit").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcCall32Bit),
            PartitionScenario("cc_stack_frames").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcStackFrames),
            PartitionScenario("cc_mov_sp_bp_epilogue"),
            PartitionScenario("cc_frame_web_typed_return"),
            PartitionScenario("cc_push_sp_arguments"),
            PartitionScenario("cc_argument_mutation_between_reads"),
            PartitionScenario("cc_stack_argument_push_memory_alias"),
            PartitionScenario("cc_stack_argument_loop_write"),
            PartitionScenario("cc_stack_argument_interrupt_write"),
            PartitionScenario("cc_stack_argument_timer_write"),
            AsmScenario.FromFixture("cc_stack_frames",
                () => AsmFixtureCatalog.Partition("cc_stack_frames")
                    .WithGenerationPolicy(RelaxedStackPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcStackFramesStk),
            PartitionScenario("cc_stack_frames_read_after_pop"),
            AsmScenario.FromFixture("cc_stack_frames_read_after_pop",
                () => AsmFixtureCatalog.Partition("cc_stack_frames_read_after_pop")
                    .WithGenerationPolicy(RelaxedStackPolicy)),
            PartitionScenario("cc_saved_registers").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcSavedRegisters),
            AsmScenario.FromFixture("cc_saved_registers",
                () => AsmFixtureCatalog.Partition("cc_saved_registers")
                    .WithGenerationPolicy(RelaxedSavedSlotsPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcSavedRegistersSav),
            PartitionScenario("cc_saved_registers_xchg_escape"),
            AsmScenario.FromFixture("cc_saved_registers_xchg_escape",
                () => AsmFixtureCatalog.Partition("cc_saved_registers_xchg_escape")
                    .WithGenerationPolicy(RelaxedSavedSlotsPolicy)),
            PartitionScenario("cc_call_shapes").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcCallShapes),
            PartitionScenario("cc_calls_keep_stack_offset").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcCallsKeepStackOffset),
            AsmScenario.FromFixture("cc_calls_keep_stack_offset",
                () => AsmFixtureCatalog.Partition("cc_calls_keep_stack_offset")
                    .WithGenerationPolicy(RelaxedStackPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcCallsKeepStackOffsetStk),
            PartitionScenario("cc_stack_offset_joins"),
            PartitionScenario("cc_tail_call_refinement"),
            PartitionScenario("cc_untyped_call_passthrough").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.CcUntypedCallPassthrough),
            PartitionScenario("dataflow_stack_save_restore").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataflowStackSaveRestore),
            PartitionScenario("dataflow_flag_definitions"),
            PartitionScenario("dataflow_partial_registers"),
            PartitionScenario("dataflow_constant_folding"),
            PartitionScenario("dataflow_double_precision").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataflowDoublePrecision),
            AsmScenario.FromFixture("dataflow_double_precision",
                AsmFixtureCatalog.DataflowDoublePrecision386),
            PartitionScenario("dataflow_idioms"),
            PartitionScenario("alu_dead_flags").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.AluDeadFlags),
            PartitionScenario("dataflow_shift_chains"),
            PartitionScenario("dataflow_expression_propagation"),
            PartitionScenario("dataflow_forwarded_register_read").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataflowForwardedRegisterRead),
            PartitionScenario("dataflow_interrupt_boundaries"),
            PartitionScenario("dataflow_rewrite_traps"),
            PartitionScenario("dataflow_alias_traps"),
            PartitionScenario("dataflow_alias_traps_286"),
            PartitionScenario("dataflow_io_barrier"),
            PartitionScenario("dataflow_device_order").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataflowDeviceOrder),
            AsmScenario.FromFixture("dataflow_device_order",
                () => AsmFixtureCatalog.Partition("dataflow_device_order")
                    .WithGenerationPolicy(RelaxedRamPolicy)),
            PartitionScenario("dataflow_ram_policy").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataflowRamPolicy),
            AsmScenario.FromFixture("dataflow_ram_policy",
                () => AsmFixtureCatalog.Partition("dataflow_ram_policy")
                    .WithGenerationPolicy(RelaxedRamPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataflowRamPolicyRam),
            PartitionScenario("dataflow_stack_vram").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataflowStackVram),
            PartitionScenario("dataflow_overwritten_stores").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataflowOverwrittenStores),
            PartitionScenario("dataflow_compiler_idioms").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataflowCompilerIdioms),
            PartitionScenario("dataflow_arithmetic_idioms"),
            PartitionScenario("dataflow_joined_memory"),
            AsmScenario.FromFixture("dataflow_joined_memory",
                AsmFixtureCatalog.DataflowJoinedMemory286),
            AsmScenario.FromFixture("dataflow_joined_memory",
                () => AsmFixtureCatalog.Partition("dataflow_joined_memory")
                    .WithGenerationPolicy(RelaxedSegmentPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataflowJoinedMemorySeg),
            PartitionScenario("dataflow_wide_conditions"),
            PartitionScenario("dataflow_wide_operations"),
            PartitionScenario("dataflow_legality_traps").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataflowLegalityTraps),
            PartitionScenario("data_globals"),
            PartitionScenario("data_segment_values").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataSegmentValues)
                .WithTimingDependentState("the program installs an IRQ0 handler and its asynchronous landing point is timing-dependent"),
            PartitionScenario("data_tables"),
            AsmScenario.FromFixture("data_tables", () => AsmFixtureCatalog.Partition("data_tables")
                .WithGenerationPolicy(AsmExactPolicy))
                .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataTablesAsmExact),
            // The data_strings fixture's check lines keep the 09h comment on its generic InterruptCall
            // (real dispatch: printing can terminate the program), retain the 40h write comment next to
            // its named call, and call the open service by name with the snapshot's literal as the
            // checked expected value.
            PartitionScenario("data_strings").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataStrings),
            PartitionScenario("data_segments"),
            PartitionScenario("data_jump_tables").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DataJumpTables),
            PartitionScenario("interrupt_handler_partial_inputs")
                .WithUncomparedRam(0x20FFA, 2,
                    "the IRQ 0 frame's pushed return IP: on a back edge the generated loop header checks events after its first instruction, one instruction later than the interpreter delivers, so the frame returns to the next instruction"),
            PartitionScenario("interrupt_call_pushed_flags").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.InterruptCallPushedFlags),
            AsmScenario.FromFixture("int9_keeps_interrupted_flags",
                    AsmFixtureCatalog.Int9KeepsInterruptedFlags)
                .WithTimingDependentState("the IRQ1 frame lands at a run-dependent instruction boundary, so the stale pushed frame bytes differ between modes"),
            AsmScenario.FromFixture("input_timer_keys", AsmFixtureCatalog.InputTimerKeysReleaseAll)
                .WithTimingDependentState("the injected-key and timer interrupts land at run-dependent instruction boundaries between modes, so the stale frame bytes left on the stack differ"),
            new AsmScenario("input_timer_keys",
                scope => AsmFixtureCatalog.InputTimerKeysRecord(scope),
                ["cpuTests/input_timer_keys.recording.jsonl"])
                .WithTimingDependentState("the injected-key and timer interrupts land at run-dependent instruction boundaries between modes, so the stale frame bytes left on the stack differ"),
            new AsmScenario("input_timer_keys",
                scope => AsmFixtureCatalog.InputTimerKeysReplay(scope, "replay-cycle", 100000, ReplayInputKey.Cycle,
                    [0x1E, 0x06, 0x30, 0x36, 0x2E, 0x7C, 0x7C, 0x01], verifyRecordingFile: true),
                ["cpuTests/input_timer_keys.recording.jsonl"])
                .WithTimingDependentState("the replayed key and timer interrupts land at run-dependent instruction boundaries between modes, so the stale frame bytes left on the stack differ"),
            new AsmScenario("input_timer_keys",
                scope => AsmFixtureCatalog.InputTimerKeysReplay(scope, "replay-time-50000", 50000, ReplayInputKey.Time,
                    [0x1E, 0x06, 0x30, 0x36, 0x2E, 0x7C, 0x7C, 0x01]),
                ["cpuTests/input_timer_keys.recording.jsonl"])
                .WithTimingDependentState("the replayed key and timer interrupts land at run-dependent instruction boundaries between modes, so the stale frame bytes left on the stack differ"),
            new AsmScenario("input_timer_keys",
                scope => AsmFixtureCatalog.InputTimerKeysReplay(scope, "replay-cycle-50000", 50000, ReplayInputKey.Cycle,
                    [0x1E, 0x0D, 0x30, 0x6C, 0x2E, 0xF8, 0xF8, 0x02]),
                ["cpuTests/input_timer_keys.recording.jsonl"])
                .WithTimingDependentState("the replayed key and timer interrupts land at run-dependent instruction boundaries between modes, so the stale frame bytes left on the stack differ"),
            PartitionScenario("data_global_offset_fault"),
            PartitionScenario("data_jump_tables_segments"),
            AsmScenario.FromFixture("data_jump_tables", AsmFixtureCatalog.DataJumpTablesPatched),
            PartitionScenario("register_locals"),
            PartitionScenario("register_locals_across")
                .WithTimingDependentState("the program installs an IRQ0 handler to fire mid-call, so its landing point is timing-dependent"),
            PartitionScenario("save_restore_pairs").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.SaveRestorePairs),
            PartitionScenario("if_conversion"),
            PartitionScenario("int_service_calls").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.IntServiceCalls),
            PartitionScenario("interrupt_contract_unseen_handler"),
            PartitionScenario("interrupt_contract_unseen_1c_handler").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.InterruptContractUnseen1cHandler),
            PartitionScenario("instruction_coverage_386"),
            // partition_mutual_recursion_unwind has two call-target partitions that jump to each other in a
            // strongly connected component, lowered as CyclicCrossPartitionFlow (JumpDispatcher.Jump +
            // RequiredJumpAsmReturn). The first call bounces a -> b -> a, re-entering function_a while it is
            // still on the jump stack: the mutual-recursion unwind where JumpAsmReturn is read while still null.
            // This crashed with InvalidOperationException before RequiredJumpAsmReturn returned a no-op there.
            AsmScenario.FromFixture("partition_mutual_recursion_unwind", AsmFixtureCatalog.PartitionMutualRecursionUnwind),
            // Ignores guest byte-string and word writes to ROM in every execution mode.
            AsmScenario.FromFixture("romwrite", AsmFixtureCatalog.RomWrite),
            AsmScenario.FromFixture("flashback_mode13", () => AsmFixtureCatalog.FlashbackVideo(false)),
            AsmScenario.FromFixture("flashback_video", () => AsmFixtureCatalog.FlashbackVideo(true))
        ];
        return scenarios;
    }

    private static AsmScenario PartitionScenario(string binName) {
        return AsmScenario.FromFixture(binName, () => AsmFixtureCatalog.Partition(binName));
    }

    private static AsmScenario PartitionScenario(string binName, Action<AsmRunScope, Machine> engineAssertions) {
        return AsmScenario.FromFixture(binName,
            () => AsmFixtureCatalog.Partition(binName).WithEngineAssertions(engineAssertions));
    }

    /// <summary>The unknown-memory-is-RAM relaxation, the one named relaxation this catalogue runs beside
    /// strict mode on the scenarios listed above.</summary>
    private static readonly GenerationPolicy RelaxedRamPolicy =
        new(GenerationRelaxation.UnknownMemoryIsRam);

    /// <summary>The accesses-stay-in-segment relaxation: an indexed access with an unproved
    /// range is assumed not to wrap the segment end.</summary>
    private static readonly GenerationPolicy RelaxedSegmentPolicy =
        new(GenerationRelaxation.AccessesStayInSegment);

    /// <summary>The abandoned-stack-slots relaxation: a private typed stack argument's bytes are
    /// assumed unobserved after the call, so the site reserves their space without writing
    /// them.</summary>
    private static readonly GenerationPolicy RelaxedStackPolicy =
        new(GenerationRelaxation.AbandonedStackSlotsUnobserved);

    /// <summary>The saved-slots relaxation: a slot a save push of a register wrote is assumed
    /// written only by its pop, so the slot survives call and service boundaries when the method
    /// lets no stack address escape.</summary>
    private static readonly GenerationPolicy RelaxedSavedSlotsPolicy =
        new(GenerationRelaxation.SavedSlotsWrittenOnlyByPops);

    /// <summary>The AsmExact level: every instruction prints from its own lift.</summary>
    private static readonly GenerationPolicy AsmExactPolicy =
        new(GenerationRelaxation.None, AsmFidelity.Exact);
}
