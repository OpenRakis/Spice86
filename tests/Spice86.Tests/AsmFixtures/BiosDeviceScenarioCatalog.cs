namespace Spice86.Tests.AsmFixtures;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.Devices.Sound.Blaster;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.VM;
using Spice86.Tests.Utility;

/// <summary>
/// Scenarios of the BIOS, RTC, video and sound integration programs under Resources/RtcTests,
/// Resources/VgaTests and Resources/Sound. Every scenario copies its program into a fresh per-run
/// working directory, so the discovery run and the generated execution start from identical host
/// files, and each run installs its own test-port capture handler on its own machine. The oracle keeps
/// the original completion markers, BCD/date result-port checks, VGA character and attribute cells
/// (including columns 40 and 79) and the timing-sensitive sound iteration counts in both modes.
/// </summary>
internal static class BiosDeviceScenarioCatalog {
    private const string RtcSubDirectory = "RtcTests";
    private const string VgaSubDirectory = "VgaTests";
    private const string SoundSubDirectory = "Sound";
    private const string TestPortResultsObservation = "testPortResults";
    private const string SoundBlasterPlaybackObservation = "soundBlasterPlayback";
    private const byte TestPortSuccess = 0x00;
    private const byte TestPortLockHeld = 0x01;
    private const byte TestPortFailure = 0xFF;
    private const long RtcMaxCycles = 100000L;
    private const long RtcWaitMaxCycles = 500000L;
    private const long VgaMaxCycles = 300000L;
    private const long VgaPhaseLockMaxCycles = 1000000L;
    private const long SoundMaxCycles = 500000L;
    private const long SoundProbeMaxCycles = 5000000L;

    /// <summary>Every BIOS, video and sound scenario, so one entry point can cover them all.</summary>
    public static IReadOnlyList<AsmScenario> Scenarios => [.. RtcScenarios, .. VgaScenarios, .. SoundScenarios];

    /// <summary>RTC/CMOS programs: direct CMOS port access, BIOS INT 1A time services, DOS INT 21h date
    /// and time services, the INT 15h AH=83h event wait and the INT 70h RTC periodic interrupt setup.</summary>
    public static IReadOnlyList<AsmScenario> RtcScenarios => [
        RtcProgram("cmos_ports.com", 0x07, RtcMaxCycles),
        RtcProgram("bios_int1a.com", 0x06, RtcMaxCycles),
        RtcProgram("dos_int21h.com", 0x0B, RtcMaxCycles),
        RtcProgram("bios_int15h_83h.com", 0x05, RtcMaxCycles),
        RtcProgram("bios_int70_wait.com", 0x07, RtcWaitMaxCycles),
        RtcProgram("bios_timer_hook_registers.com", 0x02, RtcMaxCycles)
    ];

    /// <summary>VGA BIOS programs: the scroll-up that must clear every column of the vacated row,
    /// the graphics-mode scroll-up that must actually move the rows it scrolls, and the INT 10h
    /// AH=F1h EGA RIL register write verified by a read-back of the selected register, and the banks of the
    /// VBE 256-color modes.</summary>
    public static IReadOnlyList<AsmScenario> VgaScenarios =>
        [VgaScrollClearsFullRow(), VgaGraphicsScrollMovesRows(), EgaRilWriteRegister(), Vbe256ColorBanks()];

    /// <summary>Sound programs: the two OPL timer/write-delay programs, the Sound Blaster DSP reset
    /// delay, the MPU-401 command-port acknowledgement handshake, the Sound Blaster port probe and the
    /// Sound Blaster playback, each run with its own sound model.</summary>
    public static IReadOnlyList<AsmScenario> SoundScenarios => [.. OplScenarios, SoundBlasterResetDelay(),
        MidiAcknowledge(), .. SoundBlasterProbeScenarios, .. SoundBlasterPlaybackScenarios];

    /// <summary>The OPL timer/write-delay programs, run with OPL3 synthesis.</summary>
    public static IReadOnlyList<AsmScenario> OplScenarios => [OplWriteDelay(), OplReadDelay(), OplMixerTime()];

    /// <summary>The Sound Blaster DSP reset-delay program, run with an SBPro2 model.</summary>
    public static IReadOnlyList<AsmScenario> SoundBlasterScenarios => [SoundBlasterResetDelay()];

