namespace Spice86.Tests.AsmFixtures;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.OperatingSystem.Structures;
using Spice86.Core.Emulator.VM;
using Spice86.Shared.Emulator.Keyboard;
using Spice86.Shared.Emulator.Storage.CdRom;
using Spice86.Shared.Utils;
using Spice86.Tests.Dos.FileSystem;
using Spice86.Tests.Utility;
using Spice86.ViewModels.Services;

using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// Scenarios of the DOS INT 21h integration programs under Resources/DosInt21Tests. Every scenario copies
/// its program as TEST.COM into a fresh per-run working directory mounted as C:, so the discovery run and
/// the generated execution start from identical host files, disk images, redirected input and keyboard
/// events, and a program that creates or modifies host files never pollutes another run. The stable
/// identity of a scenario is its resource name, never the shared TEST.COM file name, so two different
/// programs copied to TEST.COM never share a golden key. Every program reports through the shared test
/// result ports 0x999 and 0x998, and the oracle keeps the original success/failure and detail-byte
/// checks in both execution modes.
/// </summary>
internal static class Int21ScenarioCatalog {
    private const string ResourceSubDirectory = "DosInt21Tests";
    private const string TestProgramFileName = "TEST.COM";
    private const string TestPortResultsObservation = "testPortResults";
    private const byte TestPortSuccess = 0x00;
    private const byte TestPortFailure = 0xFF;
    private const long MaxCycles = 100000L;
    private const long KeyboardTestInstructionsPerSecond = 1000;
    private const long KeyInjectionCycleCount = 50;
    private const int CtrlPrintScreenTranslation = 0x10;

    private static readonly byte[] DeviceStatusReportResponse = {
        0x1B, (byte)'[', (byte)'5', (byte)';', (byte)'1', (byte)'0', (byte)'R', 0x0D
    };

    private static readonly byte[] BufferedStdinHelloCr = { 0x48, 0x65, 0x6C, 0x6C, 0x6F, 0x0D };

    private static readonly Action<TestIoPortHandler> NoDetailAssertions = _ => { };

