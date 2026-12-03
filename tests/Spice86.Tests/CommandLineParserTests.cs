namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Shared.Emulator.Errors;

using System.Globalization;
using System.IO;

using Xunit;

public class CommandLineParserTests {

    [Fact]
    public void TestParseHexDecBin() {
        // nothing to convert
        Assert.Throws<FormatException>(() => CommandLineParser.ParseHexDecBinInt64(""));

        // the converter is based on Convert.Int64 routine - so min/max ranges etc. don't need check
        // no negatives with binary and hex

        Assert.Equal(2748, CommandLineParser.ParseHexDecBinInt64("2748"));
        Assert.Equal(-2748, CommandLineParser.ParseHexDecBinInt64("-2748"));

        Assert.Equal(2748, CommandLineParser.ParseHexDecBinInt64("0XABC"));
        Assert.Equal(2748, CommandLineParser.ParseHexDecBinInt64("0xABC"));
        Assert.Equal(2748, CommandLineParser.ParseHexDecBinInt64("0xabc"));
        Assert.Throws<FormatException>(() => CommandLineParser.ParseHexDecBinInt64("-0xABC"));

        Assert.Equal(2748, CommandLineParser.ParseHexDecBinInt64("0b101010111100"));
        Assert.Equal(2748, CommandLineParser.ParseHexDecBinInt64("0B101010111100"));
        Assert.Throws<FormatException>(() => CommandLineParser.ParseHexDecBinInt64("-0b101010111100"));

        Assert.Equal(65535, CommandLineParser.ParseHexDecBinUInt16("65535"));
        Assert.Equal(65535, CommandLineParser.ParseHexDecBinUInt16("0xFFFF"));
        Assert.Equal(65535, CommandLineParser.ParseHexDecBinUInt16("0b1111111111111111"));

        Assert.Throws<FormatException>(() => CommandLineParser.ParseHexDecBinUInt16("165535"));
    }

    [Fact]
    public void ParseCommandLine_ShouldPreserveExeArgsAndNullableBooleans() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args =
            [
                "-e", executablePath,
                "-a", "   \"ab\"  cd",
                "-u", "false",
                "-h", "Minimal",
                "-p", "0x180"
            ];

            // Act
            Configuration? configuration = Parse(args);

