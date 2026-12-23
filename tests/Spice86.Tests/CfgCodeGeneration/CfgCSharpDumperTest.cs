namespace Spice86.Tests.CfgCodeGeneration;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;

using Xunit;

/// <summary>
/// The directory and project writes of <see cref="CfgCSharpDumper"/>: every generated file lands under
/// its own name and the legacy single overrides file is removed from a generated project.
/// </summary>
public class CfgCSharpDumperTest {
    private static readonly GeneratedSourceFile SupplierFile =
        new("CfgGeneratedOverrideSupplier.cs", "// supplier\n");
    private static readonly GeneratedSourceFile MainFile =
        new("CfgGeneratedOverrides.cs", "// main overrides\n");
    private static readonly GeneratedSourceFile SegmentFile =
        new("CfgGeneratedOverrides.F000.cs", "// segment methods\n");
    private static readonly GeneratedCodeManifest EmptyManifest = new([]);

    private static CfgCSharpDumper NewDumper() => new(new CfgCSharpGenerator(), NullLogger.Instance);

    [Fact]
    public void WriteWritesEveryFileIntoTheDirectoryUnderItsName() {
        // Arrange
        string directory = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        GeneratedCSharpProgram program = new() { Manifest = EmptyManifest, Files = [SupplierFile, MainFile, SegmentFile] };

        try {
            // Act
            NewDumper().Write(program, directory);

            // Assert
            foreach (GeneratedSourceFile file in program.Files) {
                File.ReadAllText(Path.Join(directory, file.Name)).Should().Be(file.Text);
            }
        } finally {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WriteOfAnEmptyProgramWritesTheSingleCommentText() {
        // Arrange
        string directory = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        GeneratedCSharpProgram program = GeneratedCSharpProgram.Empty(GeneratedCSharpProgram.NoPartitionsReason);

        try {
            // Act
            NewDumper().Write(program, directory);

            // Assert
            File.ReadAllText(Path.Join(directory, "CfgGeneratedOverrides.cs"))
                .Should().StartWith("// No CFG partitions were observed.");
        } finally {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WriteProjectDeletesTheLegacySingleOverridesFileAndWritesEveryFile() {
        // Arrange
        string directory = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string legacyPath = Path.Join(directory, "CfgGeneratedOverrides.cs");
        File.WriteAllText(legacyPath, "// whole program in one file, from an earlier scaffolder\n");
        GeneratedCSharpProgram program = new() { Manifest = EmptyManifest, Files = [SupplierFile, MainFile, SegmentFile] };

        try {
            // Act
            NewDumper().WriteProject(program, directory, "00");

            // Assert
            File.ReadAllText(legacyPath).Should().Be(MainFile.Text,
                "the legacy single file was replaced by the new main overrides file");
            foreach (GeneratedSourceFile file in program.Files) {
                File.ReadAllText(Path.Join(directory, file.Name)).Should().Be(file.Text);
            }
        } finally {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("CfgGeneratedOverrides.F000.cs")]
    [InlineData("CfgGeneratedOverrides.F000.2.cs")]
    [InlineData("CfgGeneratedOverrides.Support.Wiring.cs")]
    [InlineData("CfgGeneratedOverrides.Support.Guards.cs")]
    [InlineData("CfgGeneratedOverrides.Support.Stubs.cs")]
    [InlineData("CfgGeneratedOverrides.Support.Stubs.2.cs")]
    [InlineData("DsGlobals.cs")]
    [InlineData("ImageMinus0010Tables.cs")]
    [InlineData("Segment2000Globals.cs")]
    public void SecondWriteLeavesNoFileOfTheFirstProgram(string staleFile) {
        // Arrange
        string directory = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        GeneratedCSharpProgram first = new() {
            Manifest = EmptyManifest,
            Files = [SupplierFile, MainFile, new GeneratedSourceFile(staleFile, "// first program\n")]
        };
        GeneratedCSharpProgram second = new() { Manifest = EmptyManifest, Files = [SupplierFile, MainFile] };
        CfgCSharpDumper dumper = NewDumper();

        try {
            dumper.Write(first, directory);

            // Act
            dumper.Write(second, directory);

            // Assert
            File.Exists(Path.Join(directory, staleFile)).Should().BeFalse("the second program has no such file");
        } finally {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SecondWriteProjectRemovesOnlyTheOverrideFilesOfTheFirstProgram() {
        // Arrange
        string directory = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        GeneratedSourceFile globalsFile = new("Segment2000Globals.cs", "// globals\n");
        GeneratedCSharpProgram first = new() { Manifest = EmptyManifest, Files = [SupplierFile, MainFile, SegmentFile, globalsFile] };
        GeneratedCSharpProgram second = new() { Manifest = EmptyManifest, Files = [SupplierFile, MainFile] };
        CfgCSharpDumper dumper = NewDumper();

        try {
            dumper.WriteProject(first, directory, "00");
            string globalsPath = Path.Join(directory, globalsFile.Name);
            File.AppendAllText(globalsPath, "// user edit\n");

            // Act
            dumper.WriteProject(second, directory, "00");

            // Assert
            File.Exists(Path.Join(directory, SegmentFile.Name)).Should().BeFalse(
                "the second program has no F000 segment file, and a part of the first one does not compile with it");
            File.ReadAllText(globalsPath).Should().Be(globalsFile.Text + "// user edit\n",
                "a globals class compiles on its own and can hold the user's changes");
        } finally {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("Notes.cs")]
    [InlineData("CfgGeneratedOverridesCustom.cs")]
    [InlineData("CfgGeneratedOverrides.Custom.cs")]
    [InlineData("Image10000Globals.cs")]
    public void SecondWriteKeepsTheUserFiles(string userFile) {
        // Arrange
        string directory = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        GeneratedCSharpProgram program = new() { Manifest = EmptyManifest, Files = [SupplierFile, MainFile] };
        CfgCSharpDumper dumper = NewDumper();

        try {
            dumper.WriteProject(program, directory, "00");
            File.WriteAllText(Path.Join(directory, userFile), "// user code\n");

            // Act
            dumper.Write(program, directory);
            dumper.WriteProject(program, directory, "00");

            // Assert
            File.Exists(Path.Join(directory, "Program.cs")).Should().BeTrue();
            File.Exists(Path.Join(directory, "Spice86.Generated.csproj")).Should().BeTrue();
            File.Exists(Path.Join(directory, userFile)).Should().BeTrue("the generator never uses this name");
        } finally {
            Directory.Delete(directory, recursive: true);
        }
    }
}