    /// <summary>The port probe, once for each Sound Blaster model. The oracle compares what it recorded with
    /// the recordings of the same binary in DOSBox-X and DOSBox Staging.</summary>
    public static IReadOnlyList<AsmScenario> SoundBlasterProbeScenarios => [
        SoundBlasterProbe("sb1", SbType.SB1), SoundBlasterProbe("sb2", SbType.SB2),
        SoundBlasterProbe("sbpro1", SbType.SBPro1), SoundBlasterProbe("sbpro2", SbType.SBPro2),
        SoundBlasterProbe("sb16", SbType.Sb16)
    ];

    /// <summary>The playback program, once for each format. The oracle compares the block that the card
    /// played with the DOSBox-X recording of the same binary and format.</summary>
    public static IReadOnlyList<AsmScenario> SoundBlasterPlaybackScenarios =>
        [.. SoundBlasterPlaybackRecording.FramesByFormat.Keys.Select(SoundBlasterPlayback)];

    /// <summary>Finds a BIOS, video or sound scenario by its stable identity.</summary>
    /// <param name="identity">Identity of the scenario.</param>
    /// <returns>The scenario with that identity.</returns>
    /// <exception cref="InvalidOperationException">No BIOS or device scenario has that identity.</exception>
    public static AsmScenario Scenario(string identity) {
        return Scenarios.FirstOrDefault(scenario => scenario.Identity == identity)
            ?? throw new InvalidOperationException($"No BIOS or device scenario with identity '{identity}'.");
    }

