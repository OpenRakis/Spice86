namespace Spice86.Tests.AsmFixtures;

using FluentAssertions;

using Spice86.Core.Emulator.OperatingSystem;

using Spice86.Shared.Emulator.Memory;

using Spice86.Shared.Emulator.Storage.CdRom;

using Spice86.Tests.Dos;
using Spice86.Tests.Dos.FileSystem;

using System.Text;

using static Spice86.Tests.AsmFixtures.DosProgramRun;

/// <summary>
/// Scenarios of the DOS batch routing programs and of the AUTOEXEC bootstrap routing. Every scenario
/// builds its own COM helpers, batch scripts and data files inside a fresh per-run directory mounted as
/// C:, so the discovery run and the generated execution start from identical host files, redirected
/// input and preloaded keys, and a script that renames, deletes or redirects never pollutes another run.
/// Two different scripts both named START.BAT never share a stable identity, so they never share a
/// golden key. Every scenario runs the same entry file, the same script and the same oracle in the
/// interpreted and in the generated mode.
/// </summary>
internal static class DosBatchScenarioCatalog {
    private const string ProgramDirectory = "DosConsoleProgramTests";
    private const string TestfkeyResourceDirectory = "DosBatchTests";
    private const string TestfkeyResourceFile = "TESTFKEY.COM";

    private static readonly IReadOnlyList<string> TestfkeyDependency =
        [$"{TestfkeyResourceDirectory}/{TestfkeyResourceFile}"];

    private const string AlphaWavesScript =
        "@echo off\r\n" +
        ":START\r\n" +
        "testfkey\r\n" +
        "if ERRORLEVEL = 10 goto FIN\r\n" +
        "if ERRORLEVEL = 4 goto START\r\n" +
        "if ERRORLEVEL = 3 goto F3\r\n" +
        "if ERRORLEVEL = 2 goto F2\r\n" +
        "if ERRORLEVEL = 1 goto F1\r\n" +
        "goto START\r\n" +
        ":F3\r\n" +
        "ALPHA_D\r\n" +
        "goto FIN\r\n" +
        ":F2\r\n" +
        "ALPHA_E\r\n" +
        "goto FIN\r\n" +
        ":F1\r\n" +
        "ALPHA_F\r\n" +
        "goto FIN\r\n" +
        ":FIN\r\n" +
        "ALPHA_X\r\n" +
        "exit\r\n";

    private const string JillOfTheJungleScript =
        "ECHO Menu\r\n" +
        "choice /c1234 /s Which game do you want to run? [1-4]: /n < KEY.TXT\r\n" +
        "if errorlevel 4 goto exit\r\n" +
        "if errorlevel 3 goto 301\r\n" +
        "if errorlevel 2 goto 201\r\n" +
        "if errorlevel 1 goto 101\r\n" +
        "\r\n" +
        ":101\r\n" +
        "@ECHO off\r\n" +
        "cls\r\n" +
        "JILL1.EXE\r\n" +
        "exit\r\n" +
        "\r\n" +
        ":201\r\n" +
        "@ECHO off\r\n" +
        "cls\r\n" +
        "JILL2.EXE\r\n" +
        "exit\r\n" +
        "\r\n" +
        ":301\r\n" +
        "@ECHO off\r\n" +
        "cls\r\n" +
        "JILL3.EXE\r\n" +
        "exit\r\n" +
        "\r\n" +
        ":exit\r\n" +
        "exit\r\n";

    private const string JillMenuScript =
        "@ECHO OFF\r\n" +
        "ECHO  1. Start Game\r\n" +
        "ECHO  2. Read Story\r\n" +
        "ECHO  3. Ordering Info\r\n" +
        "ECHO  4. Quit\r\n" +
        "CHOICE /C:1234 /N < KEY.TXT\r\n" +
        "IF ERRORLEVEL 4 GOTO QUIT\r\n" +
        "IF ERRORLEVEL 3 GOTO ORDER\r\n" +
        "IF ERRORLEVEL 2 GOTO STORY\r\n" +
        "IF ERRORLEVEL 1 GOTO GAME\r\n" +
        ":GAME\r\n" +
        "CALL GAME.COM\r\n" +
        "GOTO END\r\n" +
        ":STORY\r\n" +
        "CALL STORY.COM\r\n" +
        "GOTO END\r\n" +
        ":ORDER\r\n" +
        "CALL ORDER.COM\r\n" +
        "GOTO END\r\n" +
        ":QUIT\r\n" +
        "CALL EXIT.COM\r\n" +
        ":END\r\n";

    /// <summary>Every batch routing scenario, in the order of the routing behaviour it exercises.</summary>
    public static IReadOnlyList<AsmScenario> BatchScenarios => [
        HostRequestedComRunsThroughBatchRouting(),
        CallLaunchesComProgram(),
        CallWithoutExtensionPrefersComOverBat(),
        CallWithoutExtensionFallsBackToCom(),
        CallWithoutExtensionFallsBackToExe(),
        MaupitiTatouRunsFromNestedDirectory(),
        AitdTatouWithoutExtensionPrefersCom(),
        NestedBatchCall(),
        BatchCurrentDirectoryHelperPrecedence(),
        DottedDirectorySuffixProbe(),
        ExplicitExtensionRunsExactNameOnly(),
        NoExtensionFileYieldsToSuffixedExecutable(),
        DirectoryDoesNotPreemptExecutableFile(),
        DirectoryShadowYieldsToBatchDirectory(),
        ImgMountInternalCommandPrecedence(),
        GotoSkipsCommands(),
        DriveChangeToZUsesMemoryDrive(),
        IfErrorLevelDispatchesCommand(),
        IfErrorLevelEqualsSyntaxDispatchesCommand(),
        AlphaWavesRoutesFunctionKey("batch_alpha_waves_f1", 0x3B00, 'F'),
        AlphaWavesRoutesFunctionKey("batch_alpha_waves_f2", 0x3C00, 'E'),
        AlphaWavesRoutesFunctionKey("batch_alpha_waves_f3", 0x3D00, 'D'),
        AlphaWavesF10BypassesBranches(),
        EchoPreservesLeadingSpaces(),
        IfNotErrorLevelSkipsCommand(),
        IfNotStringComparisonExecutesExpectedBranch(),
        IfExistAndIfNotExistUseCorrectBranch(),
        ShiftUpdatesArguments(),
        ForIteratesAndCallsBatch(),
        ForSupportsCommaAndSemicolonDelimiters(),
        ForSupportsEqualsDelimiter(),
        OutputRedirectionWritesToFile(),
        EchoSpacing("batch_echo_spacing_redirect_tight", "ECHO TEST>OUT.TXT", "TEST\r\n"),
        EchoSpacing("batch_echo_spacing_space_before_gt", "ECHO TEST >OUT.TXT", "TEST \r\n"),
        EchoSpacing("batch_echo_spacing_space_after_gt", "ECHO TEST> OUT.TXT", "TEST\r\n"),
        EchoSpacing("batch_echo_spacing_spaces_both_sides", "ECHO TEST > OUT.TXT", "TEST \r\n"),
        EchoSpacing("batch_echo_spacing_trailing_tight", "ECHO TEST>OUT.TXT  ", "TEST  \r\n"),
        EchoSpacing("batch_echo_spacing_trailing_spaced", "ECHO TEST > OUT.TXT ", "TEST  \r\n"),
        AppendRedirectionAppendsToFile(),
        IfLineLaunchingProgramAppendsRedirectionOnce(),
        InternalCommandsOnlyParseNoInstruction(),
        PipeTransfersStdoutToStdin("batch_pipe_spaces_around_bar", "CALL PROD.COM | CALL CONS.COM"),
        PipeTransfersStdoutToStdin("batch_pipe_tight_bar", "CALL PROD.COM|CALL CONS.COM"),
        PipeTransfersStdoutToStdin("batch_pipe_space_after_bar", "CALL PROD.COM| CALL CONS.COM"),
        PipelineSupportsInputRedirectionOnFirstSegment(),
        InputRedirectionFeedsStdIn(),
        SetUpdatesDosEnvironmentForExpansion(),
        SetEmptyAssignmentClearsVariable(),
        EchoWritesToRedirectedFile(),
        InvalidRedirectionDoesNotExecuteCommand(),
        InvalidRedirectionCreatesNoOutput("batch_invalid_redirect_double_gt", "ECHO BAD > > OUT.TXT"),
        InvalidRedirectionCreatesNoOutput("batch_invalid_redirect_gt_lt_tight", "ECHO BAD >< OUT.TXT"),
        InvalidRedirectionCreatesNoOutput("batch_invalid_redirect_double_lt", "ECHO BAD < < IN.TXT"),
        InvalidRedirectionCreatesNoOutput("batch_invalid_redirect_double_bar", "ECHO BAD || MORE"),
        InvalidRedirectionCreatesNoOutput("batch_invalid_redirect_gt_bar", "ECHO BAD > | OUT.TXT"),
        InvalidRedirectionCreatesNoOutput("batch_invalid_redirect_lt_bar_tight", "ECHO BAD <| IN.TXT"),
        InvalidRedirectionCreatesNoOutput("batch_invalid_redirect_bar_gt", "ECHO BAD | > OUT.TXT"),
        MultipleOutputRedirectionsLastOneWins("batch_multi_output_tight", "ECHO VALUE>OUT1.TXT>OUT2.TXT", "VALUE\r\n"),
        MultipleOutputRedirectionsLastOneWins("batch_multi_output_padded_targets",
            "ECHO VALUE>    OUT1.TXT>     OUT2.TXT", "VALUE\r\n"),
        MultipleOutputRedirectionsLastOneWins("batch_multi_output_spaces_before_gt",
            "ECHO VALUE>OUT1.TXT  >OUT2.TXT", "VALUE  \r\n"),
        MultipleInputRedirectionsLastOneWins("batch_multi_input_spaced", "CALL READ.COM < IN1.TXT < IN2.TXT"),
        MultipleInputRedirectionsLastOneWins("batch_multi_input_tight", "CALL READ.COM<IN1.TXT<IN2.TXT"),
        DoubleInputOperatorLastOneWins(),
        InvalidRedirectionLaunchesNoCommand("batch_invalid_redirect_launch_bar_gt", "CALL WRITE.COM | > OUT.TXT"),
        InvalidRedirectionLaunchesNoCommand("batch_invalid_redirect_launch_tight_bar_gt", "CALL WRITE.COM|>OUT.TXT"),
        InvalidRedirectionLaunchesNoCommand("batch_invalid_redirect_launch_bar_lt", "CALL WRITE.COM |< IN.TXT"),
        InvalidRedirectionLaunchesNoCommand("batch_invalid_redirect_launch_bar_space_lt", "CALL WRITE.COM| < IN.TXT"),
        InvalidRedirectionLaunchesNoCommand("batch_invalid_redirect_launch_lt_gt", "CALL WRITE.COM < > IN.TXT"),
        EchoOffSetsStatusOutput(),
        EchoOnAfterOffRestoresStatusOutput(),
        EchoOnByDefaultEchoesEachLine(),
        AtPrefixSuppressesEchoForSingleLine(),
        EchoOffSuppressesSubsequentLineEchoes(),
        EchoDotSeparator("batch_echo_dot_blank", "ECHO. > OUT.TXT", " \r\n"),
        EchoDotSeparator("batch_echo_dot_text", "ECHO.HELLO > OUT.TXT", "HELLO \r\n"),
        EchoDotSeparator("batch_echo_dot_leading_spaces", "ECHO.  HELLO > OUT.TXT", "  HELLO \r\n"),
        IfUnquotedComparisonExecutesCommand(),
        ForMalformedSyntaxSkips("batch_for_malformed_single_percent", "FOR %C IN (ONE TWO) CALL WRITE.COM"),
        ForMalformedSyntaxSkips("batch_for_malformed_no_in", "FOR %C (ONE TWO) DO CALL WRITE.COM"),
        ForMalformedSyntaxSkips("batch_for_malformed_no_variable", "FOR IN (ONE TWO) DO CALL WRITE.COM"),
        ForMalformedSyntaxSkips("batch_for_malformed_no_parentheses", "FOR %C IN ONE TWO DO CALL WRITE.COM"),
        ForMalformedSyntaxSkips("batch_for_malformed_no_body", "FOR %C IN (ONE TWO) DO"),
        SetWithoutArgumentsEnumeratesEnvironment(),
        ErrorlevelPropagatesFromCalledProgram(),
        CallNestedBatchPreservesContext(),
        CallLabelInvokesInternalSubroutine(),
        CallLabelNestedSubroutines(),
        CallLabelCallsBatchFile(),
        CallLabelUnknownLabelReturnsToNextLine(),
        ForWithWildcardExpandsMatchingFiles(),
        ForWithWildcardTypeRedirect(),
        PathCommandSetsEnvironmentForExpansion(),
        PauseContinuesWithRedirectedStdin(),
        ForWildcardWithoutMatchesSkips(),
        ForMixesLiteralsAndWildcards(),
        VariableExpansionAcrossBatchCalls(),
        ClsClearsScreenAndContinues(),
        ChoiceDefaultYnSelectsY(),
        ChoiceDefaultYnSelectsN(),
        ChoiceCustomKeysSelectsThirdOption(),
        ChoiceIsCaseInsensitiveByDefault(),
        ChoiceWithSFlagIsCaseSensitive(),
        ChoiceWithoutChoiceArgumentDefaultsToYN(),
        ChoiceWithNFlagWritesNoPrompt(),
        ChoiceWithPromptTextWritesPrompt(),
        ChoiceTimeoutSelectsDefaultOnEof(),
        ChoiceTimeoutKeypressTakesPrecedence(),
        JillMenuRoutesViaErrorlevelGotoChain(),
        TypeDisplaysFileContents(),
        TypeMissingFileWritesError(),
        CdWithoutArgsPrintsCurrentDirectory(),
        CdChangesDirectory(),
        CdDotDotNavigatesToParent(),
        CdDotStaysInCurrentDirectory(),
        CdBackslashNavigatesToRoot(),
        IfStringComparisonIsCaseSensitive(),
        IfStringComparisonPreservesQuotes(),
        GotoMissingLabelStopsBatch(),
        TypeStopsAtCtrlZEof(),
        ChoiceSkipsInvalidKeys(),
        EchoOffInInnerBatchDoesNotAffectOuter(),
        BatchFileReadingStopsAtCtrlZ(),
        ExitStopsExecution(),
        ExitInsideCallStopsAllBatches(),
        BareBatInvocationReplacesCurrentBatch(),
        BareMissingBatKeepsCurrentContext(),
        ForListParsesQuotedRightParenthesis(),
        LhPassesThrough(),
        LoadhighPassesThrough(),
        MdCreatesDirectory(),
        MkdirIsAliasForMd(),
        MdOnExistingDirectoryPrintsError(),
        RdRemovesEmptyDirectory(),
        RmdirIsAliasForRd(),
        RdOnMissingDirectoryPrintsError(),
        DelRemovesSingleFile(),
        EraseIsAliasForDel(),
        DelWildcardRemovesMatchingFiles(),
        DelOnMissingFilePrintsError(),
        DelSkipsDirectories(),
        DelSkipsReadonlyFiles(),
        RenRenamesSingleFile(),
        RenameIsAliasForRen(),
        RenOnMissingFilePrintsError(),
        RenWithoutTargetPrintsError(),
        RenWildcardSourceAndTarget(),
        RenWildcardWithoutMatches(),
        VolWithDriveArgument(),
        ForWildcardExpansionDeletesMatchingFiles(),
        ForWildcardWithoutTypeMatchesCreatesNoOutput(),
        DirListsFiles(),
        DirBareFormat(),
        DirWithPattern(),
        CopySingleFile(),
        CopyWildcard(),
        CopySwitchesAreAccepted(),
        CopyOfMissingSource(),
        CopySingleFileToDirectory(),
        DatePrintsDate(),
        DateSetValueChangesDisplayedDate(),
        DateSetValueThenInt21ReadsNewDate(),
        DateInvalidYearPrintsInvalidDateAndChangesNothing(),
        DateSlashHIsRejectedLikeAnUnknownArgument(),
        TimePrintsTime(),
        TimeSetValueChangesDisplayedTime(),
        TimeSetValueThenInt21ReadsNewTime(),
        TimeInvalidHourPrintsInvalidTime(),
        TimeSlashHIsRejectedLikeAnUnknownArgument(),
        VerPrintsVersion(),
        VolPrintsVolumeLabel(),
        VolOnMountedCdDrivePrintsMediaLabel(),
        MountRemountPreservesMscdexRegistration(),
        DateHelpSwitchPrintsUsage(),
        TimeHelpSwitchPrintsUsage(),
        DirAdListsDirectoriesOnly(),
        DirAMinusDListsFilesOnly(),
        DirOnSortsByNameAscending(),
        DirOMinusNSortsByNameDescending(),
        SetPromptOptionPrintsUnsupportedMessage(),
        ForBareStarMatchesAllFiles(),
        PathSearchFindsExternalBat(),
        MoveRenamesFileInSameDirectory(),
        MoveFileIntoSubdirectory(),
        MoveWildcardIntoDirectory(),
        MoveOnMissingSourceContinues(),
        CopyConcatenatesTwoFiles(),
        CopyConcatenatesThreeFiles(),
        RedirectCreatesFileInCaseMismatchedSubdirectory(),
        DeleteIsAliasForDel(),
        JillOfTheJungleChoiceDispatchesToExeStub(),
        ChoiceWithoutColonParsesChoiceKeys(),
        ChoiceNFlagAfterTextSuppressesPrompt(),
        ChoiceWithPreloadedKeySetsErrorlevel(),
        PauseWithPreloadedKeyContinues(),
        ShellRunsEchoCommand(),
        ShellLaunchesExternalProgram(),
        ShellChildReturnPreservesHeap(),
        ShellMissingCommandDoesNotBreakBatch()
    ];

