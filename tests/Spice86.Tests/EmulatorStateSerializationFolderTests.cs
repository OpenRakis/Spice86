namespace Spice86.Tests;

using FluentAssertions;

using NSubstitute;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.StateSerialization;
using Spice86.Shared.Interfaces;
using Spice86.Tests.Utility;

using System.IO;

using Xunit;

// Several tests mutate the process-wide SPICE86_DUMPS_FOLDER variable; they must not run in parallel.
[TestClass(DisableParallelization = true)]
public class EmulatorStateSerializationFolderTests {
    private readonly EmulatorStateSerializationFolderFactory _factory = new(Substitute.For<ILogger>());

    [Fact]
    public void Constructor_WithValidExePath_ComputesProgramHash() {
        // Arrange
        string? oldEnvValue = Environment.GetEnvironmentVariable("SPICE86_DUMPS_FOLDER");

        try {
            using TempFile tempFile = new(nameof(Constructor_WithValidExePath_ComputesProgramHash));
            string programPath = CreateTestProgram(tempFile);
            Environment.SetEnvironmentVariable("SPICE86_DUMPS_FOLDER", null);
            Configuration configuration = new() { Exe = programPath };

            // Act
            string folder = _factory.ComputeFolder(configuration).Folder;

            // Assert
            AssertFolderHasBaseAndHash(folder, ".");
        } finally {
            Environment.SetEnvironmentVariable("SPICE86_DUMPS_FOLDER", oldEnvValue);
        }
    }

    [Fact]
    public void Constructor_WithNonExistentFile_ThrowsFileNotFoundException() {
        // Arrange
        string nonExistentFile = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString());
        Configuration configuration = new() { Exe = nonExistentFile };

        // Act & Assert
        Action act = () => _factory.ComputeFolder(configuration);
        act.Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void DumpDirectory_WithExplicitDirectory_ReturnsExplicitDirectoryWithProgramHash() {
        // Arrange
        string explicitDir = Path.Join(Path.GetTempPath(), "explicit-dump-dir");
        using TempFile tempFile = new(nameof(DumpDirectory_WithExplicitDirectory_ReturnsExplicitDirectoryWithProgramHash));
        string programPath = CreateTestProgram(tempFile);
        Configuration configuration = new() { Exe = programPath, RecordedDataDirectory = explicitDir };

        // Act
        string folder = _factory.ComputeFolder(configuration).Folder;

        // Assert
        AssertFolderHasBaseAndHash(folder, explicitDir);
    }

    [Fact]
    public void DumpDirectory_WithEnvironmentVariable_ReturnsEnvironmentDirectoryWithProgramHash() {
        // Arrange
        string envDir = Path.Join(Path.GetTempPath(), "env-dump-dir");
        string? oldEnvValue = Environment.GetEnvironmentVariable("SPICE86_DUMPS_FOLDER");

        try {
            using TempFile tempFile = new(nameof(DumpDirectory_WithEnvironmentVariable_ReturnsEnvironmentDirectoryWithProgramHash));
            string programPath = CreateTestProgram(tempFile);
            Directory.CreateDirectory(envDir);
            Environment.SetEnvironmentVariable("SPICE86_DUMPS_FOLDER", envDir);
            Configuration configuration = new() { Exe = programPath };

            // Act
            string folder = _factory.ComputeFolder(configuration).Folder;

            // Assert
            AssertFolderHasBaseAndHash(folder, envDir);
        } finally {
            if (Directory.Exists(envDir)) {
                Directory.Delete(envDir, true);
            }
            Environment.SetEnvironmentVariable("SPICE86_DUMPS_FOLDER", oldEnvValue);
        }
    }

    [Fact]
    public void DumpDirectory_WithNeitherExplicitNorEnvironment_ReturnsCurrentDirectoryWithProgramHash() {
        // Arrange
        string? oldEnvValue = Environment.GetEnvironmentVariable("SPICE86_DUMPS_FOLDER");

        try {
            using TempFile tempFile = new(nameof(DumpDirectory_WithNeitherExplicitNorEnvironment_ReturnsCurrentDirectoryWithProgramHash));
            string programPath = CreateTestProgram(tempFile);
            Environment.SetEnvironmentVariable("SPICE86_DUMPS_FOLDER", null);
            Configuration configuration = new() { Exe = programPath };

            // Act
            string folder = _factory.ComputeFolder(configuration).Folder;

            // Assert
            AssertFolderHasBaseAndHash(folder, ".");
        } finally {
            Environment.SetEnvironmentVariable("SPICE86_DUMPS_FOLDER", oldEnvValue);
        }
    }

    [Fact]
    public void DumpDirectory_WithNonExistentEnvironmentDirectory_ReturnsCurrentDirectoryWithProgramHash() {
        // Arrange
        string nonExistentDir = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString());
        string? oldEnvValue = Environment.GetEnvironmentVariable("SPICE86_DUMPS_FOLDER");

        try {
            using TempFile tempFile = new(nameof(DumpDirectory_WithNonExistentEnvironmentDirectory_ReturnsCurrentDirectoryWithProgramHash));
            string programPath = CreateTestProgram(tempFile);
            Environment.SetEnvironmentVariable("SPICE86_DUMPS_FOLDER", nonExistentDir);
            Configuration configuration = new() { Exe = programPath };

            // Act
            string folder = _factory.ComputeFolder(configuration).Folder;

            // Assert
            AssertFolderHasBaseAndHash(folder, ".");
        } finally {
            Environment.SetEnvironmentVariable("SPICE86_DUMPS_FOLDER", oldEnvValue);
        }
    }

    [Fact]
    public void ComputeFolder_WithDifferentCpuModel_ReturnsDifferentFolder() {
        // Arrange
        using TempFile tempFile = new(nameof(ComputeFolder_WithDifferentCpuModel_ReturnsDifferentFolder));
        string programPath = CreateTestProgram(tempFile);
        string explicitDir = tempFile.CreateDirectory("explicit-dump-dir");
        Configuration configuration286 = new() {
            Exe = programPath,
            RecordedDataDirectory = explicitDir,
            CpuModel = CpuModel.INTEL_80286
        };
        Configuration configuration8086 = new() {
            Exe = programPath,
            RecordedDataDirectory = explicitDir,
            CpuModel = CpuModel.INTEL_8086
        };

        // Act
        string folder286 = _factory.ComputeFolder(configuration286).Folder;
        string folder8086 = _factory.ComputeFolder(configuration8086).Folder;

        // Assert
        folder8086.Should().NotBe(folder286);
    }

    private static string CreateTestProgram(TempFile tempFile) {
        return tempFile.CreateTextFile("program.com", "test program");
    }

    private static void AssertFolderHasBaseAndHash(string folder, string expectedBaseDirectory) {
        Path.GetDirectoryName(folder).Should().Be(Path.GetFullPath(expectedBaseDirectory));
        Path.GetFileName(folder).Should().MatchRegex("^[0-9A-F]{64}$");
    }
}