    /// <summary>Every INT 21h scenario, in the order of the resources they execute.</summary>
    public static IReadOnlyList<AsmScenario> Scenarios => [
        Simple("dbcs_lead_byte_table_al0.com").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.DbcsLeadByteTableAl0),
        Simple("dbcs_lead_byte_table_invalid_al.com"),
        Simple("cds_initialized_known_location.com"),
        Simple("dbcs_table_private_area.com"),
        Simple("psp_parent_command_com.com"),
        Simple("environment_block_not_corrupted.com").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.EnvironmentBlockNotCorrupted),
        Simple("environment_block_contains_program_path.com").WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.EnvironmentBlockContainsProgramPath),
        Simple("child_return_code_initial.com"),
        Simple("child_return_code_subsequent_zero.com"),
        // The program writes success before int 20h, so a returning INT 20h would still pass:
        // the engine assertion proves termination instead, through the instructions after int 20h
        // never executing.
        Simple("int20_terminates.com").WithOracle(fixture => fixture
            .WithEngineAssertions(AsmScenarioEngineAssertions.Int20Terminates)),
        Simple("create_new_psp_valid_copy.com"),
        Simple("create_child_psp_valid.com"),
        Simple("program_arguments_access_argv.com"),
        Simple("program_arguments_print_argv0.com")
            .WithOracle(fixture => new AsmFixture(fixture.Settings, fixture.ExpectedMemory, result => {
                fixture.AssertResult(result);
                result.Observations.Get<ConsoleOutputRecorder>(AsmRunScope.ConsoleOutputObservation)
                    .Text.Should().Be("C",
                        "the harness runs the program as C:\\TEST.COM, so argv[0] starts with 'C' and AH=02h prints it");
            }))
            .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.ProgramArgumentsPrintArgv0),
        StandardFileHandlesInherited(),
        Simple("select_default_drive.com"),
        Simple("allocation_info_default_drive.com"),
        Simple("commit_file_buffers.com"),
        CdRomImageRead(),
        FloppyImageRead(),
        SignedSeekOffset(),
        Simple("create_directory_empty_path.com"),
        Simple("seek_console_device.com"),
        Simple("seek_device_per_open.com"),
        WriteReadOnlyHandle(),
        Simple("set_handle_count_updates_psp.com"),
        ReadOnlyFileAttributes(),
        SetFileAttributesRoundTrip(),
        Simple("control_break_roundtrip.com"),
        SwitchCharacterGetSet(),
        StdinStatusDetectsCtrlC(),
        StdinStatusDetectsCtrlBreak(),
        SingleStdinRead("stdin_read_ah07.com"),
        SingleStdinRead("stdin_read_ah08.com"),
        SingleStdinRead("stdin_read_ah01.com"),
        BufferedStdinRead(),
        KeyboardReassignmentReset(),
        FlushInputClearsStuffahead(),
        Simple("flush_input_al00_returns.com"),
        FlushInputThenReadWithEcho(),
        FlushInputThenWaitForKey(),
        DeviceStatusReportCursorPosition(),
        FindFirstWildcard(),
        FindFirstShortFilename(),
        Umb("umb_chain_link.com"),
        ProgramScenario("umb_ems_size", "umb_ems_size.com", new Int21RunSetup {
            EnableXms = true,
            EnableEms = true
        }, NoDetailAssertions),
        ProgramScenario("umb_disabled", "umb_disabled.com", new Int21RunSetup {
            EnableXms = true,
            EnableUmb = false
        }, NoDetailAssertions),
        Umb("umb_alloc_strategy.com"),
        WithHandleTestFiles("file_handles_are_lowest_free_jft_slot.com"),
        WithHandleTestFiles("child_psp_inherits_jft_slots.com"),
        ProgramScenario("crack_close_handle8_hook", "crack_close_handle8_hook.com",
            new Int21RunSetup {
                CreateHostFiles = CreateHandleTestFiles
            }, testHandler => testHandler.Details.Should().Equal((byte)19)),
        ProgramScenario("child_exec_terminate_releases_handles", "child_exec_terminate_releases_handles.com",
            new Int21RunSetup {
                CreateHostFiles = directory => {
                    CreateHandleTestFiles(directory);
                    CopyResourceFile("child_opens_files_without_closing.com", directory, "CHILD.COM");
                },
                AdditionalResourceDependencies = [
                    $"{ResourceSubDirectory}/child_opens_files_without_closing.com"
                ]
            }, NoDetailAssertions).WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.ChildExecTerminateReleasesHandles),
        Simple("terminate_after_create_child_psp_restores_parent_stack.com"),
        GetTrueName(),
        PspSwitchFrameReuse(),
        ExecCtrlCChildFrame(),
        ExecCtrlCResumeIsFunction(),
        ExecNestedTerminate(),
        CallerManagedChildDoesNotConsumeExecSnapshot(),
        DosEntryHookFunction(),
        WithHandleTestFiles("set_handle_count_relocates_jft.com"),
        ProgramScenario("bios_disk_parameters_hdd", "bios_disk_parameters.com",
            new Int21RunSetup { ExeArgs = "h" }, NoDetailAssertions),
        ProgramScenario("bios_disk_parameters_floppy", "bios_disk_parameters.com",
            new Int21RunSetup {
                ExeArgs = "f",
                CreateHostFiles = CreateFloppyImageFile,
                FloppyImages = directory => new Dictionary<char, string> { ['A'] = Path.Join(directory, "disk.img") }
            }, NoDetailAssertions),
        ProgramScenario("bios_disk_parameters_absent", "bios_disk_parameters.com",
            new Int21RunSetup { ExeArgs = "a" }, NoDetailAssertions),
        Simple("swappable_data_area.com")
    ];

    private static AsmScenario Simple(string programFileName) {
        return ProgramScenario(ProgramName(programFileName), programFileName, Int21RunSetup.None,
            NoDetailAssertions);
    }

    /// <summary>Runs dos_entry_hook_function.com: the program leaves AH = 62h set through an untyped
    /// INT 2Fh, then calls the typed AH=30h (Get DOS version) at a deeper stack pointer. The typed
    /// call's entry bookkeeping must save the caller stack under its own function number, so the PSP
    /// caller-stack field ends at SS:FFF4; a stale-AH decision would keep the first record's value.</summary>
    private static AsmScenario DosEntryHookFunction() {
        const string identity = "dos_entry_hook_function";
        const string programFileName = "dos_entry_hook_function.com";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string programPath = CopyResourceFile(programFileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = MaxCycles,
                InstallInterruptVectors = true,
                EnableA20Gate = true,
                CDrive = directory
            };
            return new AsmFixture(settings, [], result => {
                result.Memory.UInt16[0x3000, 0].Should().Be(0xFFF4,
                    "the AH=30h call at SP=FFFAh saves SS:FFF4 under its own function number, not stale AH=62h");
                result.Memory.UInt16[0x3000, 2].Should().Be(result.Memory.UInt16[0x3000, 4],
                    "the saved SS is the program's own PSP segment");
            });
        }, [$"{ResourceSubDirectory}/{programFileName}"]) {
            PrimaryResourceFileName = programFileName
        };
    }

    /// <summary>Runs psp_switch_frame_reuse.com: section 1 creates a child PSP with untyped AH=26h,
    /// then a typed AH=50h at the same SP whose frame overwrites the 26h frame's FLAGS; the child's
    /// terminate must pop the 50h FLAGS. Section 2 calls the stack-saving typed AH=30h at SP = Y,
    /// seeds Y-6..Y-1, then keeps every later frame on a scratch stack; the child's terminate must
    /// pop the 30h frame's FLAGS and land at SS:Y. Both resumes store pushf, SS and SP to
    /// 5000:0000.</summary>
    private static AsmScenario PspSwitchFrameReuse() {
        const string identity = "psp_switch_frame_reuse";
        const string programFileName = "psp_switch_frame_reuse.com";
        const uint resultBase = 0x50000;
        ushort expectedFlags = new Flags(CpuModel.ZET_86) { FlagRegister16 = 0x0E45 }.FlagRegister16;
        ushort expectedFlags2 = new Flags(CpuModel.ZET_86) { FlagRegister16 = 0x0E11 }.FlagRegister16;
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string programPath = CopyResourceFile(programFileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = MaxCycles,
                InstallInterruptVectors = true,
                EnableA20Gate = true,
                CDrive = directory,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], result => {
                TestIoPortHandler testHandler = result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
                testHandler.Results.Should().Contain(TestPortSuccess,
                    $"{programFileName} must report success (details: {string.Join(",", testHandler.Details)})");

                result.Memory.UInt16[resultBase + 0].Should().Be(expectedFlags,
                    "the resume pops the FLAGS of the typed 50h frame that overwrote the 26h frame");
                result.Memory.UInt16[resultBase + 2].Should().Be(result.Memory.UInt16[resultBase + 6],
                    "the resume restores the parent's SS");
                result.Memory.UInt16[resultBase + 4].Should().Be(result.Memory.UInt16[resultBase + 8],
                    "the resume restores the parent's SP at the 26h/50h call");
                result.Memory.UInt16[resultBase + 10].Should().Be(expectedFlags2,
                    "the resume pops the FLAGS of the stack-saving typed 30h frame at SS:Y-6");
                result.Memory.UInt16[resultBase + 12].Should().Be(result.Memory.UInt16[resultBase + 16],
                    "the resume restores the parent's SS");
                result.Memory.UInt16[resultBase + 14].Should().Be(result.Memory.UInt16[resultBase + 18],
                    "the resume lands at SP = Y");
            });
        }, [$"{ResourceSubDirectory}/{programFileName}"]) {
            PrimaryResourceFileName = programFileName
        };
    }

    /// <summary>Runs exec_ctrl_c_child_frame.com: a program without 50h/55h EXECs CTRLCD.COM, which
    /// stuffs a Ctrl-C keystroke into the BIOS keyboard buffer and calls the typed INT 21h/AH=09h
    /// service. DOS terminates the child inside the typed call; the resume pops the parent's EXEC
    /// frame, which is always written because EXEC is untyped, so the typed 09h call needs no frame.
    /// The resume stores pushf, SS and SP to 5000:0000.</summary>
    private static AsmScenario ExecCtrlCChildFrame() {
        const string identity = "exec_ctrl_c_child_frame";
        const string programFileName = "exec_ctrl_c_child_frame.com";
        const string childFileName = "ctrl_c_print_child.com";
        const uint resultBase = 0x50000;
        ushort expectedFlags = new Flags(CpuModel.ZET_86) { FlagRegister16 = 0x0E45 }.FlagRegister16;
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            CopyResourceFile(childFileName, directory, "CTRLCD.COM");
            string programPath = CopyResourceFile(programFileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = MaxCycles,
                InstallInterruptVectors = true,
                EnableA20Gate = true,
                CDrive = directory,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], result => {
                TestIoPortHandler testHandler = result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
                testHandler.Results.Should().Contain(TestPortSuccess,
                    $"{programFileName} must report success (details: {string.Join(",", testHandler.Details)})");
                result.Memory.UInt16[resultBase + 0].Should().Be(expectedFlags,
                    "the resume pops the FLAGS of the parent's untyped EXEC frame");
                result.Memory.UInt16[resultBase + 2].Should().Be(result.Memory.UInt16[resultBase + 6],
                    "the resume restores the parent's SS");
                result.Memory.UInt16[resultBase + 4].Should().Be(result.Memory.UInt16[resultBase + 8],
                    "the resume restores the parent's SP at the EXEC call");
            });
        }, [$"{ResourceSubDirectory}/{programFileName}", $"{ResourceSubDirectory}/{childFileName}"]) {
            PrimaryResourceFileName = programFileName
        };
    }

    /// <summary>Runs exec_ctrl_c_resume_is_function.com: the same Ctrl-C EXEC flow as exec_ctrl_c_child_frame, except the parent
    /// also near-calls the EXEC resume address once before EXEC. The resume is therefore a generated
    /// function entry independent of interrupt-vector exploration. The child's terminate must unwind
    /// to the enclosing EXEC call even though the resume has a registered override.</summary>
    private static AsmScenario ExecCtrlCResumeIsFunction() {
        const string identity = "exec_ctrl_c_resume_is_function";
        const string programFileName = "exec_ctrl_c_resume_is_function.com";
        const string childFileName = "ctrl_c_print_child.com";
        const uint resultBase = 0x50000;
        ushort expectedFlags = new Flags(CpuModel.ZET_86) { FlagRegister16 = 0x0E45 }.FlagRegister16;
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            CopyResourceFile(childFileName, directory, "CTRLCD.COM");
            string programPath = CopyResourceFile(programFileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = MaxCycles,
                InstallInterruptVectors = true,
                EnableA20Gate = true,
                CDrive = directory,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], result => {
                TestIoPortHandler testHandler = result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
                testHandler.Results.Should().Contain(TestPortSuccess,
                    $"{programFileName} must report success (details: {string.Join(",", testHandler.Details)})");
                result.Memory.UInt16[resultBase + 0].Should().Be(expectedFlags,
                    "the resume pops the FLAGS of the parent's untyped EXEC frame");
                result.Memory.UInt16[resultBase + 2].Should().Be(result.Memory.UInt16[resultBase + 6],
                    "the resume restores the parent's SS");
                result.Memory.UInt16[resultBase + 4].Should().Be(result.Memory.UInt16[resultBase + 8],
                    "the resume restores the parent's SP at the EXEC call");
            });
        }, [$"{ResourceSubDirectory}/{programFileName}", $"{ResourceSubDirectory}/{childFileName}"]) {
            PrimaryResourceFileName = programFileName
        };
    }

    /// <summary>Runs exec_nested_parent.com: the parent EXECs CHILD.COM, which EXECs GRAND.COM.
    /// The grandchild's terminate must land back in the child and the child's terminate back in
    /// the parent: each level stores a marker to 5000:0030/34/38 so a terminate caught by the
    /// wrong EXEC call skips the markers below it.</summary>
    private static AsmScenario ExecNestedTerminate() {
        const string identity = "exec_nested_terminate";
        const string programFileName = "exec_nested_parent.com";
        const string childFileName = "exec_nested_child.com";
        const string grandFileName = "exec_nested_grand.com";
        const uint resultBase = 0x50000;
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            CopyResourceFile(childFileName, directory, "CHILD.COM");
            CopyResourceFile(grandFileName, directory, "GRAND.COM");
            string programPath = CopyResourceFile(programFileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = MaxCycles,
                InstallInterruptVectors = true,
                EnableA20Gate = true,
                CDrive = directory,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], result => {
                TestIoPortHandler testHandler = result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
                testHandler.Results.Should().Contain(TestPortSuccess,
                    $"{programFileName} must report success (details: {string.Join(",", testHandler.Details)})");
                result.Memory.UInt16[resultBase + 0x30].Should().Be((ushort)0xABCD,
                    "the grandchild ran and stored its marker before terminating");
                result.Memory.UInt16[resultBase + 0x34].Should().Be((ushort)0xCAFE,
                    "the grandchild's terminate resumed the child, which stored its marker");
                result.Memory.UInt16[resultBase + 0x38].Should().Be((ushort)0x1234,
                    "the child's terminate resumed the parent, which stored its marker");
            });
        }, [$"{ResourceSubDirectory}/{programFileName}",
            $"{ResourceSubDirectory}/{childFileName}",
            $"{ResourceSubDirectory}/{grandFileName}"]) {
            PrimaryResourceFileName = programFileName
        };
    }

    /// <summary>Runs caller_managed_child_does_not_consume_exec_snapshot.com: the parent EXECs
    /// CHILD.COM while DS points at the filename scratch segment, and the child selects the parent
    /// PSP with AH=50h and creates a caller-managed child under it with AH=55h. The snapshot of
    /// the parent's EXEC launch must reach the parent when the EXEC child itself terminates, and
    /// only then: a caller-managed child's terminate must leave the fallback registers instead.</summary>
    private static AsmScenario CallerManagedChildDoesNotConsumeExecSnapshot() {
        const string identity = "caller_managed_child_does_not_consume_exec_snapshot";
        const string programFileName = "caller_managed_child_does_not_consume_exec_snapshot.com";
        const string childFileName = "caller_managed_child_does_not_consume_exec_snapshot_child.com";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            CopyResourceFile(childFileName, directory, "CHILD.COM");
            string programPath = CopyResourceFile(programFileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = MaxCycles,
                InstallInterruptVectors = true,
                EnableA20Gate = true,
                CDrive = directory,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], result => {
                TestIoPortHandler testHandler = result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
                testHandler.Results.Should().Contain(TestPortSuccess,
                    $"{programFileName} must report success (details: {string.Join(",", testHandler.Details)})");
            });
        }, [$"{ResourceSubDirectory}/{programFileName}",
            $"{ResourceSubDirectory}/{childFileName}"]) {
            PrimaryResourceFileName = programFileName
        };
    }

    /// <summary>The program exercises DOS upper memory blocks, so the run provides XMS.</summary>
    private static AsmScenario Umb(string programFileName) {
        return ProgramScenario(ProgramName(programFileName), programFileName, new Int21RunSetup {
            EnableXms = true
        }, NoDetailAssertions);
    }

    /// <summary>The program checks DOS file handles against the A.TXT to D.TXT files the run creates.</summary>
    private static AsmScenario WithHandleTestFiles(string programFileName) {
        return ProgramScenario(ProgramName(programFileName), programFileName, new Int21RunSetup {
            CreateHostFiles = CreateHandleTestFiles
        }, NoDetailAssertions);
    }

    /// <summary>The program reads its standard handles 0, 1 and 2 from the parent PSP and reports each
    /// handle value as a detail byte, so the first three details are 0, 1 and 2.</summary>
    private static AsmScenario StandardFileHandlesInherited() {
        return ProgramScenario("standard_file_handles_inherited", "standard_file_handles_inherited.com",
            Int21RunSetup.None, testHandler => testHandler.Details.Take(3).Should()
                .Equal(new byte[] { 0, 1, 2 }, "handles 0, 1 and 2 are inherited from the parent PSP"));
    }

    /// <summary>The program opens README.TXT on a mounted CD-ROM image and reads its content, so the run
    /// must mount a freshly built ISO as drive D: before the program starts.</summary>
    private static AsmScenario CdRomImageRead() {
        return ProgramScenario("read_cd_image_file", "read_cd_image_file.com", new Int21RunSetup {
            CreateHostFiles = CreateIsoImageFile,
            CdRomImages = directory => new Dictionary<char, string> { ['D'] = Path.Join(directory, "disc.iso") }
        }, NoDetailAssertions);
    }

    /// <summary>The program opens SUBDIR\HELLO.TXT on a mounted floppy image, so the run must mount a
    /// freshly built FAT12 image as drive A: before the program starts.</summary>
    private static AsmScenario FloppyImageRead() {
        return ProgramScenario("read_floppy_image_file", "read_floppy_image_file.com", new Int21RunSetup {
            CreateHostFiles = CreateFloppyImageFile,
            FloppyImages = directory => new Dictionary<char, string> { ['A'] = Path.Join(directory, "disk.img") }
        }, NoDetailAssertions);
    }

    /// <summary>The program seeks with a CX:DX offset that is negative when treated as a signed value, so
    /// the run needs the patterned SEEKTEST.BIN host file to seek in.</summary>
    private static AsmScenario SignedSeekOffset() {
        return ProgramScenario("move_file_pointer_signed_offset", "move_file_pointer_signed_offset.com",
            new Int21RunSetup {
                CreateHostFiles = directory => {
                    byte[] testData = Enumerable.Range(0, 0x400).Select(i => (byte)i).ToArray();
                    File.WriteAllBytes(Path.Join(directory, "SEEKTEST.BIN"), testData);
                    DosTestFiles.SetFixedTimes(Path.Join(directory, "SEEKTEST.BIN"));
                }
            }, NoDetailAssertions);
    }

    /// <summary>The program opens the RO.TXT host file read-only and checks that writes to its handle are
    /// denied, so every run needs the same read-only content file.</summary>
    private static AsmScenario WriteReadOnlyHandle() {
        return ProgramScenario("write_read_only_handle", "write_read_only_handle.com", new Int21RunSetup {
            CreateHostFiles = directory => {
                string path = Path.Join(directory, "RO.TXT");
                File.WriteAllText(path, "data");
                DosTestFiles.SetFixedTimes(path);
            }
        }, NoDetailAssertions);
    }

    /// <summary>The program checks the DOS ReadOnly attribute bit of a read-only file and reports CL, the
    /// attributes it read, as its first detail byte. The archive bit depends on the host file system, so
    /// the oracle checks it on Windows hosts only, where the archive bit of a read-only file persists.</summary>
    private static AsmScenario ReadOnlyFileAttributes() {
        return ProgramScenario("file_attributes_readonly", "file_attributes_readonly.com", new Int21RunSetup {
            CreateHostFiles = directory => {
                string testFilePath = Path.Join(directory, "TESTATTR.TXT");
                File.WriteAllText(testFilePath, "test");
                DosTestFiles.SetFixedTimes(testFilePath);
                File.SetAttributes(testFilePath, FileAttributes.ReadOnly | FileAttributes.Archive);
            }
        }, testHandler => {
            testHandler.Details.Should().NotBeEmpty("the program reports the read attributes CL as a detail byte");
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                (testHandler.Details[0] & 0x20).Should().Be(0x20,
                    "Windows hosts persist the DOS archive bit of a read-only file");
            }
        });
    }

    /// <summary>The program sets file attributes with INT 21h and reads them back, so the run needs the
    /// pre-attributeed SETATR.TXT host file.</summary>
    private static AsmScenario SetFileAttributesRoundTrip() {
        return ProgramScenario("set_file_attributes_roundtrip", "set_file_attributes_roundtrip.com",
            new Int21RunSetup {
                CreateHostFiles = directory => {
                    string testFilePath = Path.Join(directory, "SETATR.TXT");
                    File.WriteAllText(testFilePath, "test");
                    DosTestFiles.SetFixedTimes(testFilePath);
                    File.SetAttributes(testFilePath, FileAttributes.Archive);
                }
            }, testHandler => {
                testHandler.Details.Should().NotBeEmpty("the program reports the read-back attributes CL as a detail byte");
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                    (testHandler.Details[0] & 0x20).Should().Be(0x20,
                        "the program sets readonly|archive (ASM line 15) and AH=43h AL=00h returns the attributes in CL; Windows hosts persist the DOS archive bit. On Linux the archive bit is not persisted, so the detail is not asserted there");
                }
            });
    }

    /// <summary>The program reads back the switch and availdev characters with INT 21h AH=37h and sets
    /// both: each detail pair is the returned AL followed by DL, so the four pairs are
    /// 0, '/', 0, '-', 0, '/', 0, '*'.</summary>
    private static AsmScenario SwitchCharacterGetSet() {
        return ProgramScenario("switch_char_get_set", "switch_char_get_set.com", Int21RunSetup.None,
            testHandler => testHandler.Details.Should().Equal(
                new byte[] { 0x00, 0x2F, 0x00, 0x2D, 0x00, 0x2F, 0x00, 0x2A },
                "AH=37h should return '/' for the switch and availdev characters and keep the set value in DL"));
    }

    /// <summary>The program polls standard input with break checking enabled; the run presses Ctrl-C into
    /// the headless GUI while the program runs, and the program must detect it and invoke INT 23h.</summary>
    private static AsmScenario StdinStatusDetectsCtrlC() {
        return ProgramScenario("check_stdin_status_ctrl_c", "check_stdin_status_ctrl_break.com",
            KeyboardSetup(SimulateCtrlC), NoDetailAssertions)
            .WithTimingDependentState("Ctrl-C is injected while the program polls standard input, so the delivery point is timing-dependent");
    }

    /// <summary>Same program as <see cref="StdinStatusDetectsCtrlC"/>, but the run presses Ctrl-Break, so it
    /// is a distinct scenario with its own identity and goldens.</summary>
    private static AsmScenario StdinStatusDetectsCtrlBreak() {
        return ProgramScenario("check_stdin_status_ctrl_break", "check_stdin_status_ctrl_break.com",
            KeyboardSetup(SimulateCtrlBreak), NoDetailAssertions)
            .WithTimingDependentState("Ctrl-Break is injected while the program polls standard input, so the delivery point is timing-dependent");
    }

    /// <summary>The program reads a single character through its standard input handle, which the run
    /// redirects to a stream holding one 0x41 byte.</summary>
    private static AsmScenario SingleStdinRead(string programFileName) {
        return ProgramScenario(ProgramName(programFileName), programFileName, new Int21RunSetup {
            ConfigureMachine = machine => RedirectStdin(machine, new byte[] { 0x41 })
        }, testHandler => testHandler.Results.Should().Contain(TestPortSuccess,
            $"{programFileName} should read 0x41 from the redirected STDIN handle"));
    }

    /// <summary>The program performs a buffered read through its standard input handle, which the run
    /// redirects to a stream holding the line "Hello" followed by a carriage return.</summary>
    private static AsmScenario BufferedStdinRead() {
        return ProgramScenario("stdin_buffered_read_ah0a", "stdin_buffered_read_ah0a.com", new Int21RunSetup {
            ConfigureMachine = machine => RedirectStdin(machine, BufferedStdinHelloCr)
        }, testHandler => testHandler.Results.Should().Contain(TestPortSuccess,
            "stdin_buffered_read_ah0a.com should read from the redirected STDIN handle"));
    }

    /// <summary>The program resets the keyboard reassignment table and reads back Ctrl+PrintScreen, which
    /// the default mapping translates to Ctrl+P (0x10).</summary>
    private static AsmScenario KeyboardReassignmentReset() {
        return ProgramScenario("keyboard_reassignment_reset", "keyboard_reassignment_reset.com",
            Int21RunSetup.None, testHandler => {
                testHandler.Details.Should().HaveCount(1, "should read exactly one character from Ctrl+PrintScreen");
                testHandler.Details[0].Should().Be(CtrlPrintScreenTranslation,
                    "Ctrl+PrintScreen should be translated to Ctrl+P by the default key mapping");
            });
    }

    /// <summary>The program injects a Device Status Report into the stuffahead buffer, flushes input with
    /// INT 21h AH=0Ch, stuffs a 'Z' and must read exactly that 'Z' back.</summary>
    private static AsmScenario FlushInputClearsStuffahead() {
        return ProgramScenario("flush_input_clears_stuffahead", "flush_input_clears_stuffahead.com",
            Int21RunSetup.None, testHandler => {
                testHandler.Details.Should().HaveCount(1, "should read exactly one character after flush");
                testHandler.Details[0].Should().Be((byte)'Z',
                    "flush should have discarded the DSR response; next read should get 'Z' from the buffer");
            });
    }

    /// <summary>The program calls INT 21h AH=0Ch with AL=01h, so after the flush DOS must run function 01h and
    /// read the 'A' its redirected standard input holds.</summary>
    private static AsmScenario FlushInputThenReadWithEcho() {
        return ProgramScenario("flush_input_then_read_ah01", "flush_input_then_read_ah01.com", new Int21RunSetup {
            ConfigureMachine = machine => RedirectStdin(machine, new byte[] { 0x41 })
        }, testHandler => testHandler.Details.Should().Equal(new byte[] { 0x41 },
            "AH=0Ch AL=01h should run function 01h after the flush and return the redirected byte in AL"));
    }

    /// <summary>The program calls INT 21h AH=0Ch with AL=01h while no key is pending on the console, so
    /// function 01h must wait for the A key the run presses after the flush and return 'a'.</summary>
    private static AsmScenario FlushInputThenWaitForKey() {
        return ProgramScenario("flush_input_then_wait_key_ah01", "flush_input_then_wait_key_ah01.com",
            KeyboardSetup(SimulateKeyA), testHandler => testHandler.Details.Should().Equal(new byte[] { (byte)'a' },
                "AH=0Ch AL=01h should wait for the key pressed after the flush and return it in AL"))
            .WithTimingDependentState("the key is injected asynchronously while the program waits, so the delivery point is timing-dependent");
    }

    /// <summary>The program positions the cursor and reads the Device Status Report bytes back through
    /// standard input, which must be exactly ESC[5;10R plus carriage return.</summary>
    private static AsmScenario DeviceStatusReportCursorPosition() {
        return ProgramScenario("device_status_report", "device_status_report.com", Int21RunSetup.None,
            testHandler => testHandler.Details.Should().Equal(DeviceStatusReportResponse,
                "DSR response should be ESC[5;10R\\r for cursor at row 4, col 9"));
    }

    /// <summary>The program searches with wildcards over a host directory holding the full pattern matrix,
    /// so every DOS wildcard rule is checked against real directory listings in both modes.</summary>
    private static AsmScenario FindFirstWildcard() {
        string[] files = [
            "README.TXT", "READ.TXT", "RE.TXT", "README",
            "FILE.EXE", "FILE.E", "FILE", "FILE.BIN", "FILE.T", "FILE.TXT",
            "A.TXT", "AB.TXT", "ABC.TXT", "AB", "A", "A.T",
            "ABCDE.TXT", "ABCDEF.TXT",
            "FOO", "FOO.TXT", "FOOBAR.BAZ",
            "MYPROG.COM", "MYPROG.XOM", "MYTEST.TXT",
            "HIGHSCOR.DAT"
        ];
        return ProgramScenario("find_first_wildcard", "find_first_wildcard.com", new Int21RunSetup {
            CreateHostFiles = directory => WriteTestFiles(directory, files)
        }, NoDetailAssertions);
    }

    /// <summary>The program reads the 8.3 short names DOS generates for long and mixed-case file names,
    /// so every run needs the same freshly created set of long-named host files.</summary>
    private static AsmScenario FindFirstShortFilename() {
        string[] files = [
            "README.TXT",
            "VeryLongFileName.txt",
            "LongDocument_Alpha.doc",
            "LongDocument_Beta.doc",
            "LongDocument_Gamma.doc",
            "readme.text",
            "My File.txt",
            "VeryLongFilenameNoExt",
            "ABCDEFGH.TXT",
            "XYZDEFGHI.TXT"
        ];
        return ProgramScenario("find_first_short_filename", "find_first_short_filename.com", new Int21RunSetup {
            CreateHostFiles = directory => WriteTestFiles(directory, files)
        }, NoDetailAssertions);
    }

    /// <summary>The program canonicalizes relative, drive-qualified, slash and dot-dot paths through
    /// INT 21h AH=60h, then checks the empty path and the unmounted drive, so the details are one byte
    /// per case: the eight expected canonicalizations first (0 for a match), then the error code of
    /// the empty path (2, file not found) and of the unmounted drive (15, invalid drive).</summary>
    private static AsmScenario GetTrueName() {
        return ProgramScenario("get_true_name", "get_true_name.com", Int21RunSetup.None,
            testHandler => testHandler.Details.Should().Equal(
                new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 2, 15 },
                "AH=60h canonicalizes each path in place, returns error 2 for the empty path " +
                "and error 15 for the unmounted drive"));
    }

    private static AsmScenario ProgramScenario(string identity, string programFileName, Int21RunSetup setup,
        Action<TestIoPortHandler> assertDetails) {
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            setup.CreateHostFiles(directory);
            string programPath = CopyResourceFile(programFileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = MaxCycles,
                ExeArgs = setup.ExeArgs,
                InstallInterruptVectors = true,
                EnableA20Gate = true,
                CDrive = directory,
                InstructionTimeScale = setup.InstructionTimeScale,
                EnableXms = setup.EnableXms,
                EnableEms = setup.EnableEms,
                EnableUmb = setup.EnableUmb,
                MountedCdRomImages = setup.CdRomImages(directory),
                MountedFloppyImages = setup.FloppyImages(directory),
                HeadlessKeyInjections = setup.KeyInjections,
                ConfigureMachine = machine => {
                    RegisterTestPortHandler(scope, machine);
                    setup.ConfigureMachine(machine);
                }
            };
            return new AsmFixture(settings, [], TestPortOracle(programFileName, assertDetails));
        }, [$"{ResourceSubDirectory}/{programFileName}", .. setup.AdditionalResourceDependencies]) {
            PrimaryResourceFileName = programFileName
        };
    }

    private static Int21RunSetup KeyboardSetup(Action<HeadlessGui> injectKeys) {
        return new Int21RunSetup {
            InstructionTimeScale = KeyboardTestInstructionsPerSecond,
            KeyInjections = [new HeadlessKeyInjection(KeyInjectionCycleCount, injectKeys)]
        };
    }

    private static Action<AsmFixtureResult> TestPortOracle(string programFileName,
        Action<TestIoPortHandler> assertDetails) {
        return result => {
            TestIoPortHandler testHandler = result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
            testHandler.Results.Should().Contain(TestPortSuccess, $"{programFileName} must report success (details: {string.Join(",", testHandler.Details)})");
            testHandler.Results.Should().NotContain(TestPortFailure, $"{programFileName} must not report failure (details: {string.Join(",", testHandler.Details)})");
            assertDetails(testHandler);
        };
    }

    private static void RegisterTestPortHandler(AsmRunScope scope, Machine machine) {
        scope.Register(TestPortResultsObservation,
            new TestIoPortHandler(machine.CpuState, Substitute.For<ILogger>(), machine.IoPortDispatcher));
    }

    private static void RedirectStdin(Machine machine, byte[] data) {
        MemoryStream stream = new(data);
        DosFile stdinFile = new("STDIN", 0, stream);
        const byte systemFileTableIndex = 10;
        machine.Dos.FileManager.OpenFiles[systemFileTableIndex] = stdinFile;
        ushort pspSegment = machine.Dos.DosSwappableDataArea.CurrentProgramSegmentPrefix;
        DosProgramSegmentPrefix psp = new(machine.Memory, MemoryUtils.ToPhysicalAddress(pspSegment, 0));
        uint stdinEntryAddress = MemoryUtils.ToPhysicalAddress(psp.FileTableAddress.Segment, psp.FileTableAddress.Offset);
        machine.Memory.UInt8[stdinEntryAddress] = systemFileTableIndex;
    }

    private static void SimulateCtrlC(HeadlessGui gui) {
        gui.SimulateKeyPress(PhysicalKey.ControlLeft);
        gui.SimulateKeyPress(PhysicalKey.C);
        gui.SimulateKeyRelease(PhysicalKey.C);
        gui.SimulateKeyRelease(PhysicalKey.ControlLeft);
    }

    private static void SimulateKeyA(HeadlessGui gui) {
        gui.SimulateKeyPress(PhysicalKey.A);
        gui.SimulateKeyRelease(PhysicalKey.A);
    }

    private static void SimulateCtrlBreak(HeadlessGui gui) {
        gui.SimulateKeyPress(PhysicalKey.ControlLeft);
        gui.SimulateKeyPress(PhysicalKey.Pause);
        gui.SimulateKeyRelease(PhysicalKey.ControlLeft);
    }

    private static void CreateIsoImageFile(string directory) {
        string sourcePath = Path.Join(directory, "iso-source");
        Directory.CreateDirectory(sourcePath);
        DosTestFiles.SetFixedDirectoryTimes(sourcePath);
        File.WriteAllText(Path.Join(sourcePath, "README.TXT"), "SPICE86!");
        DosTestFiles.SetFixedTimes(Path.Join(sourcePath, "README.TXT"));
        using VirtualIsoImage image = new(sourcePath, "SPICE86");
        byte[] isoBytes = new byte[image.TotalSectors * 2048];
        for (int lba = 0; lba < image.TotalSectors; lba++) {
            int offset = lba * 2048;
            int bytesRead = image.Read(lba, isoBytes.AsSpan(offset, 2048), CdSectorMode.CookedData2048);
            if (bytesRead != 2048) {
                throw new InvalidOperationException("Expected a complete cooked ISO sector.");
            }
        }
        File.WriteAllBytes(Path.Join(directory, "disc.iso"), isoBytes);
        DosTestFiles.SetFixedTimes(Path.Join(directory, "disc.iso"));
    }

    private static void CreateFloppyImageFile(string directory) {
        byte[] image = new Fat12ImageBuilder()
            .WithFile("SUBDIR\\HELLO.TXT", Encoding.ASCII.GetBytes("FLOPPY!"))
            .Build();
        File.WriteAllBytes(Path.Join(directory, "disk.img"), image);
        DosTestFiles.SetFixedTimes(Path.Join(directory, "disk.img"));
    }

    private static void WriteTestFiles(string directory, IEnumerable<string> fileNames) {
        foreach (string path in fileNames.Select(fileName => Path.Join(directory, fileName))) {
            File.WriteAllText(path, "test");
            DosTestFiles.SetFixedTimes(path);
        }
    }

    private static void CreateHandleTestFiles(string directory) {
        foreach (string name in new[] { "A", "B", "C", "D" }) {
            File.WriteAllText(Path.Join(directory, $"{name}.TXT"), name);
            DosTestFiles.SetFixedTimes(Path.Join(directory, $"{name}.TXT"));
        }
    }

    private static string CopyResourceFile(string programFileName, string targetDirectory) {
        return CopyResourceFile(programFileName, targetDirectory, TestProgramFileName);
    }

    private static string CopyResourceFile(string resourceFileName, string targetDirectory, string targetFileName) {
        string source = Path.Join(AppContext.BaseDirectory, "Resources", ResourceSubDirectory, resourceFileName);
        string target = Path.Join(targetDirectory, targetFileName);
        File.Copy(source, target, overwrite: true);
        DosTestFiles.SetFixedTimes(target);
        return target;
    }

    private static string ProgramName(string programFileName) {
        return Path.GetFileNameWithoutExtension(programFileName);
    }

    /// <summary>Per-scenario run configuration on top of the shared TEST.COM setup: extra host files,
    /// redirected standard input, mounted disk images, keyboard events and the instruction time scale.</summary>
    private sealed class Int21RunSetup {
        public static readonly Int21RunSetup None = new();

        /// <summary>Creates the host files the program needs, in the run's working directory.</summary>
        public Action<string> CreateHostFiles { get; init; } = _ => { };

        /// <summary>Configures the fresh machine before the program runs, e.g. redirected input.</summary>
        public Action<Machine> ConfigureMachine { get; init; } = _ => { };

        /// <summary>Command tail passed to the loaded program.</summary>
        public string ExeArgs { get; init; } = string.Empty;

        /// <summary>Maps the run's working directory to the ISO images mounted as CD-ROM drives.</summary>
        public Func<string, IReadOnlyDictionary<char, string>> CdRomImages { get; init; } =
            _ => AsmRunSettings.NoMountedImages;

        /// <summary>Maps the run's working directory to the FAT images mounted as floppy drives.</summary>
        public Func<string, IReadOnlyDictionary<char, string>> FloppyImages { get; init; } =
            _ => AsmRunSettings.NoMountedImages;

        /// <summary>Keyboard events injected into the headless GUI while the program runs.</summary>
        public IReadOnlyList<HeadlessKeyInjection> KeyInjections { get; init; } = [];

        /// <summary>Instruction time scale of the run, or null for the deterministic default.</summary>
        public long? InstructionTimeScale { get; init; }

        /// <summary>Whether the run provides XMS.</summary>
        public bool EnableXms { get; init; }

        /// <summary>Whether the run provides EMS.</summary>
        public bool EnableEms { get; init; }

        /// <summary>Whether the run provides DOS upper memory blocks.</summary>
        public bool EnableUmb { get; init; } = true;

        /// <summary>Extra resource files the scenario needs, relative to the resources root, beyond the
        /// main program it runs.</summary>
        public IReadOnlyList<string> AdditionalResourceDependencies { get; init; } = [];
    }
}