            // Assert
            configuration.Should().NotBeNull();
            Configuration nonNullConfiguration = configuration ?? throw new InvalidOperationException("Configuration should not be null.");
            nonNullConfiguration.ExeArgs.Should().Be("   \"ab\"  cd");
            nonNullConfiguration.UseCodeOverride.Should().BeFalse();
            nonNullConfiguration.UseCodeOverrideOption.Should().BeFalse();
            nonNullConfiguration.HeadlessMode.Should().Be(HeadlessType.Minimal);
            nonNullConfiguration.ProgramEntryPointSegment.Should().Be(0x180);
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_UmbDefaultsEnabledAndCanBeDisabled() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] enabledArgs = ["-e", executablePath];
            string[] disabledArgs = ["-e", executablePath, "--Umb", "false"];

            // Act
            Configuration enabledConfiguration = Parse(enabledArgs)
                ?? throw new InvalidOperationException("Configuration should be created with an executable path.");
            Configuration disabledConfiguration = Parse(disabledArgs)
                ?? throw new InvalidOperationException("Configuration should be created with an executable path.");

            // Assert
            enabledConfiguration.Umb.Should().BeTrue();
            disabledConfiguration.Umb.Should().BeFalse();
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_ShouldApplyPostProcessingRules() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args =
            [
                "-e", executablePath,
                "--Cycles", "123",
                "--InstructionTimeScale", "456",
                "--CpuHeavyLogDumpFile", "cpu-heavy.log"
            ];

            // Act
            Configuration? configuration = Parse(args);

            // Assert
            configuration.Should().NotBeNull();
            Configuration nonNullConfiguration = configuration ?? throw new InvalidOperationException("Configuration should not be null.");
            nonNullConfiguration.Cycles.Should().Be(123);
            nonNullConfiguration.InstructionTimeScale.Should().BeNull();
            nonNullConfiguration.CpuHeavyLog.Should().BeTrue();
            nonNullConfiguration.CpuHeavyLogDumpFile.Should().Be("cpu-heavy.log");
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_ShouldReturnNullWhenRequiredOptionMissing() {
        // Arrange
        string[] args = ["--Debug"];

        // Act
        Configuration? configuration = Parse(args);

        // Assert
        configuration.Should().BeNull();
    }

    [Fact]
    public void ParseCommandLine_ShouldReturnNullWhenOptionIsUnknown() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args = ["-e", executablePath, "--mcp-http-port", "18081"];

            // Act
            Configuration? configuration = Parse(args);

            // Assert
            configuration.Should().BeNull();
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_ClockStartTime_IsoUtcString_ParsedAsUtcOffset() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args =
            [
                "-e", executablePath,
                "--ClockStartTime", "1993-06-01T00:00:00Z"
            ];

            // Act
            Configuration? configuration = Parse(args);

            // Assert
            configuration.Should().NotBeNull();
            Configuration nonNullConfiguration = configuration ?? throw new InvalidOperationException("Configuration should not be null.");
            nonNullConfiguration.ClockStartTime.Should().NotBeNull();
            DateTimeOffset clockStartTime = nonNullConfiguration.ClockStartTime ?? throw new InvalidOperationException("ClockStartTime should not be null.");
            clockStartTime.Should().Be(new DateTimeOffset(1993, 6, 1, 0, 0, 0, TimeSpan.Zero));
        } finally {
            File.Delete(executablePath);
        }
    }

    [Theory]
    [InlineData(new string[0], "1993-06-01T00:00:00Z")]
    [InlineData(new[] { "--RenderingMode", "Sync" }, "1993-06-01T00:00:00Z")]
    [InlineData(new[] { "--ClockStartTime", "1990-01-01T00:00:00Z" }, "1990-01-01T00:00:00Z")]
    public void ReproducibleRun_SetsTimeScaleSyncRenderingAndStartDate(string[] extraArgs, string expectedStartTime) {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args = ["-e", executablePath, "--ReproducibleRun", "100000", .. extraArgs];

            // Act
            Configuration parsed = Parse(args)
                ?? throw new InvalidOperationException("Configuration should not be null.");

            // Assert
            parsed.InstructionTimeScale.Should().Be(100000);
            parsed.RenderingMode.Should().Be(RenderingMode.Sync);
            parsed.ClockStartTime.Should().Be(DateTimeOffset.Parse(expectedStartTime, CultureInfo.InvariantCulture));
        } finally {
            File.Delete(executablePath);
        }
    }

    [Theory]
    [InlineData("--InstructionTimeScale", "1000")]
    [InlineData("--Cycles", "1000")]
    [InlineData("--RenderingMode", "Async")]
    public void ReproducibleRun_RefusesAConflictingOption(string optionName, string optionValue) {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args = ["-e", executablePath, "--ReproducibleRun", "100000", optionName, optionValue];

            // Act
            Action act = () => Parse(args);

            // Assert
            act.Should().Throw<UnrecoverableException>().WithMessage($"*{optionName}*");
        } finally {
            File.Delete(executablePath);
        }
    }

    [Theory]
    [InlineData(new[] { "--ReproducibleRun" }, "Error: Required argument missing for option: '--ReproducibleRun'.")]
    [InlineData(new[] { "--Cycles", "--Debug" }, "Error: Required argument missing for option: '--Cycles'.")]
    [InlineData(new[] { "-c", "--Debug" }, "Error: Required argument missing for option: '-c'.")]
    [InlineData(new[] { "-c" }, "Error: Required argument missing for option: '-c'.")]
    [InlineData(new[] { "-p" }, "Error: Required argument missing for option: '-p'.")]
    public void ParseCommandLine_MissingOptionValues_ProduceErrors(string[] args, string expectedError) {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            // Act
            string error = ParseExpectingError(["-e", executablePath, .. args]);

            // Assert
            error.Should().Be(expectedError);
        } finally {
            File.Delete(executablePath);
        }
    }

    [Theory]
    [InlineData(new[] { "-p", "zz" }, "Error: Cannot parse argument 'zz' for option '-p' as expected type 'System.UInt16'.")]
    [InlineData(new[] { "--mcp-http-port", "18081" }, "Error: Unrecognized command or argument '--mcp-http-port'.\nError: Unrecognized command or argument '18081'.")]
    [InlineData(new[] { "--GeneratedCode", "bogus" }, "Error: Invalid --GeneratedCode entry 'bogus'. Valid names: AsmComments, CheckBuild, BranchProbes, ServiceCallNotifications, DeviceOperations, AssumeUnknownMemoryIsRam, AssumeAccessesStayInSegment, AssumeAbandonedStackSlotsUnobserved, AssumeSavedSlotsWrittenOnlyByPops. Prefix with + or - to enable or disable, no sign enables.")]
    public void ParseCommandLine_InvalidOptionValues_ProduceErrors(string[] args, string expectedError) {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            // Act
            string error = ParseExpectingError(["-e", executablePath, .. args]);

            // Assert
            error.Should().Be(expectedError.Replace("\n", Environment.NewLine));
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_ExeWithoutValue_ProducesMissingValueError() {
        // Arrange
        string[] args = ["--Exe"];

        // Act
        string error = ParseExpectingError(args);

        // Assert
        error.Should().Be("Error: Required argument missing for option: '--Exe'.");
    }

    [Fact]
    public void ParseCommandLine_NoExe_ProducesRequiredOptionError() {
        // Arrange
        string[] args = ["--Debug"];

        // Act
        string error = ParseExpectingError(args);

        // Assert
        error.Should().Be("Error: Option '--Exe' is required.");
    }

    [Fact]
    public void ParseCommandLine_HelpPrintsToOutput() {
        // Arrange
        StringWriter output = new();
        CommandLineParser parser = new(output, TextWriter.Null);

        // Act
        Configuration? configuration = parser.ParseCommandLine(["--help"]);

        // Assert
        configuration.Should().BeNull();
        output.ToString().Should().Contain("--Exe");
    }

    [Fact]
    public void ParseCommandLine_AppliesOptionDefaultsAndValues() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            // Act
            Configuration configuration = Parse(["-e", executablePath])
                ?? throw new InvalidOperationException("Configuration should not be null.");

            // Assert
            configuration.ProgramEntryPointSegment.Should().Be(0x170);
            configuration.CpuModel.Should().Be(CpuModel.INTEL_80286);
            configuration.GdbPort.Should().Be(10000);
            configuration.McpHttpPort.Should().Be(8081);
            configuration.ReloadCfgGraph.Should().BeTrue();
            configuration.FailOnInvalidOpcode.Should().BeTrue();
            configuration.SbIrq.Should().Be(7);
            configuration.TimeMultiplier.Should().Be(1.0);
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_NegativeNumberIsAValueNotAnOption() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            // Act
            Configuration configuration = Parse(["-e", executablePath, "--ClockJitterSeed", "-5"])
                ?? throw new InvalidOperationException("Configuration should not be null.");

            // Assert
            configuration.ClockJitterSeed.Should().Be(-5);
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_BareBoolOptionMeansTrue() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            // Act
            Configuration bareReload = Parse(["-e", executablePath, "--ReloadCfgGraph"])
                ?? throw new InvalidOperationException("Configuration should not be null.");
            Configuration falseReload = Parse(["-e", executablePath, "--ReloadCfgGraph", "false"])
                ?? throw new InvalidOperationException("Configuration should not be null.");
            Configuration bareUseOverride = Parse(["-e", executablePath, "-u"])
                ?? throw new InvalidOperationException("Configuration should not be null.");

            // Assert
            bareReload.ReloadCfgGraph.Should().BeTrue();
            falseReload.ReloadCfgGraph.Should().BeFalse();
            bareUseOverride.UseCodeOverride.Should().BeTrue();
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_CpuHeavyLogExpressionsTakesMultipleTokens() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            // Act
            Configuration multipleTokens = Parse(["-e", executablePath,
                    "--CpuHeavyLogExpressions", "a=AX", "b=BX"])
                ?? throw new InvalidOperationException("Configuration should not be null.");
            Configuration repeated = Parse(["-e", executablePath,
                    "--CpuHeavyLogExpressions", "a=AX", "--CpuHeavyLogExpressions", "b=BX"])
                ?? throw new InvalidOperationException("Configuration should not be null.");

            // Assert
            multipleTokens.CpuHeavyLogExpressions.Should().Equal("a=AX", "b=BX");
            repeated.CpuHeavyLogExpressions.Should().Equal("a=AX", "b=BX");
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_ExpectedChecksumEqualsForm() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            // Act
            Configuration configuration = Parse(["-e", executablePath, "--ExpectedChecksum=ABCD"])
                ?? throw new InvalidOperationException("Configuration should not be null.");

            // Assert
            configuration.ExpectedChecksum.Should().Be("ABCD");
            configuration.ExpectedChecksumValue.Should().Equal(0xAB, 0xCD);
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_TimeMultiplierIsCultureInvariant() {
        // Arrange
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        string executablePath = CreateTemporaryExecutablePath();
        try {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");

            // Act
            Configuration configuration = Parse(["-e", executablePath, "-t", "1.5"])
                ?? throw new InvalidOperationException("Configuration should not be null.");

            // Assert
            configuration.TimeMultiplier.Should().Be(1.5);
        } finally {
            CultureInfo.CurrentCulture = originalCulture;
            File.Delete(executablePath);
        }
    }

    private static Configuration? Parse(string[] args) {
        CommandLineParser parser = new(TextWriter.Null, TextWriter.Null);
        return parser.ParseCommandLine(args);
    }

    private static string ParseExpectingError(string[] args) {
        StringWriter errorOutput = new();
        CommandLineParser parser = new(TextWriter.Null, errorOutput);
        parser.ParseCommandLine(args).Should().BeNull();
        return errorOutput.ToString().Trim();
    }

    private static string CreateTemporaryExecutablePath() {
        string filePath = Path.GetTempFileName();
        return filePath;
    }
}