    /// <summary>The VGA scroll-up program: it fills rows 0-2 through INT 10h AH=06h/09h, scrolls the
    /// window up one line and must leave every column of the vacated row cleared with blank attribute
    /// 0x07, while the copied rows keep attribute 0x1F.</summary>
    /// <returns>The scenario for scroll_up_clears_full_row.com.</returns>
    public static AsmScenario VgaScrollClearsFullRow() {
        const string fileName = "scroll_up_clears_full_row.com";
        const string identity = "scroll_up_clears_full_row";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string programPath = CopyResourceFile(VgaSubDirectory, fileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = VgaMaxCycles,
                InstallInterruptVectors = true,
                CDrive = directory
            };
            return new AsmFixture(settings, [], AssertScrollClearedEveryColumn);
        }, [$"{VgaSubDirectory}/{fileName}"]);
    }

    /// <summary>The VGA graphics scroll-up program: it fills character rows 0-2 in mode 4 through
    /// INT 10h AH=09h, scrolls the window up one line and must move the rows rather than blank
    /// them. The graphics move path takes its copy width from the window extent and its height
    /// from the window row count, so a full-width scroll whose destination is the window origin
    /// must still copy the full width.</summary>
    /// <returns>The scenario for graphics_scroll_moves_rows.com.</returns>
    public static AsmScenario VgaGraphicsScrollMovesRows() {
        const string fileName = "graphics_scroll_moves_rows.com";
        const string identity = "graphics_scroll_moves_rows";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string programPath = CopyResourceFile(VgaSubDirectory, fileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = VgaMaxCycles,
                InstallInterruptVectors = true,
                CDrive = directory,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], AssertGraphicsScrollMovedRows);
        }, [$"{VgaSubDirectory}/{fileName}"]);
    }

    private static void AssertGraphicsScrollMovedRows(AsmFixtureResult result) {
        TestIoPortHandler testHandler =
            result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
        testHandler.Results.Should().Contain(TestPortSuccess,
            "scrolling up in graphics mode must copy the rows it scrolls");
        testHandler.Results.Should().NotContain(TestPortFailure,
            "a zero-width move blanks the rows instead of shifting them");
    }

    /// <summary>The INT 10h AH=F1h EGA RIL program: it writes one register of each controller (CRT,
    /// sequencer, graphics, attribute), reads each register back through the controller's index/data
    /// ports and expects the written value, and an unknown port selection must not trap.</summary>
    /// <returns>The scenario for ega_ril_write_register.com.</returns>
    public static AsmScenario EgaRilWriteRegister() {
        const string fileName = "ega_ril_write_register.com";
        const string identity = "ega_ril_write_register";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string programPath = CopyResourceFile(VgaSubDirectory, fileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = VgaMaxCycles,
                InstallInterruptVectors = true,
                CDrive = directory,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], result => {
                TestIoPortHandler testHandler =
                    result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
                testHandler.Results.Should().Contain(TestPortSuccess,
                    "INT 10h AH=F1h should write the selected EGA RIL register");
                testHandler.Results.Should().NotContain(TestPortFailure,
                    "INT 10h AH=F1h should not leave the register unreadable or unwritten");
                testHandler.Details.Should().Contain(5,
                    "all five register checks should have completed");
            });
        }, [$"{VgaSubDirectory}/{fileName}"]);
    }

    /// <summary>The VBE 256-color program: it moves the 64 KiB CPU window through the banks of modes 101h and
    /// 100h, and leaves a 640x400 picture where every pixel of bank N has color N+1, except the last pixel,
    /// which the BIOS draws.</summary>
    /// <returns>The scenario for vbe_256_color_banks.com.</returns>
    public static AsmScenario Vbe256ColorBanks() {
        const string fileName = "vbe_256_color_banks.com";
        const string identity = "vbe_256_color_banks";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string programPath = CopyResourceFile(VgaSubDirectory, fileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = VgaMaxCycles,
                InstallInterruptVectors = true,
                CDrive = directory,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], AssertVbe256ColorPicture);
        }, [$"{VgaSubDirectory}/{fileName}"]);
    }

    private static void AssertVbe256ColorPicture(AsmFixtureResult result) {
        const int width = 640;
        const int height = 400;
        const int bankSize = 64 * 1024;
        const byte lastPixelColor = 0x2A;
        TestIoPortHandler testHandler =
            result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
        testHandler.Results.Should().Equal([TestPortSuccess], "the failing test is {0}", testHandler.Details.LastOrDefault());
        testHandler.Details.Should().Equal([7], "all seven checks should have completed");

        uint[] frame = result.CaptureVideoFrame();
        uint[] palette = result.VideoState.DacRegisters.PaletteMap;
        uint[] expected = Enumerable.Range(0, width * height)
            .Select(pixel => palette[pixel / bankSize + 1]).ToArray();
        expected[^1] = palette[lastPixelColor];
        result.VideoRenderer.Width.Should().Be(width);
        result.VideoRenderer.Height.Should().Be(height);
        frame.AsSpan().SequenceEqual(expected).Should().BeTrue("each bank must be drawn after the one before it");
    }

    /// <summary>The VGA phase-lock program: clock jitter must move one IRQ0 status sample into
    /// vertical retrace, while a jitter-free clock must keep the lock until the program's IRQ limit.</summary>
    /// <param name="clockJitterSeed">Seed of the deterministic clock jitter, or null for no jitter.</param>
    /// <returns>The scenario for vga_phase_lock.com.</returns>
    public static AsmScenario VgaPhaseLock(int? clockJitterSeed) {
        const string fileName = "vga_phase_lock.com";
        const string identity = "vga_phase_lock";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string programPath = CopyResourceFile(VgaSubDirectory, fileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = VgaPhaseLockMaxCycles,
                InstallInterruptVectors = true,
                CDrive = directory,
                InstructionTimeScale = 1193182,
                ClockJitterSeed = clockJitterSeed,
                RenderingMode = RenderingMode.Sync,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], result => {
                TestIoPortHandler testHandler =
                    result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
                byte expectedResult = clockJitterSeed is null ? TestPortLockHeld : TestPortSuccess;
                testHandler.Results.Should().Contain(expectedResult,
                    $"the jitter seed decides whether an IRQ0 sample reaches vertical retrace; samples={testHandler.Details.Count}");
            });
        }, [$"{VgaSubDirectory}/{fileName}"]);
    }

    /// <summary>The OPL write-delay program: the classic Adlib detection sequence must overflow Timer 1    /// before the first poll iteration completes, so the iteration count the program reports is exactly 1.</summary>
    /// <returns>The scenario for opl_write_delay.com.</returns>
    public static AsmScenario OplWriteDelay() {
        const string fileName = "opl_write_delay.com";
        const string identity = "opl_write_delay";
        return SoundProgram(identity, fileName, SbType.None, OplMode.Opl3, testHandler => {
            AssertOplTimerFired(testHandler, fileName);
            int iterationCount = ReportedWord(testHandler);
            iterationCount.Should().Be(1,
                "OPL Timer 1 should overflow before the first poll iteration completes");
        });
    }

    /// <summary>The OPL read-delay program: it counts the status reads between Timer 1 start and
    /// overflow, which must be at least one read on real hardware.</summary>
    /// <returns>The scenario for opl_read_delay.com.</summary>
    public static AsmScenario OplReadDelay() {
        const string fileName = "opl_read_delay.com";
        const string identity = "opl_read_delay";
        return SoundProgram(identity, fileName, SbType.None, OplMode.Opl3, testHandler => {
            AssertOplTimerFired(testHandler, fileName);
            int readCount = ReportedWord(testHandler);
            readCount.Should().BeGreaterThanOrEqualTo(1,
                "Real hardware reports 2 status reads before Timer 1 overflow");
        }).WithTimingDependentState("the OPL timer poll count depends on the host-simulated hardware delay, which is timing-dependent")
            .WithUncomparedParts(FinalStateParts.Console | FinalStateParts.VideoMemory,
                "the console and the screen print a poll count that depends on how many cycles pass per loop iteration, which differs between the two runs");
    }

    /// <summary>The OPL mixer-time program: it keys a note, polls the OPL timer status and retoggles
    /// the key for long enough in host time for the mixer thread to render many blocks. Its reported
    /// result is fixed; the host-independence check compares the final states of its plain and delayed runs.</summary>
    /// <returns>The scenario for opl_mixer_time.com.</returns>
    public static AsmScenario OplMixerTime() {
        const string fileName = "opl_mixer_time.com";
        const string identity = "opl_mixer_time";
        return SoundProgram(identity, fileName, SbType.None, OplMode.Opl3, testHandler => {
            testHandler.Results.Should().Contain(TestPortSuccess,
                "the OPL mixer-time program should complete");
            testHandler.Results.Should().NotContain(TestPortFailure,
                "the OPL status should be clear after the timer reset");
        }, clockJitterSeed: 12345, renderingMode: RenderingMode.Sync)
            .WithTimingDependentState("the mixer-thread render timing depends on how many cycles pass per loop iteration, which differs between the two runs")
            .WithHostIndependenceCheck(sleepAtCycle: 20000);
    }

    /// <summary>The Sound Blaster DSP reset-delay program: the reset must answer 0xAA after the 20us
    /// hardware delay, which requires at least one poll iteration.</summary>
    /// <returns>The scenario for sb_reset_delay.com.</summary>
    public static AsmScenario SoundBlasterResetDelay() {
        const string fileName = "sb_reset_delay.com";
        const string identity = "sb_reset_delay";
        return SoundProgram(identity, fileName, SbType.SBPro2, OplMode.None, testHandler => {
            testHandler.Results.Should().Contain(TestPortSuccess, "DSP reset should succeed with 0xAA");
            testHandler.Results.Should().NotContain(TestPortFailure, "DSP reset should not time out");
            testHandler.Details.Should().HaveCountGreaterThanOrEqualTo(2,
                "should report low and high byte of iteration count");
            ReportedWord(testHandler).Should().BeGreaterThan(0,
                "reset delay should require multiple poll iterations (20us hardware delay)");
        }).WithTimingDependentState("the DSP reset poll count depends on the host-simulated 20us hardware delay, which is timing-dependent")
            .WithUncomparedParts(FinalStateParts.Console | FinalStateParts.VideoMemory,
                "the console and the screen print a poll count that depends on how many cycles pass per loop iteration, which differs between the two runs");
    }

    /// <summary>The MPU-401 handshake program: every byte written to the command port 0x331 (reset,
    /// UART mode and MIDI data alike) must be acknowledged with 0xFE on the data port 0x330, or the host
    /// (A-TRAIN) blocks on the first note of its startup jingle, and each acknowledgement is consumed by
    /// one data-port read, so a second read on an empty queue returns 0.</summary>
    /// <returns>The scenario for midi_ack.com.</returns>
    public static AsmScenario MidiAcknowledge() {
        const string fileName = "midi_ack.com";
        const string identity = "midi_ack";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string programPath = CopyResourceFile(SoundSubDirectory, fileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = SoundMaxCycles,
                InstallInterruptVectors = true,
                CDrive = directory,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], result => {
                TestIoPortHandler testHandler =
                    result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
                testHandler.Results.Should().Contain(TestPortSuccess,
                    "every command-port byte should be acknowledged with 0xFE on the data port");
                testHandler.Results.Should().NotContain(TestPortFailure,
                    "a missing acknowledgement would block the host on its first note");
                testHandler.Details.Should().Contain(4,
                    "all four handshake checks should have completed");
            });
        }, [$"{SoundSubDirectory}/{fileName}"]);
    }

    /// <summary>Runs an RTC program that reports every checked call through the shared test result ports
    /// and whose last test writes its own test number to the details port.</summary>
    /// <param name="fileName">File name of the program under Resources/RtcTests.</param>
    /// <param name="completionTestNumber">Test number of the last test, which only runs when every
    /// earlier test, including the invalid BCD and invalid date checks, succeeded.</param>
    /// <param name="maxCycles">Cycle failsafe of the run.</param>
    /// <returns>The scenario for that program.</returns>
    private static AsmScenario RtcProgram(string fileName, byte completionTestNumber, long maxCycles) {
        string identity = Path.GetFileNameWithoutExtension(fileName);
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string programPath = CopyResourceFile(RtcSubDirectory, fileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = maxCycles,
                InstallInterruptVectors = true,
                EnableA20Gate = false,
                EnableXms = false,
                EnableEms = false,
                CDrive = directory,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], result => {
                TestIoPortHandler testHandler =
                    result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
                testHandler.Results.Should().Contain(TestPortSuccess, $"{fileName} must report success");
                testHandler.Results.Should().NotContain(TestPortFailure, $"{fileName} must not report failure");
                testHandler.Details.Should().Contain(completionTestNumber,
                    $"all {completionTestNumber} tests of {fileName} should have completed");
            });
        }, [$"{RtcSubDirectory}/{fileName}"]);
    }

    private static AsmScenario SoundBlasterProbe(string card, SbType sbType) {
        const string fileName = "sb_probe.com";
        string identity = $"sb_probe_{card}";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            AsmRunSettings settings = new() {
                BinName = CopyResourceFile(SoundSubDirectory, fileName, directory),
                ScenarioName = identity,
                MaxCycles = SoundProbeMaxCycles,
                InstallInterruptVectors = true,
                CDrive = directory,
                SbType = sbType,
                OplMode = OplMode.Opl3
            };
            return new AsmFixture(settings, [], _ => SoundBlasterProbeRecording
                .Load(Path.Join(directory, "RESULT.BIN")).ShouldMatchReferences(card));
        }, [$"{SoundSubDirectory}/{fileName}"])
            .WithTimingDependentState("the poll loops and the measured BIOS ticks depend on the cycles per loop iteration")
            .WithUncomparedParts(FinalStateParts.DeviceRegisters,
                "the Sound Blaster's leftover fraction of a frame depends on how many 1 ms ticks the poll loops take");
    }

    private static AsmScenario SoundBlasterPlayback(char format) {
        const string fileName = "sb_play.com";
        string identity = $"sb_play_{format}";
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            AsmRunSettings settings = new() {
                BinName = CopyResourceFile(SoundSubDirectory, fileName, directory),
                ScenarioName = identity,
                ExeArgs = format.ToString(),
                MaxCycles = SoundProbeMaxCycles,
                InstallInterruptVectors = true,
                CDrive = directory,
                SbType = SbType.Sb16,
                ConfigureMachine = machine => scope.Register(SoundBlasterPlaybackObservation,
                    new SoundBlasterPlaybackCapture(machine))
            };
            return new AsmFixture(settings, [], result => {
                SoundBlasterPlaybackCapture capture =
                    result.Observations.Get<SoundBlasterPlaybackCapture>(SoundBlasterPlaybackObservation);
                capture.BlockEnded.Should().BeTrue("the card requests its IRQ at the end of the block");
                SoundBlasterPlaybackRecording.ShouldMatch(capture.Played, format);
            });
        }, [$"{SoundSubDirectory}/{fileName}"])
            .WithTimingDependentState("the timer interrupts land at other instructions of the poll loops, so the words they leave below the stack pointer differ")
            .WithUncomparedParts(FinalStateParts.DeviceRegisters,
                "the Sound Blaster's last DMA callback time depends on how many 1 ms ticks the poll loops take");
    }

    private static AsmScenario SoundProgram(string identity, string fileName, SbType sbType, OplMode oplMode,
        Action<TestIoPortHandler> assertTiming, int? clockJitterSeed = null,
        RenderingMode renderingMode = RenderingMode.Async) {
        return new AsmScenario(identity, scope => {
            string directory = scope.CreateWorkingDirectory(identity);
            string programPath = CopyResourceFile(SoundSubDirectory, fileName, directory);
            AsmRunSettings settings = new() {
                BinName = programPath,
                ScenarioName = identity,
                MaxCycles = SoundMaxCycles,
                InstallInterruptVectors = true,
                EnableA20Gate = true,
                SbType = sbType,
                OplMode = oplMode,
                ClockJitterSeed = clockJitterSeed,
                RenderingMode = renderingMode,
                ConfigureMachine = machine => RegisterTestPortHandler(scope, machine)
            };
            return new AsmFixture(settings, [], result => {
                TestIoPortHandler testHandler =
                    result.Observations.Get<TestIoPortHandler>(TestPortResultsObservation);
                assertTiming(testHandler);
            });
        }, [$"{SoundSubDirectory}/{fileName}"]);
    }

    private static void AssertOplTimerFired(TestIoPortHandler testHandler, string fileName) {
        testHandler.Results.Should().Contain(TestPortSuccess, "OPL Timer 1 should overflow after 80us");
        testHandler.Results.Should().NotContain(0x01, "OPL status should be clear after timer reset");
        testHandler.Results.Should().NotContain(0x02, $"{fileName}: OPL Timer 1 should not time out");
        testHandler.Details.Should().HaveCountGreaterThanOrEqualTo(2,
            "should report low and high byte of iteration count");
    }

    private static void AssertScrollClearedEveryColumn(AsmFixtureResult result) {
        AssertVideoCell(result.Memory, 0, 0, 'B', 0x1F, "row 0 col 0 should have 'B' scrolled up from row 1");
        AssertVideoCell(result.Memory, 0, 79, 'B', 0x1F, "row 0 col 79 (rightmost) should have 'B' scrolled up from row 1");
        AssertVideoCell(result.Memory, 1, 0, 'C', 0x1F, "row 1 col 0 should have 'C' scrolled up from row 2");
        AssertVideoCell(result.Memory, 1, 79, 'C', 0x1F, "row 1 col 79 (rightmost) should have 'C' scrolled up from row 2");
        AssertVideoCell(result.Memory, 2, 0, ' ', 0x07, "row 2 col 0 should be cleared to space+0x07");
        AssertVideoCell(result.Memory, 2, 40, ' ', 0x07, "row 2 col 40 (middle) should be cleared to space+0x07");
        AssertVideoCell(result.Memory, 2, 79, ' ', 0x07, "row 2 col 79 (rightmost) should be cleared to space+0x07");
    }

    private static void AssertVideoCell(IMemory memory, int row, int col, char character, byte attribute,
        string because) {
        VideoMemoryReader.ReadVideoCell(memory, row, col).Should().Be((character, attribute), because);
    }

    private static int ReportedWord(TestIoPortHandler testHandler) {
        return testHandler.Details[0] | (testHandler.Details[1] << 8);
    }

    private static void RegisterTestPortHandler(AsmRunScope scope, Machine machine) {
        scope.Register(TestPortResultsObservation,
            new TestIoPortHandler(machine.CpuState, Substitute.For<ILogger>(), machine.IoPortDispatcher));
    }

    private static string CopyResourceFile(string resourceSubDirectory, string fileName, string targetDirectory) {
        string source = Path.Join(AppContext.BaseDirectory, "Resources", resourceSubDirectory, fileName);
        string target = Path.Join(targetDirectory, fileName);
        File.Copy(source, target, overwrite: true);
        DosTestFiles.SetFixedTimes(target);
        return target;
    }
}