    /// <summary>The AUTOEXEC bootstrap scenarios: every host-requested program is routed through the
    /// generated Z:\AUTOEXEC.BAT, so the bootstrap must quote, normalize and forward it unchanged.</summary>
    public static IReadOnlyList<AsmScenario> BootstrapScenarios => [
        HostRequestedExeExecutesThroughAutoexec(),
        HostRequestedExeInSubdirectoryExecutesThroughAutoexec(),
        HostRequestedProgramWithSpacesInPathIsQuoted(),
        HostRequestedBatchUsesCallToRoute(),
        HostRequestedBatchWithSlashPathNormalizesCallPath(),
        HostArgumentsArePreservedThroughAutoexec(),
        HostErrorlevelPropagatesThroughAutoexecChain()
    ];

    /// <summary>A COM program the host requested directly, executed through the same batch routing pipeline
    /// as a batch file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario HostRequestedComRunsThroughBatchRouting() {
        return Scenario("batch_host_requested_com", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_c_0.com", "WRITER.COM")
            .Run("WRITER.COM", result => Cell(result, 0).Should().Be('C')));
    }

    /// <summary>A batch file that CALLs a COM program: the batch engine must return to the script after
    /// the child terminated.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CallLaunchesComProgram() {
        return Scenario("batch_call_launches_com", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "WRITER.COM")
            .StartBatch("CALL WRITER.COM\r\n",
                result => Cell(result, 0).Should().Be('A')));
    }

    /// <summary>CALL without extension prefers TOOL.COM over a TOOL.BAT of the same base name.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CallWithoutExtensionPrefersComOverBat() {
        return Scenario("batch_call_noext_prefers_com_over_bat", run => run
            .Text("TOOL.BAT", "CALL BATWIN.COM\r\n")
            .ResourceCopy(ProgramDirectory, "video_writer_c_0.com", "TOOL.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_0.com", "BATWIN.COM")
            .StartBatch("CALL TOOL\r\n",
                result => Cell(result, 0).Should().Be('C')));
    }

    /// <summary>CALL without extension runs TOOL.COM when both TOOL.COM and TOOL.EXE exist.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CallWithoutExtensionFallsBackToCom() {
        return Scenario("batch_call_noext_falls_back_to_com", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_c_0.com", "TOOL.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_e_0.com", "TOOL.EXE")
            .StartBatch("CALL TOOL\r\n",
                result => Cell(result, 0).Should().Be('C')))
            .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.BatchCallNoextFallsBackToCom);
    }

    /// <summary>The same script as <see cref="CallWithoutExtensionFallsBackToCom"/>, prepared without
    /// TOOL.COM, so the resolution falls through to TOOL.EXE.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CallWithoutExtensionFallsBackToExe() {
        return Scenario("batch_call_noext_falls_back_to_exe", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_e_0.com", "TOOL.EXE")
            .StartBatch("CALL TOOL\r\n",
                result => Cell(result, 0).Should().Be('E')));
    }

    /// <summary>The Maupiti Island launcher: a batch file in a nested JEUX\MAUPITI directory redirects
    /// its program output into a file of that same directory.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario MaupitiTatouRunsFromNestedDirectory() {
        return Scenario("batch_maupiti_tatou_nested_directory", run => run
            .TextIn("JEUX/MAUPITI", "TATOU.BAT", "CALL MAUPITIW.COM > C:\\JEUX\\MAUPITI\\MAUPITI.TXT\r\n")
            .Folder("JEUX/MAUPITI").ResourceCopy(ProgramDirectory, "stdout_writer_m.com", "JEUX/MAUPITI/MAUPITIW.COM")
            .RunWithoutPit("JEUX/MAUPITI/TATOU.BAT",
                result => run.TextFile("JEUX/MAUPITI/MAUPITI.TXT").Should().Be("M")));
    }

    /// <summary>CALL of a path without extension prefers TATOU.COM over TATOU.BAT and TATOU.EXE in the
    /// referenced directory, and the skipped batch file never runs its ECHO redirection.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario AitdTatouWithoutExtensionPrefersCom() {
        return Scenario("batch_aitd_tatou_noext_prefers_com", run => run
            .TextIn("JEUX/AITD", "TATOU.BAT", "ECHO BAT> C:\\JEUX\\AITD\\WINNER.TXT\r\n")
            .Folder("JEUX/AITD").ResourceCopy(ProgramDirectory, "video_writer_c_0.com", "JEUX/AITD/TATOU.COM")
            .Folder("JEUX/AITD").ResourceCopy(ProgramDirectory, "video_writer_e_0.com", "JEUX/AITD/TATOU.EXE")
            .StartBatch("CALL c:\\jeux\\aitd\\tatou\r\n", result => {
                Cell(result, 0).Should().Be('C');
                run.HostFileExists("JEUX/AITD/WINNER.TXT").Should().BeFalse();
                run.HostFileExists("WINNER.TXT").Should().BeFalse();
            }));
    }

    /// <summary>A batch file CALLing another batch file, which CALLs a COM program.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario NestedBatchCall() {
        return Scenario("batch_nested_batch_call", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_b_0.com", "WRITER.COM")
            .Text("CHILD.BAT", "CALL WRITER.COM\r\n")
            .StartBatch("CALL CHILD.BAT\r\n",
                result => Cell(result, 0).Should().Be('B')));
    }

    /// <summary>A bare helper call from a batch invoked by its absolute path resolves to the helper in
    /// the current directory, not to the same-named file next to the batch file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario BatchCurrentDirectoryHelperPrecedence() {
        return Scenario("batch_current_directory_helper_precedence", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_p_0.com", "HELPER.COM")
            .Folder("SUB")
            .ResourceCopy(ProgramDirectory, "video_writer_c_0.com", "SUB/HELPER.COM")
            .Text("SUB/CHILD.BAT", "HELPER.COM\r\n")
            .StartBatch("C:\\SUB\\CHILD.BAT\r\n",
                result => Cell(result, 0).Should().Be('P',
                    "the helper in the current directory must win over the same-named file next to the batch")));
    }

    /// <summary>A bare command called after the batch changes directory resolves through the batch
    /// directory candidate: the dot in the directory name must not look like a file extension, or the
    /// .COM suffix probing never runs.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DottedDirectorySuffixProbe() {
        return Scenario("batch_dotted_directory_suffix_probe", run => run
            .Folder("GAMES.1")
            .Folder("OTHER")
            .ResourceCopy(ProgramDirectory, "video_writer_q_0.com", "GAMES.1/TOOL.COM")
            .Text("GAMES.1/CHILD.BAT", "ECHO OFF\r\nCD C:\\OTHER\r\nTOOL\r\n")
            .StartBatch("ECHO OFF\r\nCALL C:\\GAMES.1\\CHILD.BAT\r\n",
                result => Cell(result, 0).Should().Be('Q',
                    "TOOL must resolve to GAMES.1\\TOOL.COM by suffix probing even though the directory name carries a dot")));
    }

    /// <summary>A command that already carries an extension is probed by its exact name only:
    /// an FOO.EXE.BAT shadow must not run when FOO.EXE itself is absent. The batch file then goes on
    /// with its next line.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ExplicitExtensionRunsExactNameOnly() {
        return Scenario("batch_explicit_extension_no_suffixed_shadow", run => run
            .Text("FOO.EXE.BAT", "echo RAN > C:\\SHADOW.TXT\r\n")
            .ResourceCopy(ProgramDirectory, "video_writer_b_0.com", "WRITER.COM")
            .StartBatch("FOO.EXE\r\nWRITER.COM\r\n", result => {
                run.HostFileExists("SHADOW.TXT").Should().BeFalse(
                    "an explicit FOO.EXE must not probe FOO.EXE.BAT");
                Cell(result, 0).Should().Be('B', "a missing first program must not stop the batch file");
            }));
    }

    /// <summary>An extensionless file named like the command does not preempt the .COM, .EXE and .BAT
    /// probe: with TOOL, TOOL.COM and TOOL.BAT all present, TOOL.COM runs.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario NoExtensionFileYieldsToSuffixedExecutable() {
        return Scenario("batch_noext_file_yields_to_com", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "TOOL")
            .ResourceCopy(ProgramDirectory, "video_writer_c_0.com", "TOOL.COM")
            .Text("TOOL.BAT", "CALL BATWIN.COM\r\n")
            .ResourceCopy(ProgramDirectory, "video_writer_b_0.com", "BATWIN.COM")
            .StartBatch("CALL TOOL\r\n",
                result => Cell(result, 0).Should().Be('C', "the .COM variant must win over the extensionless file and the .BAT shadow")));
    }

    /// <summary>A directory named like the command on a CD-ROM image is not an executable match:
    /// the batch mounts the image itself with the IMGMOUNT internal command, then with a TOOL
    /// directory and a TOOL.COM file on the image, the TOOL command must run TOOL.COM, and the
    /// batch unmounts the image so no file handle outlives the run.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DirectoryDoesNotPreemptExecutableFile() {
        return Scenario("batch_directory_not_executable_match", run => {
            string isoSource = Path.Join(run.HostDirectory, "iso-source");
            Directory.CreateDirectory(Path.Join(isoSource, "TOOL"));
            DosTestFiles.SetFixedDirectoryTimes(isoSource);
            DosTestFiles.SetFixedDirectoryTimes(Path.Join(isoSource, "TOOL"));
            File.WriteAllText(Path.Join(isoSource, "TOOL", "INNER.TXT"), "not a program");
            DosTestFiles.SetFixedTimes(Path.Join(isoSource, "TOOL", "INNER.TXT"));
            File.Copy(Path.Join(AppContext.BaseDirectory, "Resources", ProgramDirectory, "video_writer_q_0.com"),
                Path.Join(isoSource, "TOOL.COM"));
            DosTestFiles.SetFixedTimes(Path.Join(isoSource, "TOOL.COM"));
            using (VirtualIsoImage image = new(isoSource, "SPICE86")) {
                byte[] isoBytes = new byte[image.TotalSectors * 2048];
                for (int lba = 0; lba < image.TotalSectors; lba++) {
                    int bytesRead = image.Read(lba, isoBytes.AsSpan(lba * 2048, 2048), CdSectorMode.CookedData2048);
                    if (bytesRead != 2048) {
                        throw new InvalidOperationException("Expected a complete cooked ISO sector.");
                    }
                }

                File.WriteAllBytes(run.PathOf("disc.iso"), isoBytes);
            }

            DosTestFiles.SetFixedTimes(run.PathOf("disc.iso"));
            run.Text(DosProgramRun.StartBatchFileName,
                "imgmount d \"C:\\disc.iso\" -t cdrom\r\nD:TOOL\r\nimgmount -u d:\r\n");
            AsmRunSettings settings = run.SettingsForHostPath(run.PathOf(DosProgramRun.StartBatchFileName));
            return new AsmFixture(settings, [], result => Cell(result, 0).Should().Be('Q',
                "the guest TOOL.COM on the mounted image must run, proving the TOOL directory does not shadow it"));
        });
    }

    /// <summary>A directory named like a command on the current drive is not an executable match:
    /// a bare command must fall through to the batch-directory search and run the .COM that sits
    /// beside the batch file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DirectoryShadowYieldsToBatchDirectory() {
        return Scenario("batch_directory_shadow_yields_to_batch_dir", run => run
            .Folder("TOOL")
            .Folder("SUB")
            .Text("SUB/MAIN.BAT", "TOOL\r\n")
            .ResourceCopy(ProgramDirectory, "video_writer_q_0.com", "SUB/TOOL.COM")
            .Run("SUB/MAIN.BAT", result => Cell(result, 0).Should().Be('Q',
                "the TOOL directory on the current drive must not shadow SUB\\TOOL.COM")));
    }

    /// <summary>The IMGMOUNT internal command must win over an IMGMOUNT.BAT of the same name in the
    /// current directory, so the shadow batch file never runs.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ImgMountInternalCommandPrecedence() {
        return ShellOnlyScenario("batch_imgmount_internal_precedence", run => run
            .Binary("DISK.IMG", new Fat12ImageBuilder().Build())
            .Text("IMGMOUNT.BAT", "echo SHADOW > C:\\SHADOW.TXT\r\n")
            .StartBatch(
                "imgmount a \"C:\\DISK.IMG\" -t floppy\r\n" +
                "if errorlevel 1 echo FAIL > C:\\RESULT.TXT\r\n" +
                "if not errorlevel 1 echo OK > C:\\RESULT.TXT\r\n",
                _ => {
                run.HostFileExists("SHADOW.TXT").Should().BeFalse();
                run.TextFile("RESULT.TXT").Should().Be("OK \r\n",
                    "imgmount succeeds, and ECHO keeps the space before the redirection operator");
            }));
    }

    /// <summary>GOTO jumps over the commands between it and the label.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario GotoSkipsCommands() {
        return Scenario("batch_goto_skips_commands", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_s_2.com", "SKIP.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_g_0.com", "PASS.COM")
            .StartBatch("GOTO RUN\r\nCALL SKIP.COM\r\n:RUN\r\nCALL PASS.COM\r\n", result => {
                Cell(result, 0).Should().Be('G');
                Cell(result, 1).Should().NotBe('S');
            }));
    }

    /// <summary>After switching the current drive to the Z: memory drive, a relative file lookup resolves
    /// against the memory drive contents and not against the original C: drive.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DriveChangeToZUsesMemoryDrive() {
        return ShellOnlyScenario("batch_drive_change_z_memory_drive", run => run
            .StartBatch(
                "Z:\r\n" +
                "TYPE AUTOEXEC.BAT > C:\\RESULT.TXT\r\n",
                _ => {
                    string output = run.TextFile("RESULT.TXT");
                    output.Should().Contain("CALL C:\\START.BAT",
                        "after switching to Z:, relative file resolution should use the Z: memory drive contents");
                    output.Should().NotContain("File not found",
                        "switching to Z: should not leave the current drive on C:");
                }));
    }

    /// <summary>IF ERRORLEVEL dispatches on the exit code a called program returned.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario IfErrorLevelDispatchesCommand() {
        return Scenario("batch_if_errorlevel_dispatches", run => run
            .ResourceCopy(ProgramDirectory, "exit_code_5.com", "RET5.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_e_0.com", "W5.COM")
            .StartBatch("CALL RET5.COM\r\nIF ERRORLEVEL 5 CALL W5.COM\r\n",
                result => Cell(result, 0).Should().Be('E')));
    }

    /// <summary>The "IF ERRORLEVEL = n" syntax dispatches on the exact exit code.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario IfErrorLevelEqualsSyntaxDispatchesCommand() {
        return Scenario("batch_if_errorlevel_equals_dispatches", run => run
            .ResourceCopy(ProgramDirectory, "exit_code_a.com", "RET10.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_x_0.com", "W10.COM")
            .StartBatch("CALL RET10.COM\r\nIF ERRORLEVEL = 10 CALL W10.COM\r\n",
                result => Cell(result, 0).Should().Be('X')));
    }

    /// <summary>An Alpha Waves style script routes TESTFKEY.COM function key results to the matching
    /// payload program and then reaches the FIN label.</summary>
    /// <param name="identity">Stable identity of the key variant.</param>
    /// <param name="keyCode">Preloaded BIOS key code of the pressed function key.</param>
    /// <param name="expectedAction">Character the matching payload program writes.</param>
    /// <returns>The scenario, with TESTFKEY.COM as a resource dependency.</returns>
    private static AsmScenario AlphaWavesRoutesFunctionKey(string identity, ushort keyCode, char expectedAction) {
        return ResourceScenario(identity, TestfkeyDependency, run => run
            .ResourceCopy(TestfkeyResourceDirectory, TestfkeyResourceFile, TestfkeyResourceFile)
            .ResourceCopy(ProgramDirectory, "video_writer_f_0.com", "ALPHA_F.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_e_0.com", "ALPHA_E.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_d_0.com", "ALPHA_D.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_x_6.com", "ALPHA_X.COM")
            .StartBatch(AlphaWavesScript, [keyCode], result => {
                Cell(result, 0).Should().Be(expectedAction);
                Cell(result, 3).Should().Be('X');
            }));
    }

    /// <summary>F10 is not one of the routed keys, so the Alpha Waves style script skips every payload
    /// branch and reaches FIN directly.</summary>
    /// <returns>The scenario, with TESTFKEY.COM as a resource dependency.</returns>
    private static AsmScenario AlphaWavesF10BypassesBranches() {
        return ResourceScenario("batch_alpha_waves_f10_bypasses_branches", TestfkeyDependency, run => run
            .ResourceCopy(TestfkeyResourceDirectory, TestfkeyResourceFile, TestfkeyResourceFile)
            .ResourceCopy(ProgramDirectory, "video_writer_f_0.com", "ALPHA_F.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_e_0.com", "ALPHA_E.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_d_0.com", "ALPHA_D.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_x_6.com", "ALPHA_X.COM")
            .StartBatch(AlphaWavesScript, [0x4400], result => {
                Cell(result, 0).Should().NotBe('F');
                Cell(result, 0).Should().NotBe('E');
                Cell(result, 0).Should().NotBe('D');
                Cell(result, 3).Should().Be('X');
            }));
    }

    /// <summary>ECHO keeps the leading spaces of its text when it redirects into a file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario EchoPreservesLeadingSpaces() {
        return ShellOnlyScenario("batch_echo_leading_spaces", run => run
            .StartBatch("ECHO            ALPHA WAVES > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().StartWith("           ALPHA WAVES")));
    }

    /// <summary>IF NOT ERRORLEVEL skips the command when the exit code is below the tested value.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario IfNotErrorLevelSkipsCommand() {
        return Scenario("batch_if_not_errorlevel_skips", run => run
            .ResourceCopy(ProgramDirectory, "exit_code_5.com", "RET5.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_s_0.com", "SKIP.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_p_2.com", "PASS.COM")
            .StartBatch("CALL RET5.COM\r\nIF NOT ERRORLEVEL 5 CALL SKIP.COM\r\nIF ERRORLEVEL 5 CALL PASS.COM\r\n",
                result => {
                    Cell(result, 0).Should().NotBe('S');
                    Cell(result, 1).Should().Be('P');
                }));
    }

    /// <summary>IF NOT string comparison executes the branch whose operands differ.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario IfNotStringComparisonExecutesExpectedBranch() {
        return Scenario("batch_if_not_string_comparison", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_s_0.com", "SKIP.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_n_2.com", "PASS.COM")
            .StartBatch("IF NOT \"ONE\"==\"ONE\" CALL SKIP.COM\r\nIF NOT \"ONE\"==\"TWO\" CALL PASS.COM\r\n",
                result => {
                    Cell(result, 0).Should().NotBe('S');
                    Cell(result, 1).Should().Be('N');
                }));
    }

    /// <summary>IF EXIST and IF NOT EXIST take the branch matching the presence of the tested file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario IfExistAndIfNotExistUseCorrectBranch() {
        return Scenario("batch_if_exist_and_not_exist", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_e_0.com", "EXISTS.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_m_2.com", "MISSING.COM")
            .Text("FLAG.TXT", "1")
            .StartBatch("IF EXIST FLAG.TXT CALL EXISTS.COM\r\nIF NOT EXIST FLAG.TXT CALL MISSING.COM\r\n",
                result => {
                    Cell(result, 0).Should().Be('E');
                    Cell(result, 1).Should().NotBe('M');
                }));
    }

    /// <summary>SHIFT moves the batch arguments so the second argument becomes %1.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ShiftUpdatesArguments() {
        return Scenario("batch_shift_updates_arguments", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_1_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_2_2.com", "W2.COM")
            .Text("ROUTE.BAT", "IF \"%1\"==\"ONE\" CALL W1.COM\r\nSHIFT\r\nIF \"%1\"==\"TWO\" CALL W2.COM\r\n")
            .StartBatch("CALL ROUTE.BAT ONE TWO\r\n", result => {
                Cell(result, 0).Should().Be('1');
                Cell(result, 1).Should().Be('2');
            }));
    }

    /// <summary>FOR iterates its list and CALLs a batch file once per item.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForIteratesAndCallsBatch() {
        return Scenario("batch_for_iterates", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_o_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_t_2.com", "W2.COM")
            .Text("ROUTE.BAT", "IF \"%1\"==\"ONE\" CALL W1.COM\r\nIF \"%1\"==\"TWO\" CALL W2.COM\r\n")
            .StartBatch("FOR %%I IN(ONE TWO) DO CALL ROUTE.BAT %%I\r\n", result => {
                Cell(result, 0).Should().Be('O');
                Cell(result, 1).Should().Be('T');
            }));
    }

    /// <summary>FOR accepts commas and semicolons as list delimiters.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForSupportsCommaAndSemicolonDelimiters() {
        return Scenario("batch_for_comma_semicolon_delimiters", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "W2.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_c_4.com", "W3.COM")
            .Text("ROUTE.BAT",
                "IF \"%1\"==\"ONE\" CALL W1.COM\r\nIF \"%1\"==\"TWO\" CALL W2.COM\r\nIF \"%1\"==\"THREE\" CALL W3.COM\r\n")
            .StartBatch("FOR %%I IN (ONE,TWO;THREE) DO CALL ROUTE.BAT %%I\r\n", result => {
                Cell(result, 0).Should().Be('A');
                Cell(result, 1).Should().Be('B');
                Cell(result, 2).Should().Be('C');
            }));
    }

    /// <summary>FOR accepts the equals sign as a list delimiter.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForSupportsEqualsDelimiter() {
        return Scenario("batch_for_equals_delimiter", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "W2.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_c_4.com", "W3.COM")
            .Text("ROUTE.BAT",
                "IF \"%1\"==\"ONE\" CALL W1.COM\r\nIF \"%1\"==\"TWO\" CALL W2.COM\r\nIF \"%1\"==\"THREE\" CALL W3.COM\r\n")
            .StartBatch("FOR %%I IN (ONE=TWO=THREE) DO CALL ROUTE.BAT %%I\r\n", result => {
                Cell(result, 0).Should().Be('A');
                Cell(result, 1).Should().Be('B');
                Cell(result, 2).Should().Be('C');
            }));
    }

    /// <summary>Output redirection writes the program output into the target file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario OutputRedirectionWritesToFile() {
        return Scenario("batch_output_redirection", run => run
            .ResourceCopy(ProgramDirectory, "stdout_writer_ok.com", "OUT.COM")
            .StartBatch("CALL OUT.COM > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Be("OK")));
    }

    /// <summary>ECHO keeps the spacing around its redirection operator exactly as written.</summary>
    /// <param name="identity">Stable identity of the spacing variant.</param>
    /// <param name="batchLine">The ECHO line of the batch file.</param>
    /// <param name="expectedOutput">Expected content of OUT.TXT.</param>
    /// <returns>The scenario.</returns>
    private static AsmScenario EchoSpacing(string identity, string batchLine, string expectedOutput) {
        return ShellOnlyScenario(identity, run => run
            .StartBatch(batchLine + "\r\n",
                _ => run.TextFile("OUT.TXT").Should().Be(expectedOutput)));
    }

    /// <summary>Append redirection appends to an existing output file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario AppendRedirectionAppendsToFile() {
        return Scenario("batch_append_redirection", run => run
            .ResourceCopy(ProgramDirectory, "stdout_writer_aa.com", "FIRST.COM")
            .ResourceCopy(ProgramDirectory, "stdout_writer_bb.com", "SECOND.COM")
            .StartBatch("CALL FIRST.COM > OUT.TXT\r\nCALL SECOND.COM >> OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Be("AABB")));
    }

    /// <summary>An IF line that launches a program appends its redirection exactly once: the appended redirection of
    /// the IF parse and the inherited redirection of ApplyInheritedRedirection must not both write.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario IfLineLaunchingProgramAppendsRedirectionOnce() {
        return Scenario("batch_if_line_append_redirection_once", run => run
            .Text("OUT.TXT", "FIRST\r\n")
            .ResourceCopy(ProgramDirectory, "print_dollar_string.com", "PROG.COM")
            .StartBatch("if not errorlevel 1 CALL PROG.COM >> OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Be("FIRST\r\nHello DOS",
                    "the redirection of the IF line applies exactly once to the launched program")));
    }

    /// <summary>A batch file that only runs internal commands is finished by the DOS batch engine while the program loads, so the
    /// emulation loop must not parse or execute anything at the root COMMAND.COM program area.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario InternalCommandsOnlyParseNoInstruction() {
        return ShellOnlyScenario("batch_internal_commands_only_parse_no_instruction", run => run
            .StartBatch("VER > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().NotBeEmpty(
                    "VER wrote its output through the redirection"))
            .WithEngineAssertions((_, machine) => machine.CfgCpu.ExecutionContextManager.ExecutionContextEntryPoints.Keys
                .Should().NotContain(new SegmentedAddress(DosProcessManager.CommandComSegment, 0x0100),
                    "nothing runs, so the root COMMAND.COM program area must not become an entry point")));
    }

    /// <summary>A pipe transfers the standard output of the producer into the standard input of the
    /// consumer, whatever spacing surrounds the pipe operator.</summary>
    /// <param name="identity">Stable identity of the spacing variant.</param>
    /// <param name="batchLine">The pipeline line of the batch file.</param>
    /// <returns>The scenario.</returns>
    private static AsmScenario PipeTransfersStdoutToStdin(string identity, string batchLine) {
        return Scenario(identity, run => run
            .ResourceCopy(ProgramDirectory, "stdout_writer_p.com", "PROD.COM")
            .ResourceCopy(ProgramDirectory, "stdin_to_video_writer.com", "CONS.COM")
            .StartBatch(batchLine + "\r\n",
                result => Cell(result, 0).Should().Be('P')));
    }

    /// <summary>The first segment of a pipeline accepts an input redirection of its own.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario PipelineSupportsInputRedirectionOnFirstSegment() {
        return Scenario("batch_pipe_input_first_segment", run => run
            .ResourceCopy(ProgramDirectory, "stdin_to_stdout.com", "PASS.COM")
            .ResourceCopy(ProgramDirectory, "stdin_to_video_writer.com", "CONS.COM")
            .Text("IN.TXT", "Q")
            .StartBatch("CALL PASS.COM < IN.TXT | CALL CONS.COM\r\n",
                result => Cell(result, 0).Should().Be('Q')));
    }

    /// <summary>Input redirection feeds the standard input of the called program.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario InputRedirectionFeedsStdIn() {
        return Scenario("batch_input_redirection", run => run
            .ResourceCopy(ProgramDirectory, "stdin_to_video_writer.com", "READ.COM")
            .Text("IN.TXT", "R")
            .StartBatch("CALL READ.COM < IN.TXT\r\n",
                result => Cell(result, 0).Should().Be('R')));
    }

    /// <summary>SET defines a variable that a later IF expands.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario SetUpdatesDosEnvironmentForExpansion() {
        return Scenario("batch_set_env_expansion", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_v_0.com", "WENV.COM")
            .StartBatch("SET SPICE86_BATCH_VAR=YES\r\nIF \"%SPICE86_BATCH_VAR%\"==\"YES\" CALL WENV.COM\r\n",
                result => Cell(result, 0).Should().Be('V')));
    }

    /// <summary>SET with an empty value clears the variable, so the IF expands it to nothing.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario SetEmptyAssignmentClearsVariable() {
        return Scenario("batch_set_empty_clears_env", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_c_0.com", "WCLEAR.COM")
            .StartBatch(
                "SET SPICE86_BATCH_VAR=YES\r\nSET SPICE86_BATCH_VAR=\r\nIF \"%SPICE86_BATCH_VAR%\"==\"\" CALL WCLEAR.COM\r\n",
                result => Cell(result, 0).Should().Be('C')));
    }

    /// <summary>ECHO redirects its text, including the trailing space before the operator, into a file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario EchoWritesToRedirectedFile() {
        return ShellOnlyScenario("batch_echo_redirect", run => run
            .StartBatch("ECHO HELLO > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Be("HELLO \r\n")));
    }

    /// <summary>A line with an invalid redirection operator executes nothing and creates no file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario InvalidRedirectionDoesNotExecuteCommand() {
        return ShellOnlyScenario("batch_invalid_redirect_no_file", run => run
            .StartBatch("ECHO BAD > > OUT.TXT\r\n", result => {
                run.HostFileExists("OUT.TXT").Should().BeFalse();
                AssertNoScreenRowStartsWith(result, "BAD");
            }));
    }

    /// <summary>Every invalid redirection operator combination executes nothing and creates no file.</summary>
    /// <param name="identity">Stable identity of the operator combination.</param>
    /// <param name="batchLine">The invalid line of the batch file.</param>
    /// <returns>The scenario.</returns>
    private static AsmScenario InvalidRedirectionCreatesNoOutput(string identity, string batchLine) {
        return ShellOnlyScenario(identity, run => run
            .StartBatch(batchLine + "\r\n", result => {
                run.HostFileExists("OUT.TXT").Should().BeFalse();
                AssertNoScreenRowStartsWith(result, "BAD");
            }));
    }

    private static void AssertNoScreenRowStartsWith(AsmFixtureResult result, string text) {
        string screen = ScreenText(result);
        for (int row = 0; row + 80 <= screen.Length; row += 80) {
            screen.Substring(row, 80).Trim().Should().NotStartWith(text,
                "the invalid line must not execute its command");
        }
    }

    /// <summary>With several output redirections on one line only the last target receives the output.</summary>
    /// <param name="identity">Stable identity of the spacing variant.</param>
    /// <param name="batchLine">The ECHO line of the batch file.</param>
    /// <param name="expectedOutput">Expected content of OUT2.TXT.</param>
    /// <returns>The scenario.</returns>
    private static AsmScenario MultipleOutputRedirectionsLastOneWins(string identity, string batchLine,
        string expectedOutput) {
        return ShellOnlyScenario(identity, run => run
            .StartBatch(batchLine + "\r\n", _ => {
                run.TextFile("OUT2.TXT").Should().Be(expectedOutput);
                run.HostFileExists("OUT1.TXT").Should().BeFalse();
            }));
    }

    /// <summary>With several input redirections on one line only the last source feeds the program.</summary>
    /// <param name="identity">Stable identity of the spacing variant.</param>
    /// <param name="batchLine">The pipeline line of the batch file.</param>
    /// <returns>The scenario.</returns>
    private static AsmScenario MultipleInputRedirectionsLastOneWins(string identity, string batchLine) {
        return Scenario(identity, run => run
            .ResourceCopy(ProgramDirectory, "stdin_to_video_writer.com", "READ.COM")
            .Text("IN1.TXT", "A")
            .Text("IN2.TXT", "B")
            .StartBatch(batchLine + "\r\n",
                result => Cell(result, 0).Should().Be('B')));
    }

    /// <summary>The doubled input operator also feeds the program from the last source only.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DoubleInputOperatorLastOneWins() {
        return Scenario("batch_double_input_operator", run => run
            .ResourceCopy(ProgramDirectory, "stdin_to_video_writer.com", "READ.COM")
            .Text("IN1.TXT", "X")
            .Text("IN2.TXT", "Y")
            .StartBatch("CALL READ.COM << IN1.TXT << IN2.TXT\r\n",
                result => Cell(result, 0).Should().Be('Y')));
    }

    /// <summary>An invalid redirection combination must not launch the external command it names.</summary>
    /// <param name="identity">Stable identity of the operator combination.</param>
    /// <param name="batchLine">The invalid line of the batch file.</param>
    /// <returns>The scenario.</returns>
    private static AsmScenario InvalidRedirectionLaunchesNoCommand(string identity, string batchLine) {
        return ShellOnlyScenario(identity, run => run
            .ResourceCopy(ProgramDirectory, "video_writer_z_0.com", "WRITE.COM")
            .Text("IN.TXT", "I")
            .StartBatch(batchLine + "\r\n", result => {
                Cell(result, 0).Should().NotBe('Z');
                run.HostFileExists("OUT.TXT").Should().BeFalse();
            }));
    }

    /// <summary>ECHO with no argument reports its state.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario EchoOffSetsStatusOutput() {
        return ShellOnlyScenario("batch_echo_off_status", run => run
            .StartBatch("ECHO OFF\r\nECHO > STATUS.TXT\r\n",
                _ => run.TextFile("STATUS.TXT").Should().Be("ECHO is off.\r\n")));
    }

    /// <summary>ECHO ON after ECHO OFF restores the state report.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario EchoOnAfterOffRestoresStatusOutput() {
        return ShellOnlyScenario("batch_echo_on_status", run => run
            .StartBatch("ECHO OFF\r\nECHO ON\r\nECHO > STATUS.TXT\r\n",
                _ => run.TextFile("STATUS.TXT").Should().Be("ECHO is on.\r\n")));
    }

    /// <summary>With ECHO ON every batch line is echoed before it executes, so both the command line and
    /// its output are on screen.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario EchoOnByDefaultEchoesEachLine() {
        return ShellOnlyScenario("batch_echo_on_default_echoes_lines", run => run
            .StartBatch("ECHO HELLO\r\n", result => {
                ScreenText(result).Should().Contain("ECHO HELLO",
                    "the ECHO command line itself must be echoed before execution when ECHO is ON");
                ScreenText(result).Should().Contain("HELLO", "the ECHO command output must be displayed");
                AssertHasTrimmedRow(result, "HELLO",
                    "the bare ECHO output row must appear, distinct from the echoed command line");
            }));
    }

    /// <summary>A line prefixed with @ is not echoed even when ECHO is ON, but still executes.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario AtPrefixSuppressesEchoForSingleLine() {
        return ShellOnlyScenario("batch_at_prefix_suppresses_echo", run => run
            .StartBatch("@ECHO HELLO\r\n", result => {
                ScreenText(result).Should().NotContain("ECHO HELLO", "lines prefixed with @ must not be echoed");
                ScreenText(result).Should().Contain("HELLO", "the ECHO command output must still be displayed");
            }));
    }

    /// <summary>After @ECHO OFF no later line is echoed until ECHO ON.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario EchoOffSuppressesSubsequentLineEchoes() {
        return ShellOnlyScenario("batch_echo_off_suppresses_lines", run => run
            .StartBatch("@ECHO OFF\r\nECHO HELLO\r\n", result => {
                ScreenText(result).Should().NotContain("ECHO HELLO",
                    "command lines must not be echoed while ECHO is OFF");
                ScreenText(result).Should().Contain("HELLO", "the ECHO command output must still be displayed");
            }));
    }

    /// <summary>ECHO. prints the text that follows the separator, dropping the separator itself.</summary>
    /// <param name="identity">Stable identity of the separator variant.</param>
    /// <param name="batchLine">The ECHO line of the batch file.</param>
    /// <param name="expectedOutput">Expected content of OUT.TXT.</param>
    /// <returns>The scenario.</returns>
    private static AsmScenario EchoDotSeparator(string identity, string batchLine, string expectedOutput) {
        return ShellOnlyScenario(identity, run => run
            .StartBatch(batchLine + "\r\n",
                _ => run.TextFile("OUT.TXT").Should().Be(expectedOutput)));
    }

    /// <summary>An IF with unquoted operands still compares them and executes the command.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario IfUnquotedComparisonExecutesCommand() {
        return Scenario("batch_if_unquoted_comparison", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_q_0.com", "WRITE.COM")
            .StartBatch("IF ONE==ONE CALL WRITE.COM\r\n",
                result => Cell(result, 0).Should().Be('Q')));
    }

    /// <summary>A malformed FOR statement is skipped silently and never runs its body.</summary>
    /// <param name="identity">Stable identity of the malformed variant.</param>
    /// <param name="batchLine">The malformed FOR line of the batch file.</param>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForMalformedSyntaxSkips(string identity, string batchLine) {
        return ShellOnlyScenario(identity, run => run
            .ResourceCopy(ProgramDirectory, "video_writer_z_0.com", "WRITE.COM")
            .StartBatch(batchLine + "\r\n",
                result => Cell(result, 0).Should().NotBe('Z')));
    }

    /// <summary>SET without arguments enumerates the DOS environment into the redirected file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario SetWithoutArgumentsEnumeratesEnvironment() {
        return ShellOnlyScenario("batch_set_enumerates_environment", run => run
            .StartBatch("SET MYVAR=MYVALUE\r\nSET > VARS.TXT\r\n",
                _ => run.TextFile("VARS.TXT").Should().Contain("MYVAR=MYVALUE")));
    }

    /// <summary>The exit code of a called program propagates to the IF ERRORLEVEL that follows it.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ErrorlevelPropagatesFromCalledProgram() {
        return Scenario("batch_errorlevel_propagates", run => run
            .ResourceCopy(ProgramDirectory, "exit_code_2a.com", "EXIT42.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_e_0.com", "WRITE.COM")
            .StartBatch("CALL EXIT42.COM\r\nIF ERRORLEVEL 42 CALL WRITE.COM\r\n",
                result => Cell(result, 0).Should().Be('E')));
    }

    /// <summary>CALLing a batch file keeps the outer batch context, so the lines after the call run.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CallNestedBatchPreservesContext() {
        return Scenario("batch_call_nested_batch_context", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "WRITE1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "WRITE2.COM")
            .Text("CHILD.BAT", "CALL WRITE2.COM\r\n")
            .StartBatch("CALL WRITE1.COM\r\nCALL CHILD.BAT\r\n", result => {
                Cell(result, 0).Should().Be('A');
                Cell(result, 1).Should().Be('B');
            }));
    }

    /// <summary>CALL of a label runs the subroutine and returns to the next line.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CallLabelInvokesInternalSubroutine() {
        return Scenario("batch_call_label_subroutine", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_x_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_y_2.com", "W2.COM")
            .StartBatch("CALL :MYSUB\r\nCALL W2.COM\r\n:MYSUB\r\nCALL W1.COM\r\nGOTO :EOF\r\n", result => {
                Cell(result, 0).Should().Be('X');
                Cell(result, 1).Should().Be('Y');
            }));
    }

    /// <summary>A batch subroutine may CALL another subroutine of the same file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CallLabelNestedSubroutines() {
        return Scenario("batch_call_label_nested", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "W2.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_c_4.com", "W3.COM")
            .StartBatch(
                "CALL :SUB1\r\nCALL W3.COM\r\n:SUB1\r\nCALL W1.COM\r\nCALL :SUB2\r\nGOTO :EOF\r\n:SUB2\r\nCALL W2.COM\r\nGOTO :EOF\r\n",
                result => {
                    Cell(result, 0).Should().Be('A');
                    Cell(result, 1).Should().Be('B');
                    Cell(result, 2).Should().Be('C');
                }))
            .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.BatchCallLabelNested);
    }

    /// <summary>A label subroutine may CALL another batch file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CallLabelCallsBatchFile() {
        return Scenario("batch_call_label_with_batch", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "P1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "P2.COM")
            .Text("MYSUB.BAT", "CALL P1.COM\r\nCALL P2.COM\r\n")
            .StartBatch("CALL :TESTS\r\n:TESTS\r\nCALL MYSUB.BAT\r\nGOTO :EOF\r\n", result => {
                Cell(result, 0).Should().Be('A');
                Cell(result, 1).Should().Be('B');
            }));
    }

    /// <summary>CALL of a label that does not exist returns to the next line.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CallLabelUnknownLabelReturnsToNextLine() {
        return Scenario("batch_call_label_unknown", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "W2.COM")
            .StartBatch("CALL :NOTFOUND\r\nCALL W1.COM\r\nCALL W2.COM\r\n", result => {
                Cell(result, 0).Should().Be('A');
                Cell(result, 1).Should().Be('B');
            }))
            .WithGeneratedCodeChecks(GeneratedCodeFeatureChecks.BatchCallLabelUnknown);
    }

    /// <summary>FOR expands a wildcard to the matching files and calls the route batch once per match.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForWithWildcardExpandsMatchingFiles() {
        return Scenario("batch_for_wildcard_expands", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "W2.COM")
            .Text("ALPHA.TXT", "alpha")
            .Text("BETA.TXT", "beta")
            .Text("ROUTE.BAT",
                "IF \"%1\"==\"ALPHA.TXT\" CALL W1.COM\r\nIF \"%1\"==\"BETA.TXT\" CALL W2.COM\r\n")
            .StartBatch("FOR %%I IN (*.TXT) DO CALL ROUTE.BAT %%I\r\n", result => {
                Cell(result, 0).Should().Be('A');
                Cell(result, 1).Should().Be('B');
            }));
    }

    /// <summary>FOR over a wildcard with TYPE and append redirection concatenates the matching files.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForWithWildcardTypeRedirect() {
        return ShellOnlyScenario("batch_for_wildcard_type_redirect", run => run
            .Text("A.TXT", "aaa")
            .Text("B.TXT", "bbb")
            .Text("C.DAT", "ccc")
            .StartBatch("FOR %%I IN (*.TXT) DO TYPE %%I >> OUT.TXT\r\n", _ => {
                run.HostFileExists("OUT.TXT").Should().BeTrue("FOR TYPE >> should create the output file");
                string content = run.TextFile("OUT.TXT");
                content.Should().Contain("aaa");
                content.Should().Contain("bbb");
                content.Should().NotContain("ccc");
            }));
    }

    /// <summary>The PATH command defines the search path, which a later IF expands.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario PathCommandSetsEnvironmentForExpansion() {
        return Scenario("batch_path_command_expansion", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_p_0.com", "WPATH.COM")
            .StartBatch("PATH C:\\TOOLS\r\nIF \"%PATH%\"==\"C:\\TOOLS\" CALL WPATH.COM\r\n",
                result => Cell(result, 0).Should().Be('P')));
    }

    /// <summary>PAUSE with a redirected standard input does not block and the batch continues.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario PauseContinuesWithRedirectedStdin() {
        return Scenario("batch_pause_redirected_stdin", run => run
            .Text("KEY.TXT", " ")
            .StartBatch("ECHO BEFORE> BEFORE.TXT\r\nPAUSE < KEY.TXT\r\nECHO AFTER> AFTER.TXT\r\n", _ => {
                run.HostFileExists("BEFORE.TXT").Should().BeTrue();
                run.HostFileExists("AFTER.TXT").Should().BeTrue();
            }));
    }

    /// <summary>FOR over a wildcard without matches runs nothing.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForWildcardWithoutMatchesSkips() {
        return ShellOnlyScenario("batch_for_wildcard_nomatch_skips", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_z_0.com", "WRITE.COM")
            .StartBatch("FOR %%I IN (*.DAT) DO CALL WRITE.COM\r\n",
                result => Cell(result, 0).Should().NotBe('Z')));
    }

    /// <summary>FOR accepts a list mixing wildcards and literals.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForMixesLiteralsAndWildcards() {
        return Scenario("batch_for_mixed_literals_wildcards", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_m_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_n_2.com", "W2.COM")
            .Text("DATA.TXT", "data")
            .Text("ROUTE.BAT",
                "IF \"%1\"==\"DATA.TXT\" CALL W1.COM\r\nIF \"%1\"==\"LITERAL\" CALL W2.COM\r\n")
            .StartBatch("FOR %%I IN (*.TXT LITERAL) DO CALL ROUTE.BAT %%I\r\n", result => {
                Cell(result, 0).Should().Be('M');
                Cell(result, 1).Should().Be('N');
            }));
    }

    /// <summary>A variable set in the outer batch expands inside a CALLed batch file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario VariableExpansionAcrossBatchCalls() {
        return ShellOnlyScenario("batch_variable_expansion_across_calls", run => run
            .Text("CHILD.BAT", "ECHO %SHAREDVAR% > OUTPUT.TXT\r\n")
            .StartBatch("SET SHAREDVAR=SHARED_VALUE\r\nCALL CHILD.BAT\r\n",
                _ => run.TextFile("OUTPUT.TXT").Should().Contain("SHARED_VALUE")));
    }

    /// <summary>CLS clears the screen and the batch continues with the next line.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ClsClearsScreenAndContinues() {
        return Scenario("batch_cls_clears_screen", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_x_0.com", "WRITE_X.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_y_4.com", "WRITE_Y.COM")
            .StartBatch("@ECHO OFF\r\nCALL WRITE_X.COM\r\nCLS\r\nCALL WRITE_Y.COM\r\n", result => {
                Cell(result, 0).Should().Be(' ', "CLS should have cleared the screen");
                Cell(result, 2).Should().Be('Y', "execution should continue after CLS");
            }));
    }

    /// <summary>CHOICE with the default Y,N choices maps Y to ERRORLEVEL 1.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceDefaultYnSelectsY() {
        return Scenario("batch_choice_default_yn_selects_y", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_y_0.com", "W1.COM")
            .Text("KEY.TXT", "Y")
            .StartBatch("CHOICE /C:YN < KEY.TXT\r\nIF ERRORLEVEL 1 CALL W1.COM\r\n",
                result => Cell(result, 0).Should().Be('Y')));
    }

    /// <summary>CHOICE maps N to ERRORLEVEL 2. MS-DOS IF ERRORLEVEL n tests >= n, so ERRORLEVEL 2
    /// satisfies both following tests and both commands run; the check proves the W2.COM one because
    /// later console output overwrites the early screen cells SKIP.COM writes to.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceDefaultYnSelectsN() {
        return Scenario("batch_choice_default_yn_selects_n", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_n_0.com", "W2.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_s_2.com", "SKIP.COM")
            .Text("KEY.TXT", "N")
            .StartBatch(
                "CHOICE /C:YN < KEY.TXT\r\n" +
                "IF ERRORLEVEL 2 CALL W2.COM\r\n" +
                "IF ERRORLEVEL 1 CALL SKIP.COM\r\n",
                result => Cell(result, 0).Should().Be('N')));
    }

    /// <summary>CHOICE with custom keys maps the third key to ERRORLEVEL 3.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceCustomKeysSelectsThirdOption() {
        return Scenario("batch_choice_custom_keys_third", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_3_0.com", "W3.COM")
            .Text("KEY.TXT", "C")
            .StartBatch("CHOICE /C:ABC < KEY.TXT\r\nIF ERRORLEVEL 3 CALL W3.COM\r\n",
                result => Cell(result, 0).Should().Be('3')));
    }

    /// <summary>CHOICE matches keys case-insensitively by default.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceIsCaseInsensitiveByDefault() {
        return Scenario("batch_choice_case_insensitive", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_2_0.com", "W2.COM")
            .Text("KEY.TXT", "b")
            .StartBatch("CHOICE /C:ABC < KEY.TXT\r\nIF ERRORLEVEL 2 CALL W2.COM\r\n",
                result => Cell(result, 0).Should().Be('2')));
    }

    /// <summary>CHOICE /S matches keys case-sensitively, so a lowercase key is skipped and the next
    /// keystroke selects.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceWithSFlagIsCaseSensitive() {
        return Scenario("batch_choice_case_sensitive_flag", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_1_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_2_0.com", "W2.COM")
            .StartBatch(
                "CHOICE /S /C:AB\r\n" +
                "IF ERRORLEVEL 2 W2.COM\r\n" +
                "IF ERRORLEVEL 1 W1.COM\r\n",
                new ushort[] { 0x1E61, 0x3042 },
                result => Cell(result, 0).Should().Be('2')));
    }

    /// <summary>CHOICE without a choice argument offers the default Y,N keys.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceWithoutChoiceArgumentDefaultsToYN() {
        return Scenario("batch_choice_default_choices_yn", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_1_0.com", "W1.COM")
            .Text("KEY.TXT", "Y")
            .StartBatch("CHOICE < KEY.TXT\r\nIF ERRORLEVEL 1 CALL W1.COM\r\n",
                result => Cell(result, 0).Should().Be('1')));
    }

    /// <summary>CHOICE /N suppresses the [Y,N]? prompt in the redirected output.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceWithNFlagWritesNoPrompt() {
        return Scenario("batch_choice_n_flag_prompt", run => run
            .Text("KEY.TXT", "Y")
            .StartBatch("CHOICE /N /C:YN Choose: > PROMPT.TXT < KEY.TXT\r\n",
                _ => {
                string prompt = run.TextFile("PROMPT.TXT");
                prompt.Should().NotContain("[Y,N]?");
                prompt.Should().Contain("Choose:",
                    "CHOICE /N suppresses the key list but still prints the prompt text (MS-DOS 6.22)");
            }));
    }

    /// <summary>CHOICE writes its prompt text and the default [Y,N]? suffix into the redirected output.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceWithPromptTextWritesPrompt() {
        return Scenario("batch_choice_prompt_text", run => run
            .Text("KEY.TXT", "Y")
            .StartBatch("CHOICE /C:YN Continue > PROMPT.TXT < KEY.TXT\r\n",
                _ => run.TextFile("PROMPT.TXT").Should().Contain("Continue[Y,N]?",
                    "CHOICE prints the key list directly after the prompt text, without a space (MS-DOS 6.22)")));
    }

    /// <summary>CHOICE /T with no keypress selects the timeout default.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceTimeoutSelectsDefaultOnEof() {
        return Scenario("batch_choice_timeout_default", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_t_0.com", "W1.COM")
            .StartBatch("CHOICE /C:YN /T:Y,5\r\nIF ERRORLEVEL 1 CALL W1.COM\r\n",
                result => Cell(result, 0).Should().Be('T')));
    }

    /// <summary>CHOICE /T uses the pressed key instead of the timeout default when one arrives.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceTimeoutKeypressTakesPrecedence() {
        return Scenario("batch_choice_timeout_keypress", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "WA.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "WB.COM")
            .Text("KEY.TXT", "A")
            .StartBatch(
                "CHOICE /C:AB /T:B,3 < KEY.TXT\r\n" +
                "IF ERRORLEVEL 2 CALL WB.COM\r\n" +
                "IF ERRORLEVEL 1 CALL WA.COM\r\n",
                result => Cell(result, 0).Should().Be('A')));
    }

    /// <summary>A Jill of the Jungle style menu routes the CHOICE result through an ERRORLEVEL GOTO chain
    /// to the matching game section.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario JillMenuRoutesViaErrorlevelGotoChain() {
        return Scenario("batch_jill_menu_errorlevel_goto", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_g_0.com", "GAME.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_s_2.com", "STORY.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_o_4.com", "ORDER.COM")
            .ResourceCopy(ProgramDirectory, "exit_code_0.com", "EXIT.COM")
            .Text("KEY.TXT", "2")
            .StartBatch(JillMenuScript, result => {
                Cell(result, 0).Should().NotBe('G', "should not reach GAME");
                Cell(result, 1).Should().Be('S', "should reach STORY (choice 2)");
                Cell(result, 2).Should().NotBe('O', "should not reach ORDER");
            }));
    }

    /// <summary>TYPE displays the contents of an existing file into the redirected output.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario TypeDisplaysFileContents() {
        return ShellOnlyScenario("batch_type_displays_file", run => run
            .Text("HELLO.TXT", "Hello World")
            .StartBatch("TYPE HELLO.TXT > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Be("Hello World")));
    }

    /// <summary>TYPE on a missing file reports the error instead of its content.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario TypeMissingFileWritesError() {
        return ShellOnlyScenario("batch_type_missing_file_error", run => run
            .StartBatch("TYPE NOFILE.TXT > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Contain("File not found",
                    "TYPE on a missing file should report the MS-DOS \"File not found\" error")));
    }

    /// <summary>CD without arguments prints the current directory.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CdWithoutArgsPrintsCurrentDirectory() {
        return ShellOnlyScenario("batch_cd_no_args", run => run
            .StartBatch("CD > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Trim().Should().StartWith("C:\\",
                    "CD with no args should print the current drive and directory")));
    }

    /// <summary>CD with a path changes the current directory of the batch.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CdChangesDirectory() {
        return ShellOnlyScenario("batch_cd_changes_directory", run => run
            .Folder("SUBDIR")
            .StartBatch("CD SUBDIR\r\nCD > OUT.TXT\r\n",
                _ => run.TextFile("SUBDIR/OUT.TXT").Trim().Should().Contain("SUBDIR",
                    "CD should have changed to the subdirectory")));
    }

    /// <summary>CD.. without a space navigates to the parent directory.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CdDotDotNavigatesToParent() {
        return ShellOnlyScenario("batch_cd_dotdot_parent", run => run
            .Folder("CHILD")
            .StartBatch("CD CHILD\r\nCD..\r\nCD > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Trim().Should().NotContain("CHILD",
                    "CD.. should navigate to the parent directory")));
    }

    /// <summary>CD. without a space stays in the current directory.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CdDotStaysInCurrentDirectory() {
        return ShellOnlyScenario("batch_cd_dot_stays", run => run
            .Folder("SUB")
            .StartBatch("CD SUB\r\nCD.\r\nCD > OUT.TXT\r\n",
                _ => run.TextFile("SUB/OUT.TXT").Trim().Should().Contain("SUB",
                    "CD. should stay in the current directory")));
    }

    /// <summary>CD\ without a space navigates to the root directory.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CdBackslashNavigatesToRoot() {
        return ShellOnlyScenario("batch_cd_backslash_root", run => run
            .Folder("DEEP")
            .StartBatch("CD DEEP\r\nCD\\\r\nCD > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Trim().Should().NotContain("DEEP",
                    "CD\\ should navigate to the root directory")));
    }

    /// <summary>IF string comparison is case-sensitive, matching DOS strcmp behaviour.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario IfStringComparisonIsCaseSensitive() {
        return Scenario("batch_if_string_case_sensitive", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_m_0.com", "MISS.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_e_0.com", "EXACT.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "BAD.COM")
            .StartBatch("IF hello==HELLO CALL BAD.COM\r\nIF hello==hello CALL EXACT.COM\r\n", result => {
                Cell(result, 0).Should().Be('E', "exact case match should execute");
                Cell(result, 1).Should().NotBe('B', "case-insensitive match should NOT execute");
            }));
    }

    /// <summary>IF keeps the surrounding quotes as part of the compared token.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario IfStringComparisonPreservesQuotes() {
        return Scenario("batch_if_string_preserves_quotes", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_w_0.com", "WRITE.COM")
            .StartBatch("IF \"A B\"==\"A B\" CALL WRITE.COM\r\n",
                result => Cell(result, 0).Should().Be('W')));
    }

    /// <summary>GOTO to a label that does not exist stops the batch file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario GotoMissingLabelStopsBatch() {
        return ShellOnlyScenario("batch_goto_missing_label_stops", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_n_0.com", "NEVER.COM")
            .StartBatch("GOTO NONEXIST\r\nCALL NEVER.COM\r\n",
                result => Cell(result, 0).Should().NotBe('N')));
    }

    /// <summary>TYPE stops reading at the 0x1A end of file marker.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario TypeStopsAtCtrlZEof() {
        return ShellOnlyScenario("batch_type_stops_at_ctrl_z", run => run
            .Binary("DATA.TXT", new byte[] { 0x41, 0x42, 0x1A, 0x43, 0x44 })
            .StartBatch("TYPE DATA.TXT > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Be("AB", "TYPE should stop at 0x1A EOF marker")));
    }

    /// <summary>CHOICE skips keys outside its choice set and accepts the first valid key.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceSkipsInvalidKeys() {
        return Scenario("batch_choice_skips_invalid_keys", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_2_0.com", "W2.COM")
            .Text("KEY.TXT", "XN")
            .StartBatch("CHOICE /C:YN < KEY.TXT\r\nIF ERRORLEVEL 2 CALL W2.COM\r\n",
                result => Cell(result, 0).Should().Be('2')));
    }

    /// <summary>ECHO OFF inside a CALLed batch file does not change the echo state of the outer batch.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario EchoOffInInnerBatchDoesNotAffectOuter() {
        return ShellOnlyScenario("batch_echo_off_inner_batch", run => run
            .Text("INNER.BAT", "@ECHO OFF\r\n")
            .StartBatch("ECHO ON\r\nCALL INNER.BAT\r\nECHO > STATUS.TXT\r\n",
                _ => run.TextFile("STATUS.TXT").Should().Be("ECHO is on.\r\n")));
    }

    /// <summary>The batch reader stops at the 0x1A marker, so the lines after it never run.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario BatchFileReadingStopsAtCtrlZ() {
        return Scenario("batch_reading_stops_at_ctrl_z", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_h_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_w_2.com", "W2.COM")
            .Binary("TEST.BAT", Encoding.ASCII.GetBytes(
                "CALL W1.COM\r\n" +
                "\x1a" +
                "CALL W2.COM\r\n"))
            .Run("TEST.BAT", result => {
                Cell(result, 0).Should().Be('H');
                Cell(result, 1).Should().NotBe('W');
            }));
    }

    /// <summary>EXIT terminates the current batch file, so the lines after it never run.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ExitStopsExecution() {
        return Scenario("batch_exit_stops_execution", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "W2.COM")
            .StartBatch("W1\r\nEXIT\r\nW2\r\n", result => {
                Cell(result, 0).Should().Be('A');
                Cell(result, 1).Should().NotBe('B');
            }));
    }

    /// <summary>EXIT inside a CALLed batch file stops every batch context, not only the inner file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ExitInsideCallStopsAllBatches() {
        return Scenario("batch_exit_inside_call_stops_all", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "W2.COM")
            .Text("INNER.BAT", "W1\r\nEXIT\r\n")
            .StartBatch("CALL INNER.BAT\r\nW2\r\n", result => {
                Cell(result, 0).Should().Be('A');
                Cell(result, 1).Should().NotBe('B');
            }));
    }

    /// <summary>Invoking a batch file without CALL replaces the current batch context.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario BareBatInvocationReplacesCurrentBatch() {
        return Scenario("batch_bare_bat_replaces_context", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_a_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_b_2.com", "W2.COM")
            .Text("SUB.BAT", "W1\r\n")
            .StartBatch("SUB.BAT\r\nW2\r\n", result => {
                Cell(result, 0).Should().Be('A');
                Cell(result, 1).Should().NotBe('B',
                    "bare .BAT invocation should replace current batch; W2 should not execute");
            }));
    }

    /// <summary>Invoking a missing batch file without CALL keeps the current context.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario BareMissingBatKeepsCurrentContext() {
        return Scenario("batch_bare_missing_bat_keeps_context", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_p_0.com", "PASS.COM")
            .StartBatch("MISSING.BAT\r\nCALL PASS.COM\r\n",
                result => Cell(result, 0).Should().Be('P',
                    "missing bare batch invocation should not abort remaining parent batch lines")));
    }

    /// <summary>The FOR list parser ignores a right parenthesis inside a quoted item.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForListParsesQuotedRightParenthesis() {
        return ShellOnlyScenario("batch_for_quoted_parenthesis", run => run
            .StartBatch("FOR %%I IN (\"A B\" \"C,D\" \"E;F\" \"A)B\") DO ECHO %%I>>OUT.TXT\r\n",
                _ => {
                    string output = run.TextFile("OUT.TXT");
                    output.Should().Contain("\"A B\"");
                    output.Should().Contain("\"C,D\"");
                    output.Should().Contain("\"E;F\"");
                    output.Should().Contain("A)B");
                }));
    }

    /// <summary>LH is stripped and the rest of the command line executes normally.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario LhPassesThrough() {
        return ShellOnlyScenario("batch_lh_passes_through", run => run
            .Text("SRC.TXT", "lh content")
            .StartBatch("LH TYPE SRC.TXT > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Trim().Should().Be("lh content")));
    }

    /// <summary>LOADHIGH is stripped and the rest of the command line executes normally.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario LoadhighPassesThrough() {
        return ShellOnlyScenario("batch_loadhigh_passes_through", run => run
            .Text("SRC.TXT", "loadhigh content")
            .StartBatch("LOADHIGH TYPE SRC.TXT > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Trim().Should().Be("loadhigh content")));
    }

    /// <summary>MD creates a directory that CD can then enter.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario MdCreatesDirectory() {
        return ShellOnlyScenario("batch_md_creates_directory", run => run
            .StartBatch("MD NEWDIR\r\nCD NEWDIR\r\nCD > OUT.TXT\r\n",
                _ => run.TextFile("NEWDIR/OUT.TXT").Trim().Should().Contain("NEWDIR",
                    "MD should have created the directory")));
    }

    /// <summary>MKDIR creates a directory, as an alias of MD.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario MkdirIsAliasForMd() {
        return ShellOnlyScenario("batch_mkdir_alias", run => run
            .StartBatch("MKDIR SUBDIR\r\nCD SUBDIR\r\nCD > OUT.TXT\r\n",
                _ => run.TextFile("SUBDIR/OUT.TXT").Trim().Should().Contain("SUBDIR")));
    }

    /// <summary>MD on an existing directory reports an error.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario MdOnExistingDirectoryPrintsError() {
        return ShellOnlyScenario("batch_md_existing_error", run => run
            .Folder("EXISTING")
            .StartBatch("MD EXISTING > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Contain("Unable to create directory",
                    "MD on an existing directory should report the MS-DOS \"Unable to create directory\" error")));
    }

    /// <summary>RD removes an empty directory.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario RdRemovesEmptyDirectory() {
        return ShellOnlyScenario("batch_rd_removes_directory", run => run
            .Folder("TODEL")
            .StartBatch("RD TODEL\r\n",
                _ => run.HostDirectoryExists("TODEL").Should().BeFalse("RD should remove the empty directory")));
    }

    /// <summary>RMDIR removes an empty directory, as an alias of RD.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario RmdirIsAliasForRd() {
        return ShellOnlyScenario("batch_rmdir_alias", run => run
            .Folder("GONE")
            .StartBatch("RMDIR GONE\r\n",
                _ => run.HostDirectoryExists("GONE").Should().BeFalse()));
    }

    /// <summary>RD on a directory that does not exist reports an error.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario RdOnMissingDirectoryPrintsError() {
        return ShellOnlyScenario("batch_rd_missing_error", run => run
            .StartBatch("RD NOPE > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Contain("Invalid path, not directory, or directory not empty",
                    "RD on a non-existent directory should report the MS-DOS \"Invalid path, not directory, or directory not empty\" error")));
    }

    /// <summary>DEL removes a single file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DelRemovesSingleFile() {
        return ShellOnlyScenario("batch_del_single_file", run => run
            .Text("KILL.TXT", "doomed")
            .StartBatch("DEL KILL.TXT\r\n",
                _ => run.HostFileExists("KILL.TXT").Should().BeFalse("DEL should remove the specified file")));
    }

    /// <summary>ERASE removes a single file, as an alias of DEL.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario EraseIsAliasForDel() {
        return ShellOnlyScenario("batch_erase_alias", run => run
            .Text("GONE.TXT", "bye")
            .StartBatch("ERASE GONE.TXT\r\n",
                _ => run.HostFileExists("GONE.TXT").Should().BeFalse()));
    }

    /// <summary>DEL with a wildcard removes every matching file and keeps the others.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DelWildcardRemovesMatchingFiles() {
        return ShellOnlyScenario("batch_del_wildcard", run => run
            .Text("A.TMP", "a")
            .Text("B.TMP", "b")
            .Text("KEEP.TXT", "keep")
            .StartBatch("DEL *.TMP\r\n", _ => {
                run.HostFileExists("A.TMP").Should().BeFalse();
                run.HostFileExists("B.TMP").Should().BeFalse();
                run.HostFileExists("KEEP.TXT").Should().BeTrue("DEL *.TMP should not remove .TXT files");
            }));
    }

    /// <summary>DEL on a missing file reports the error.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DelOnMissingFilePrintsError() {
        return ShellOnlyScenario("batch_del_missing_error", run => run
            .StartBatch("DEL NOFILE.TXT > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Trim().Should().Contain("File not found",
                    "DEL on a missing file should report the MS-DOS \"File not found\" error")));
    }

    /// <summary>DEL with a wildcard removes the matching files and leaves directories alone.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DelSkipsDirectories() {
        return ShellOnlyScenario("batch_del_skips_directories", run => run
            .Folder("SUBDIR")
            .Text("FILE.TXT", "file")
            .StartBatch("DEL *.TXT\r\n", _ => {
                run.HostDirectoryExists("SUBDIR").Should().BeTrue("DEL should not remove directories");
                run.HostFileExists("FILE.TXT").Should().BeFalse("DEL *.TXT should remove the .TXT file");
            }));
    }

    /// <summary>DEL skips read-only files and removes the writable ones.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DelSkipsReadonlyFiles() {
        return ShellOnlyScenario("batch_del_skips_readonly", run => {
            run.Text("LOCKED.TXT", "protected");
            File.SetAttributes(run.PathOf("LOCKED.TXT"), FileAttributes.ReadOnly);
            return run
                .Text("NORMAL.TXT", "deletable")
                .StartBatch("DEL *.TXT\r\n", _ => {
                    run.HostFileExists("LOCKED.TXT").Should().BeTrue("DEL should skip read-only files");
                    run.HostFileExists("NORMAL.TXT").Should().BeFalse("DEL should remove normal files");
                });
        });
    }

    /// <summary>REN renames a single file, keeping its content.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario RenRenamesSingleFile() {
        return ShellOnlyScenario("batch_ren_single_file", run => run
            .Text("OLD.TXT", "content")
            .StartBatch("REN OLD.TXT NEW.TXT\r\n", _ => {
                run.HostFileExists("OLD.TXT").Should().BeFalse();
                run.HostFileExists("NEW.TXT").Should().BeTrue();
                run.TextFile("NEW.TXT").Should().Be("content");
            }));
    }

    /// <summary>RENAME renames a single file, as an alias of REN.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario RenameIsAliasForRen() {
        return ShellOnlyScenario("batch_rename_alias", run => run
            .Text("A.TXT", "data")
            .StartBatch("RENAME A.TXT B.TXT\r\n", _ => {
                run.HostFileExists("A.TXT").Should().BeFalse();
                run.HostFileExists("B.TXT").Should().BeTrue();
            }));
    }

    /// <summary>REN on a source file that does not exist reports an error.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario RenOnMissingFilePrintsError() {
        return ShellOnlyScenario("batch_ren_missing_error", run => run
            .StartBatch("REN NOFILE.TXT NEW.TXT > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Contain("File not found",
                    "REN on a missing file should report the MS-DOS \"File not found\" error")));
    }

    /// <summary>REN without a target name reports a syntax error.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario RenWithoutTargetPrintsError() {
        return ShellOnlyScenario("batch_ren_missing_target", run => run
            .Text("FILE.TXT", "data")
            .StartBatch("REN FILE.TXT > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Contain("Required parameter missing",
                    "REN with missing target should report the MS-DOS \"Required parameter missing\" error")));
    }

    /// <summary>REN with wildcard source and target renames every matching file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario RenWildcardSourceAndTarget() {
        return ShellOnlyScenario("batch_ren_wildcard", run => run
            .Text("A.TXT", "aaa")
            .Text("B.TXT", "bbb")
            .Text("C.DAT", "ccc")
            .StartBatch("REN *.TXT *.BAK\r\n", _ => {
                run.HostFileExists("A.TXT").Should().BeFalse();
                run.HostFileExists("A.BAK").Should().BeTrue();
                run.HostFileExists("B.TXT").Should().BeFalse();
                run.HostFileExists("B.BAK").Should().BeTrue();
                run.HostFileExists("C.DAT").Should().BeTrue("non-matching file should remain");
            }));
    }

    /// <summary>REN with a wildcard that matches nothing does nothing and the batch continues.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario RenWildcardWithoutMatches() {
        return ShellOnlyScenario("batch_ren_wildcard_no_matches", run => run
            .Text("DATA.DAT", "data")
            .StartBatch("REN *.TXT *.BAK\r\nECHO DONE > DONE.TXT\r\n", _ => {
                run.HostFileExists("DONE.TXT").Should().BeTrue("batch should continue");
                run.HostFileExists("DATA.DAT").Should().BeTrue();
            }));
    }

    /// <summary>VOL with a drive argument prints the volume information of that drive.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario VolWithDriveArgument() {
        return ShellOnlyScenario("batch_vol_drive_argument", run => run
            .StartBatch("VOL C: > VOL.TXT\r\n",
                _ => run.TextFile("VOL.TXT").ToUpperInvariant().Should().Contain("VOLUME IN DRIVE C IS SPICE86",
                    "VOL C: should print the Spice86 drive label of drive C")));
    }

    /// <summary>FOR over a wildcard deletes every matching file and keeps the others.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForWildcardExpansionDeletesMatchingFiles() {
        return ShellOnlyScenario("batch_for_wildcard_del", run => run
            .Text("A.TXT", "aaa")
            .Text("B.TXT", "bbb")
            .Text("C.TXT", "ccc")
            .Text("SKIP.DAT", "nope")
            .StartBatch("FOR %%I IN (*.TXT) DO DEL %%I\r\n", _ => {
                run.HostFileExists("A.TXT").Should().BeFalse("FOR should have expanded *.TXT and deleted A.TXT");
                run.HostFileExists("B.TXT").Should().BeFalse("FOR should have expanded *.TXT and deleted B.TXT");
                run.HostFileExists("C.TXT").Should().BeFalse("FOR should have expanded *.TXT and deleted C.TXT");
                run.HostFileExists("SKIP.DAT").Should().BeTrue("SKIP.DAT should not match *.TXT");
            }));
    }

    /// <summary>FOR over a wildcard without matches executes nothing, creates no output file and lets the
    /// batch continue.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForWildcardWithoutTypeMatchesCreatesNoOutput() {
        return ShellOnlyScenario("batch_for_wildcard_no_matches_type", run => run
            .Text("SKIP.DAT", "data")
            .StartBatch("FOR %%I IN (*.TXT) DO TYPE %%I >> OUT.TXT\r\nECHO DONE > DONE.TXT\r\n", _ => {
                run.TextFile("DONE.TXT").Trim().Should().Be("DONE");
                run.HostFileExists("OUT.TXT").Should().BeFalse();
            }));
    }

    /// <summary>DIR lists the files of the current directory with their names.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DirListsFiles() {
        return ShellOnlyScenario("batch_dir_lists_files", run => run
            .Text("HELLO.TXT", "Hello World")
            .StartBatch("DIR > OUT.TXT\r\n", _ => {
                string output = run.TextFile("OUT.TXT").ToUpperInvariant();
                OutputLines(output).Should().Contain(
                    line => line.Contains("HELLO") && line.Contains("TXT"),
                    "MS-DOS DIR prints the name and the extension in separate columns of one line");
            }));
    }

    /// <summary>DIR /B prints the bare file names, one per line, without duplicating an entry.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DirBareFormat() {
        return ShellOnlyScenario("batch_dir_bare_format", run => run
            .Text("A.TXT", "a")
            .Text("B.DAT", "b")
            .StartBatch("DIR /B > OUT.TXT\r\n", _ => {
                string[] lines = OutputLines(run.TextFile("OUT.TXT"));
                lines.Should().Contain(line => line.Contains("A.TXT", StringComparison.OrdinalIgnoreCase));
                lines.Should().Contain(line => line.Contains("B.DAT", StringComparison.OrdinalIgnoreCase));
                lines.Count(line => string.Equals(line, "A.TXT", StringComparison.OrdinalIgnoreCase)).Should().Be(1,
                    "DIR /B should not duplicate the first matching entry");
                lines.Count(line => string.Equals(line, "B.DAT", StringComparison.OrdinalIgnoreCase)).Should().Be(1,
                    "DIR /B should not duplicate entries");
            }));
    }

    /// <summary>DIR with a file pattern lists only the matching files.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DirWithPattern() {
        return ShellOnlyScenario("batch_dir_with_pattern", run => run
            .Text("A.TXT", "a")
            .Text("B.TXT", "b")
            .Text("C.DAT", "c")
            .StartBatch("DIR /B *.TXT > OUT.TXT\r\n", _ => {
                string output = run.TextFile("OUT.TXT").ToUpperInvariant();
                output.Should().Contain("A.TXT");
                output.Should().Contain("B.TXT");
                output.Should().NotContain("C.DAT");
            }));
    }

    /// <summary>COPY copies one file to a new name.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CopySingleFile() {
        return ShellOnlyScenario("batch_copy_single_file", run => run
            .Text("SRC.TXT", "hello copy")
            .StartBatch("COPY SRC.TXT DST.TXT\r\n",
                _ => run.TextFile("DST.TXT").Should().Be("hello copy")));
    }

    /// <summary>COPY with a wildcard copies every matching file into the target directory.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CopyWildcard() {
        return ShellOnlyScenario("batch_copy_wildcard", run => run
            .Folder("SUB")
            .Text("A.TXT", "aaa")
            .Text("B.TXT", "bbb")
            .Text("C.DAT", "ccc")
            .StartBatch("COPY *.TXT SUB > COPYLOG.LOG\r\n", _ => {
                run.TextFile("SUB/A.TXT").Should().Be("aaa");
                run.TextFile("SUB/B.TXT").Should().Be("bbb");
                run.HostFileExists("SUB/C.DAT").Should().BeFalse();
                run.TextFile("COPYLOG.LOG").Should().Contain("2 file(s) copied");
            }));
    }

    /// <summary>COPY accepts the /Y and /V switches.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CopySwitchesAreAccepted() {
        return ShellOnlyScenario("batch_copy_switches", run => run
            .Text("SRC.TXT", "copy switches")
            .StartBatch("COPY /Y /V SRC.TXT DST.TXT\r\n",
                _ => run.TextFile("DST.TXT").Should().Be("copy switches")));
    }

    /// <summary>COPY of a missing source reports an error and creates no destination file.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CopyOfMissingSource() {
        return ShellOnlyScenario("batch_copy_missing_source", run => run
            .StartBatch("COPY NOSRC.TXT DST.TXT > OUT.TXT\r\n", _ => {
                run.TextFile("OUT.TXT").Should().Contain("File not found",
                    "COPY of missing file should report the MS-DOS \"File not found\" error");
                run.HostFileExists("DST.TXT").Should().BeFalse();
            }));
    }

    /// <summary>COPY of one file into a directory places the copy inside it.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CopySingleFileToDirectory() {
        return ShellOnlyScenario("batch_copy_to_directory", run => run
            .Folder("DEST")
            .Text("SRC.TXT", "hello dir copy")
            .StartBatch("COPY SRC.TXT DEST\r\n", _ => {
                run.HostFileExists("DEST/SRC.TXT").Should().BeTrue(
                    "COPY to a directory should place the file inside it");
                run.TextFile("DEST/SRC.TXT").Should().Be("hello dir copy");
            }));
    }

    /// <summary>DATE /T prints a date string.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DatePrintsDate() {
        return ShellOnlyScenario("batch_date_prints", run => run
            .StartBatch("DATE /T > OUT.TXT\r\n", _ => {
                string output = run.TextFile("OUT.TXT").Trim();
                output.Should().Be("01-01-1980",
                    "the run clock starts at the fixed 1980-01-01 test start time and less than a day of emulated time passes");
            }));
    }

    /// <summary>DATE with a value changes the date the following DATE /T prints.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DateSetValueChangesDisplayedDate() {
        return ShellOnlyScenario("batch_date_set_value", run => run
            .StartBatch("DATE 02-29-2024\r\nDATE /T > OUT.TXT\r\n", _ => {
                string output = run.TextFile("OUT.TXT").Trim();
                output.Should().Contain("2024");
                output.Should().Contain("02-29");
            }));
    }

    /// <summary>DATE with a value changes the date INT 21h function 2Ah reads back.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DateSetValueThenInt21ReadsNewDate() {
        return Scenario("batch_date_set_int21", run => run
            .ResourceCopy(ProgramDirectory, "write_date_to_stdout.com", "WRDATE.COM")
            .StartBatch("DATE 02-29-2024\r\nCALL WRDATE.COM > OUT.BIN\r\n", _ => {
                byte[] output = File.ReadAllBytes(run.PathOf("OUT.BIN"));
                output.Should().HaveCount(5);
                int year = output[0] | (output[1] << 8);
                year.Should().Be(2024, "INT 21h function 2Ah returns the year in CX");
                output[2].Should().Be(29, "INT 21h function 2Ah returns the day in DL");
                output[3].Should().Be(2, "INT 21h function 2Ah returns the month in DH");
                output[4].Should().Be(4, "2024-02-29 is a Thursday, DOS day of week 4");
            }));
    }

    /// <summary>DATE with a year before 1980 prints Invalid date and the date does not change.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DateInvalidYearPrintsInvalidDateAndChangesNothing() {
        return ShellOnlyScenario("batch_date_invalid_year", run => run
            .StartBatch("DATE 01-01-1979 > OUT.TXT\r\nDATE /T > OUT2.TXT\r\n", _ => {
                run.TextFile("OUT.TXT").Should().Contain("Invalid date",
                    "DOS accepts only the years 1980 to 2099");
                run.TextFile("OUT2.TXT").Trim().Should().Be("01-01-1980",
                    "the rejected date changes nothing, the clock stays at the fixed test start time");
            }));
    }

    /// <summary>DATE /H is not a DOS option: it is rejected like any unknown argument.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DateSlashHIsRejectedLikeAnUnknownArgument() {
        return ShellOnlyScenario("batch_date_slash_h_rejected", run => run
            .StartBatch("DATE /H > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Contain("Invalid date")));
    }

    /// <summary>TIME /T prints a time string with hour and minute.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario TimePrintsTime() {
        return ShellOnlyScenario("batch_time_prints", run => run
            .StartBatch("TIME /T > OUT.TXT\r\n", _ => {
                string output = run.TextFile("OUT.TXT").Trim();
                output.Should().MatchRegex(@"^00:00:\d\d$",
                    "the run clock starts at the fixed 1980-01-01 midnight test start time and less than a minute of emulated time passes");
            }));
    }

    /// <summary>TIME with a value changes the time the following TIME /T prints.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario TimeSetValueChangesDisplayedTime() {
        return ShellOnlyScenario("batch_time_set_value", run => run
            .StartBatch("TIME 13:14:15\r\nTIME /T > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Trim().Should().Contain("13:14:15")));
    }

    /// <summary>TIME with a value changes the time INT 21h function 2Ch reads back.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario TimeSetValueThenInt21ReadsNewTime() {
        return Scenario("batch_time_set_int21", run => run
            .ResourceCopy(ProgramDirectory, "write_time_to_stdout.com", "WRTIME.COM")
            .StartBatch("TIME 13:14:15\r\nCALL WRTIME.COM > OUT.BIN\r\n", _ => {
                byte[] output = File.ReadAllBytes(run.PathOf("OUT.BIN"));
                output.Should().HaveCount(4);
                output[1].Should().Be(13, "INT 21h function 2Ch returns the hour in CH");
                output[0].Should().Be(14, "INT 21h function 2Ch returns the minute in CL");
                output[3].Should().BeInRange(15, 25,
                    "the time keeps advancing from the set value while the batch finishes");
            }));
    }

    /// <summary>TIME with an hour TimeSpan accepts but DOS rejects prints Invalid time.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario TimeInvalidHourPrintsInvalidTime() {
        return ShellOnlyScenario("batch_time_invalid_hour", run => run
            .StartBatch("TIME 25:00:00 > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Contain("Invalid time",
                    "DOS accepts only the hours 0 to 23")));
    }

    /// <summary>TIME /H is not a DOS option: it is rejected like any unknown argument.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario TimeSlashHIsRejectedLikeAnUnknownArgument() {
        return ShellOnlyScenario("batch_time_slash_h_rejected", run => run
            .StartBatch("TIME /H > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").Should().Contain("Invalid time")));
    }

    /// <summary>VER prints a version string.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario VerPrintsVersion() {
        return ShellOnlyScenario("batch_ver_prints", run => run
            .StartBatch("VER > OUT.TXT\r\n",
                _ => {
                string version = run.TextFile("OUT.TXT").Trim();
                version.Should().MatchRegex(@"\d+\.\d+", "VER should print a DOS version number");
                version.Should().Contain("5.00",
                    "INT 21h AH=30h reports version 5.0 (DosInt21Handler.ReadDosVersion), formatted as major.minor with two digits");
            }));
    }

    /// <summary>VOL prints the volume label of the current drive.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario VolPrintsVolumeLabel() {
        return ShellOnlyScenario("batch_vol_prints_label", run => run
            .StartBatch("VOL > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").ToUpperInvariant().Should().Contain("VOLUME IN DRIVE C IS SPICE86",
                    "VOL should print the Spice86 drive label of the current drive")));
    }

    /// <summary>VOL on a mounted CD-ROM drive prints the label of the mounted media.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario VolOnMountedCdDrivePrintsMediaLabel() {
        return ShellOnlyScenario("batch_vol_cdrom_label", run => {
            string cdRoot = run.PathOf("MYDISC");
            run.Folder("MYDISC");
            return run.StartBatch(
                $"MOUNT D \"{cdRoot}\" -t cdrom\r\n" +
                "D:\r\n" +
                "VOL > C:\\OUT.TXT\r\n",
                _ => {
                    string output = run.TextFile("OUT.TXT").ToUpperInvariant();
                    output.Should().Contain("VOLUME IN DRIVE D IS MYDISC",
                        "VOL on a mounted CD drive should print the mounted media label, not the default drive placeholder label");
                });
        });
    }

    /// <summary>MOUNT of the same drive letter remounts the drive: the MSCDEX registration of the
    /// first mount survives, so a DOS program querying the MSCDEX drive count still sees the CD drive
    /// after the remount.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario MountRemountPreservesMscdexRegistration() {
        return Scenario("batch_mount_remount_preserves_mscdex_drive", run => run
            .ResourceCopy(ProgramDirectory, "mscdex_drive_count.com", "PROBE.COM")
            .Folder("DISC1")
            .Folder("DISC2")
            .StartBatch(
                $"MOUNT D \"{run.PathOf("DISC1")}\" -t cdrom\r\n" +
                "PROBE.COM > FIRST.BIN\r\n" +
                $"MOUNT D \"{run.PathOf("DISC2")}\" -t cdrom\r\n" +
                "PROBE.COM > SECOND.BIN\r\n",
                _ => {
                    File.ReadAllBytes(run.PathOf("FIRST.BIN"))[0].Should().Be(1,
                        "after the first MOUNT, MSCDEX reports one CD drive");
                    File.ReadAllBytes(run.PathOf("SECOND.BIN"))[0].Should().Be(1,
                        "remounting the same drive letter must keep the MSCDEX registration");
                }));
    }

    /// <summary>DATE /? prints its usage text.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DateHelpSwitchPrintsUsage() {
        return ShellOnlyScenario("batch_date_help", run => run
            .StartBatch("DATE /? > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").ToUpperInvariant().Should().Contain("DATE [",
                    "the MS-DOS usage syntax line starts with the command and its bracketed parameters")));
    }

    /// <summary>TIME /? prints its usage text.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario TimeHelpSwitchPrintsUsage() {
        return ShellOnlyScenario("batch_time_help", run => run
            .StartBatch("TIME /? > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").ToUpperInvariant().Should().Contain("TIME [",
                    "the MS-DOS usage syntax line starts with the command and its bracketed parameters")));
    }

    /// <summary>DIR /B /AD lists the directories only.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DirAdListsDirectoriesOnly() {
        return ShellOnlyScenario("batch_dir_ad_directories", run => run
            .Folder("SUBDIR")
            .Text("FILE.TXT", "x")
            .StartBatch("DIR /B /AD > OUT.TXT\r\n", _ => {
                string output = run.TextFile("OUT.TXT").ToUpperInvariant();
                output.Should().Contain("SUBDIR");
                output.Should().NotContain("FILE.TXT");
            }));
    }

    /// <summary>DIR /B /A-D lists the files only.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DirAMinusDListsFilesOnly() {
        return ShellOnlyScenario("batch_dir_a_minus_d_files", run => run
            .Folder("SUBDIR")
            .Text("FILE.TXT", "x")
            .StartBatch("DIR /B /A-D > OUT.TXT\r\n", _ => {
                string output = run.TextFile("OUT.TXT").ToUpperInvariant();
                output.Should().Contain("FILE.TXT");
                output.Should().NotContain("SUBDIR");
            }));
    }

    /// <summary>DIR /B /ON sorts the listed names by ascending name.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DirOnSortsByNameAscending() {
        return ShellOnlyScenario("batch_dir_sort_on", run => run
            .Text("B.TXT", "b")
            .Text("A.TXT", "a")
            .StartBatch("DIR /B /ON *.TXT > OUT.TXT\r\n", _ => {
                string[] lines = OutputLines(run.TextFile("OUT.TXT"));
                int aIndex = Array.FindIndex(lines, line => line.Equals("A.TXT", StringComparison.OrdinalIgnoreCase));
                int bIndex = Array.FindIndex(lines, line => line.Equals("B.TXT", StringComparison.OrdinalIgnoreCase));
                aIndex.Should().BeGreaterThanOrEqualTo(0);
                bIndex.Should().BeGreaterThanOrEqualTo(0);
                aIndex.Should().BeLessThan(bIndex);
            }));
    }

    /// <summary>DIR /B /O-N sorts the listed names by descending name.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DirOMinusNSortsByNameDescending() {
        return ShellOnlyScenario("batch_dir_sort_o_minus_n", run => run
            .Text("B.TXT", "b")
            .Text("A.TXT", "a")
            .StartBatch("DIR /B /O-N *.TXT > OUT.TXT\r\n", _ => {
                string[] lines = OutputLines(run.TextFile("OUT.TXT"));
                int aIndex = Array.FindIndex(lines, line => line.Equals("A.TXT", StringComparison.OrdinalIgnoreCase));
                int bIndex = Array.FindIndex(lines, line => line.Equals("B.TXT", StringComparison.OrdinalIgnoreCase));
                aIndex.Should().BeGreaterThanOrEqualTo(0);
                bIndex.Should().BeGreaterThanOrEqualTo(0);
                bIndex.Should().BeLessThan(aIndex);
            }));
    }

    /// <summary>SET /P reports that the prompt option is unsupported.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario SetPromptOptionPrintsUnsupportedMessage() {
        return ShellOnlyScenario("batch_set_prompt_unsupported", run => run
            .StartBatch("SET /P MYVAR=QUESTION? > OUT.TXT\r\n",
                _ => run.TextFile("OUT.TXT").ToUpperInvariant().Should().Contain("UNSUPPORTED")));
    }

    /// <summary>FOR over a bare star matches every file, whatever its extension.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ForBareStarMatchesAllFiles() {
        return ShellOnlyScenario("batch_for_bare_star", run => run
            .Text("A.TXT", "aaa")
            .Text("B.DAT", "bbb")
            .StartBatch("FOR %%I IN (*) DO TYPE %%I >> OUT.TXT\r\n", _ => {
                run.HostFileExists("OUT.TXT").Should().BeTrue("FOR with bare * should match files");
                string content = run.TextFile("OUT.TXT");
                content.Should().Contain("aaa", "bare * must match .TXT files");
                content.Should().Contain("bbb", "bare * must match .DAT files");
            }));
    }

    /// <summary>A batch file found through the PATH search is executed from the current directory.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario PathSearchFindsExternalBat() {
        return ShellOnlyScenario("batch_path_search_finds_bat", run => run
            .TextIn("TOOLS", "TOOL.BAT", "ECHO FOUND > RESULT.TXT\r\n")
            .StartBatch("PATH C:\\TOOLS\r\nTOOL\r\n",
                _ => run.HostFileExists("RESULT.TXT").Should().BeTrue(
                    "TOOL.BAT in PATH directory should be found and executed")));
    }

    /// <summary>MOVE renames a file inside its directory.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario MoveRenamesFileInSameDirectory() {
        return ShellOnlyScenario("batch_move_rename", run => run
            .Text("SRC.TXT", "hello")
            .StartBatch("MOVE SRC.TXT DST.TXT\r\n", _ => {
                run.HostFileExists("SRC.TXT").Should().BeFalse("MOVE should remove the source file");
                run.TextFile("DST.TXT").Should().Be("hello", "MOVE should create destination with source content");
            }));
    }

    /// <summary>MOVE places a file inside a directory when the destination is a directory.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario MoveFileIntoSubdirectory() {
        return ShellOnlyScenario("batch_move_to_directory", run => run
            .Text("DATA.TXT", "payload")
            .Folder("SUB")
            .StartBatch("MOVE DATA.TXT SUB\r\n", _ => {
                run.HostFileExists("DATA.TXT").Should().BeFalse("MOVE should remove the source file");
                run.TextFile("SUB/DATA.TXT").Should().Be("payload", "MOVE should place the file in the target directory");
            }));
    }

    /// <summary>MOVE with a wildcard moves every matching file into the target directory.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario MoveWildcardIntoDirectory() {
        return ShellOnlyScenario("batch_move_wildcard", run => run
            .Text("A.TXT", "aaa")
            .Text("B.TXT", "bbb")
            .Text("KEEP.DAT", "keep")
            .Folder("DEST")
            .StartBatch("MOVE *.TXT DEST\r\n", _ => {
                run.HostFileExists("A.TXT").Should().BeFalse("source A.TXT should be removed");
                run.HostFileExists("B.TXT").Should().BeFalse("source B.TXT should be removed");
                run.HostFileExists("KEEP.DAT").Should().BeTrue("non-matching file should remain");
                run.TextFile("DEST/A.TXT").Should().Be("aaa");
                run.TextFile("DEST/B.TXT").Should().Be("bbb");
            }));
    }

    /// <summary>MOVE of a missing file reports the error and the batch continues.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario MoveOnMissingSourceContinues() {
        return ShellOnlyScenario("batch_move_missing_source", run => run
            .StartBatch("MOVE NOPE.TXT DEST.TXT\r\nECHO OK > DONE.TXT\r\n",
                result => {
                run.HostFileExists("DONE.TXT").Should().BeTrue(
                    "batch should continue after MOVE fails on a missing file");
                ScreenText(result).Should().Contain("File not found",
                    "MOVE of a missing file reports the MS-DOS 6.22 error");
            }));
    }

    /// <summary>COPY with a plus sign concatenates two files.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CopyConcatenatesTwoFiles() {
        return ShellOnlyScenario("batch_copy_concat_two", run => run
            .Text("A.TXT", "Hello")
            .Text("B.TXT", "World")
            .StartBatch("COPY A.TXT+B.TXT COMBO.TXT\r\n",
                _ => run.TextFile("COMBO.TXT").Should().Be("HelloWorld",
                    "COPY with + should concatenate file contents")));
    }

    /// <summary>COPY with plus signs concatenates three files in order.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario CopyConcatenatesThreeFiles() {
        return ShellOnlyScenario("batch_copy_concat_three", run => run
            .Text("X.TXT", "One")
            .Text("Y.TXT", "Two")
            .Text("Z.TXT", "Three")
            .StartBatch("COPY X.TXT+Y.TXT+Z.TXT ALL.TXT\r\n",
                _ => run.TextFile("ALL.TXT").Should().Be("OneTwoThree",
                    "COPY with + should concatenate all source files in order")));
    }

    /// <summary>Creating a file through a redirection resolves the parent directory case-insensitively,
    /// so a DOS path of SUB writes into the host directory named Sub.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario RedirectCreatesFileInCaseMismatchedSubdirectory() {
        return ShellOnlyScenario("batch_redirect_case_mismatched_subdir", run => run
            .Folder("Sub")
            .StartBatch("ECHO hello > SUB\\OUT.TXT\r\n", _ => {
                run.HostFileExists("Sub/OUT.TXT").Should().BeTrue(
                    "CreateFileUsingHandle must resolve directory case-insensitively");
                run.TextFile("Sub/OUT.TXT").Trim().Should().Be("hello");
            }));
    }

    /// <summary>DELETE removes a file, as a registered alias of DEL.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario DeleteIsAliasForDel() {
        return ShellOnlyScenario("batch_delete_alias", run => run
            .Text("VICTIM.TXT", "bye")
            .StartBatch("DELETE VICTIM.TXT\r\n",
                _ => run.HostFileExists("VICTIM.TXT").Should().BeFalse(
                    "DELETE should work as an alias for DEL")));
    }

    /// <summary>The jillep.bat of the Jill of the Jungle GOG edition: a CHOICE with mixed switches and
    /// prompt text dispatches to the labeled EXE stub of the selected game.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario JillOfTheJungleChoiceDispatchesToExeStub() {
        return Scenario("batch_jill_choice_dispatches_exe", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_1_0.com", "JILL1.EXE")
            .ResourceCopy(ProgramDirectory, "video_writer_2_0.com", "JILL2.EXE")
            .ResourceCopy(ProgramDirectory, "video_writer_3_0.com", "JILL3.EXE")
            .Text("KEY.TXT", "3")
            .Text("JILLEP.BAT", JillOfTheJungleScript)
            .Run("JILLEP.BAT",
                result => Cell(result, 0).Should().Be('3')));
    }

    /// <summary>CHOICE /c without a colon parses its choice keys, as real world batch files use it.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceWithoutColonParsesChoiceKeys() {
        return Scenario("batch_choice_without_colon", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_2_0.com", "W2.COM")
            .Text("KEY.TXT", "2")
            .StartBatch("CHOICE /c123 < KEY.TXT\r\nIF ERRORLEVEL 2 CALL W2.COM\r\n",
                result => Cell(result, 0).Should().Be('2')));
    }

    /// <summary>CHOICE /n after the prompt text still suppresses the default [Y,N]? suffix.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceNFlagAfterTextSuppressesPrompt() {
        return Scenario("batch_choice_n_after_text", run => run
            .Text("KEY.TXT", "Y")
            .StartBatch("CHOICE /C:YN Pick one /n > PROMPT.TXT < KEY.TXT\r\n", _ => {
                string prompt = run.TextFile("PROMPT.TXT");
                prompt.Should().NotContain("[Y,N]?");
                prompt.Should().Contain("Pick one");
            }));
    }

    /// <summary>CHOICE with a preloaded keystroke reads the key from the emulation loop and sets the
    /// ERRORLEVEL the following IF dispatches on.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ChoiceWithPreloadedKeySetsErrorlevel() {
        return Scenario("batch_choice_preloaded_key", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_1_0.com", "W1.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_2_0.com", "W2.COM")
            .StartBatch(
                "CHOICE /C:AB\r\n" +
                "IF ERRORLEVEL 2 W2.COM\r\n" +
                "IF ERRORLEVEL 1 W1.COM\r\n",
                new ushort[] { 0x3042 },
                result => Cell(result, 0).Should().Be('2')));
    }

    /// <summary>PAUSE with a preloaded keystroke consumes the key and the batch continues.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario PauseWithPreloadedKeyContinues() {
        return Scenario("batch_pause_preloaded_key", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_p_0.com", "MARK.COM")
            .StartBatch("PAUSE\r\nMARK.COM\r\n",
                new ushort[] { 0x3920 },
                result => Cell(result, 0).Should().Be('P')));
    }

    /// <summary>A host requested .EXE without an MZ header loads as a flat binary, and the bootstrap still
    /// routes it through the .EXE path of AUTOEXEC.BAT.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario HostRequestedExeExecutesThroughAutoexec() {
        return Scenario("bootstrap_host_requested_exe", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_x_0.com", "GAME.EXE")
            .Run("GAME.EXE",
                result => Cell(result, 0).Should().Be('X')));
    }

    /// <summary>A host requested program living in a subdirectory is routed through AUTOEXEC.BAT.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario HostRequestedExeInSubdirectoryExecutesThroughAutoexec() {
        return Scenario("bootstrap_host_requested_exe_subdirectory", run => run
            .Folder("GAMES/DUNE").ResourceCopy(ProgramDirectory, "video_writer_d_0.com", "GAMES/DUNE/DUNE.EXE")
            .Run("GAMES/DUNE/DUNE.EXE",
                result => Cell(result, 0).Should().Be('D')));
    }

    /// <summary>A host requested program whose path contains a space is quoted in AUTOEXEC.BAT.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario HostRequestedProgramWithSpacesInPathIsQuoted() {
        return Scenario("bootstrap_host_requested_path_with_spaces", run => run
            .Folder("MY GAMES").ResourceCopy(ProgramDirectory, "video_writer_s_0.com", "MY GAMES/APP.COM")
            .Run("MY GAMES/APP.COM",
                result => Cell(result, 0).Should().Be('S')));
    }

    /// <summary>A host requested batch file is routed with CALL, so the batch engine runs it and returns.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario HostRequestedBatchUsesCallToRoute() {
        return Scenario("bootstrap_host_requested_batch", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_b_0.com", "WRITER.COM")
            .Text(StartBatchFileName, "CALL WRITER.COM\r\n")
            .Run(StartBatchFileName,
                result => Cell(result, 0).Should().Be('B')));
    }

    /// <summary>A host requested batch path written with forward slashes is normalized in the AUTOEXEC.BAT
    /// CALL line.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario HostRequestedBatchWithSlashPathNormalizesCallPath() {
        return ShellOnlyScenario("bootstrap_host_requested_batch_slash_path", run => {
            run.Text(StartBatchFileName,
                "Z:\r\n" +
                "TYPE AUTOEXEC.BAT > C:\\RESULT.TXT\r\n");
            string slashPath = run.PathOf(StartBatchFileName).Replace('\\', '/');
            return run.RunCustomSettings(run.SettingsForHostPath(slashPath), _ => {
                string output = run.TextFile("RESULT.TXT");
                output.Should().Contain("CALL C:\\START.BAT");
                output.Should().NotContain("CALL C:/START.BAT");
            });
        });
    }

    /// <summary>Host command line arguments survive the AUTOEXEC.BAT routing and reach the batch file as
    /// its positional parameters.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario HostArgumentsArePreservedThroughAutoexec() {
        return Scenario("bootstrap_arguments_from_host", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_y_0.com", "W_YES.COM")
            .Text("ROUTE.BAT", "IF \"%1\"==\"RUN\" CALL W_YES.COM\r\n")
            .RunWithArguments("ROUTE.BAT", "RUN",
                result => Cell(result, 0).Should().Be('Y')));
    }

    /// <summary>The exit code of a program propagates through the AUTOEXEC.BAT CALL chain to the IF
    /// ERRORLEVEL that follows it.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario HostErrorlevelPropagatesThroughAutoexecChain() {
        return Scenario("bootstrap_errorlevel_propagates", run => run
            .ResourceCopy(ProgramDirectory, "exit_code_3.com", "EXIT3.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_k_0.com", "W_OK.COM")
            .Text("CHECK.BAT", "CALL EXIT3.COM\r\nIF ERRORLEVEL 3 CALL W_OK.COM\r\n")
            .Run("CHECK.BAT",
                result => Cell(result, 0).Should().Be('K')));
    }

    /// <summary>The managed shell on the Z drive runs its /C command line through the batch engine.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ShellRunsEchoCommand() {
        return Scenario("shell_runs_echo_command", run => run
            .StartBatch("@echo off\r\nZ:\\COMMAND.COM /C ECHO HELLO\r\n",
                result => ScreenText(result).Should().Contain("HELLO")));
    }

    /// <summary>The managed shell launches an external COM program as a child of the shell process.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ShellLaunchesExternalProgram() {
        return Scenario("shell_launches_external_program", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_c_0.com", "WRITER.COM")
            .StartBatch("Z:\\COMMAND.COM /C WRITER.COM\r\n",
                result => Cell(result, 0).Should().Be('C')));
    }

    private static AsmScenario ShellChildReturnPreservesHeap() {
        return Scenario("shell_child_return_preserves_heap", run => run
            .ResourceCopy(ProgramDirectory, "video_writer_c_0.com", "WRITER.COM")
            .ResourceCopy(ProgramDirectory, "video_writer_y_0.com", "NEXT.COM")
            .StartBatch("Z:\\COMMAND.COM /C WRITER.COM\r\nNEXT.COM\r\n",
                result => Cell(result, 0).Should().Be('Y',
                    "returning from the first shell child must preserve memory for the next launch")));
    }

    /// <summary>A command the managed shell cannot resolve does not stop the surrounding batch.</summary>
    /// <returns>The scenario.</returns>
    private static AsmScenario ShellMissingCommandDoesNotBreakBatch() {
        return Scenario("shell_missing_command_continues", run => run
            .StartBatch("@echo off\r\n" +
                "Z:\\COMMAND.COM /C NOSUCH.COM\r\n" +
                "IF ERRORLEVEL 2 ECHO LOADERROR\r\n" +
                "ECHO MARKER\r\n",
                result => {
                    ScreenText(result).Should().Contain("LOADERROR",
                        "the failed shell launch must set the DOS error level");
                    ScreenText(result).Should().Contain("MARKER",
                        "a missing shell command must not stop the surrounding batch");
                }));
    }

    private static AsmScenario Scenario(string identity, Func<DosProgramRun, AsmFixture> build) {
        return new AsmScenario(identity, scope => build(new DosProgramRun(scope, identity)), []);
    }

    /// <summary>A <see cref="Scenario"/> whose script runs only shell built-ins, so the AsmExact
    /// per-instruction check compares no instruction.</summary>
    private static AsmScenario ShellOnlyScenario(string identity, Func<DosProgramRun, AsmFixture> build) {
        return Scenario(identity, build).WithNoGuestInstructions();
    }

    private static AsmScenario ResourceScenario(string identity, IReadOnlyList<string> dependencies,
        Func<DosProgramRun, AsmFixture> build) {
        return new AsmScenario(identity, scope => build(new DosProgramRun(scope, identity)), dependencies);
    }

    private static void AssertHasTrimmedRow(AsmFixtureResult result, string text, string because) {
        string screen = ScreenText(result);
        bool found = false;
        for (int row = 0; row + 80 <= screen.Length; row += 80) {
            if (screen.Substring(row, 80).Trim() == text) {
                found = true;
            }
        }
        found.Should().BeTrue(because);
    }

    private static string[] OutputLines(string output) {
        return output.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
    }
}
