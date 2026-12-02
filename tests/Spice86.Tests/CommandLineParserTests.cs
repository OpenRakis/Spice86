namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Shared.Emulator.Errors;

using System.Globalization;
using System.IO;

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
    [InlineData("--ReproducibleRun")]
    [InlineData("--Cycles", "--Debug")]
    [InlineData("-c")]
    [InlineData("--ReloadCfgGraph")]
    [InlineData("-p", "zz")]
    public void ParseCommandLine_ShouldReturnNullWhenOptionMissesItsValue(params string[] trailingArgs) {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args = ["-e", executablePath, .. trailingArgs];

            // Act
            Configuration? configuration = Parse(args);

            // Assert
            configuration.Should().BeNull();
        } finally {
            File.Delete(executablePath);
        }
    }

    [Fact]
    public void ParseCommandLine_ShouldReturnNullWhenExeOptionMissesItsValue() {
        // Arrange
        string[] args = ["--Exe"];

        // Act
        Configuration? configuration = Parse(args);

        // Assert
        configuration.Should().BeNull();
    }

    [Fact]
    public void ParseCommandLine_ShouldParseNegativeNumberAsOptionValue() {
        // Arrange
        string executablePath = CreateTemporaryExecutablePath();
        try {
            string[] args = ["-e", executablePath, "--ClockJitterSeed", "-5"];

            // Act
            Configuration? configuration = Parse(args);

            // Assert
            configuration.Should().NotBeNull();
            Configuration nonNullConfiguration = configuration ?? throw new InvalidOperationException("Configuration should not be null.");
            nonNullConfiguration.ClockJitterSeed.Should().Be(-5);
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
            Configuration? configuration = Parse(args);

            // Assert
            configuration.Should().NotBeNull();
            Configuration nonNullConfiguration = configuration ?? throw new InvalidOperationException("Configuration should not be null.");
            nonNullConfiguration.ProgramEntryPointSegment.Should().Be(0x170);
        } finally {
            File.Delete(executablePath);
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