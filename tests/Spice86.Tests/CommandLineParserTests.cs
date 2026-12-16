namespace Spice86.Tests;

using FluentAssertions;

using Spectre.Console;
using Spectre.Console.Cli;

using Spice86.Core.CLI;
using Spice86.Shared.Emulator.Errors;

using System.Globalization;
using System.IO;
using System.Threading;

using Xunit;

// Parses through Spectre.Console.Cli's CommandApp, whose AnsiConsole is a process-wide static
// shared by every parse in this class (including deliberate error paths), so the class stays serial.
[TestClass(DisableParallelization = true)]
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
    [InlineData(new[] { "--ReproducibleRun" }, "Error: Option '--ReproducibleRun' requires a value <CYCLESPERSECOND>.")]
    [InlineData(new[] { "--Cycles", "--Debug" }, "Error: Option '--Cycles' requires a value <CYCLES>.")]
    [InlineData(new[] { "-c" }, "Error: Option '-c' requires a value <CDRIVE>.")]
    [InlineData(new[] { "--ReloadCfgGraph" }, "Error: Option '--ReloadCfgGraph' requires a value <RELOADCFGGRAPH>.")]
    [InlineData(new[] { "-p" }, "Error: Option '-p' requires a value <PROGRAMENTRYPOINTSEGMENT>.")]
    [InlineData(new[] { "-p", "zz" }, "Error: Failed to convert 'zz' to UInt16.")]
    public void ParseCommandLine_ShouldReportOptionMissingOrInvalidValue(string[] trailingArgs, string expectedError) {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args = ["-e", executablePath, .. trailingArgs];

            // Act
            string output = ParseExpectingError(args);

            // Assert
            output.Should().Be(expectedError);
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void SpectreStrictParsing_StillBindsMissingExeToDefaultCommand() {
        // Arrange
        CommandApp<MissingValueProbe> app = new();
        app.Configure(config => config.UseStrictParsing());

        // Act
        int exitCode = app.Run(["--Exe"], TestContext.Current.CancellationToken);

        // Assert
        exitCode.Should().Be(0, "if Spectre now rejects a missing value, remove CommandLineParser.ReportMissingOptionValue and this test (spectreconsole/spectre.console.cli#82)");
    }

    private sealed class MissingValueProbe : Command<Configuration> {
        protected override int Execute(CommandContext context, Configuration settings, CancellationToken cancellationToken) {
            return settings.Exe == "__default_command" ? 0 : 1;
        }
    }

    [Fact]
    public void ParseCommandLine_ShouldReportExeOptionMissingItsValue() {
        // Arrange
        string[] args = ["--Exe"];

        // Act
        string output = ParseExpectingError(args);

        // Assert
        output.Should().Be("Error: Option '--Exe' requires a value <EXE>.");
    }

    [Fact]
    public void ParseCommandLine_ShouldAcceptValuesStartingWithHyphenAndDigit() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args = ["-e", executablePath, "--ClockJitterSeed", "-5", "-r", "-2026-dumps"];

            // Act
            Configuration configuration = Parse(args)
                ?? throw new InvalidOperationException("Configuration should not be null.");

            // Assert
            configuration.ClockJitterSeed.Should().Be(-5);
            configuration.RecordedDataDirectory.Should().Be("-2026-dumps");
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_ShouldIgnoreOptionsAfterTerminator() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args = ["-e", executablePath, "--", "-c"];

            // Act
            Configuration configuration = Parse(args)
                ?? throw new InvalidOperationException("Configuration should not be null.");

            // Assert
            configuration.CDrive.Should().Be(Path.GetDirectoryName(executablePath));
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_ShouldUseDefaultProgramEntryPointSegment() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args = ["-e", executablePath];

            // Act
            Configuration configuration = Parse(args)
                ?? throw new InvalidOperationException("Configuration should not be null.");

            // Assert
            configuration.ProgramEntryPointSegment.Should().Be(0x170);
        } finally {
            File.Delete(executablePath);
        }
    }

    private static string ParseExpectingError(string[] args) {
        IAnsiConsole originalAnsiConsole = AnsiConsole.Console;
        using StringWriter writer = new();
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(writer)
        });
        try {
            AnsiConsole.Console.Profile.Width = 500;
            Assert.Null(Parse(args));
            return writer.ToString().Trim();
        } finally {
            AnsiConsole.Console = originalAnsiConsole;
        }
    }

    private static Configuration? Parse(string[] args) {
        CommandLineParser parser = new();
        return parser.ParseCommandLine(args);
    }

    private static string CreateTemporaryExecutablePath() {
        string filePath = Path.GetTempFileName();
        return filePath;
    }
}