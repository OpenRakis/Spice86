using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;


using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Core.Emulator.StateSerialization;
using Spice86.Shared.Interfaces;

using System.IO;
using System.Linq;

/// <summary>
/// Writes the generated C# override file to the recording directory. Thin adapter between the
/// state-serialization layer and the generator: receives a partitioned program and produces the source text.
/// </summary>
internal sealed class CfgCSharpDumper {
    private readonly CfgCSharpGenerator _generator;
    private readonly ILogger _loggerService;

    public CfgCSharpDumper(CfgCSharpGenerator generator, ILogger loggerService) {
        _generator = generator;
        _loggerService = loggerService;
    }

    /// <summary>
    /// Generates the override source for <paramref name="program"/>, reporting analysis, planning and
    /// per-method progress through <paramref name="progress"/>.
    /// </summary>
    public GeneratedCSharpProgram Generate(CfgPartitionedProgram program, DumpProgressReporter progress) {
        if (program.Partitions.Count == 0) {
            return GeneratedCSharpProgram.Empty(GeneratedCSharpProgram.NoPartitionsReason);
        }

        return _generator.Generate(program, progress);
    }

    /// <summary>
    /// Writes every file of <paramref name="generated"/> into <paramref name="directory"/>, under the
    /// file's own name, and the manifest. An empty program writes its single comment text under the
    /// overrides file name. The manifest is deleted first and written last, so a folder with a manifest has
    /// all the files it describes.
    /// </summary>
    /// <param name="generated">The generated program, from <see cref="Generate"/>.</param>
    /// <param name="directory">The target directory; created if missing.</param>
    public void Write(GeneratedCSharpProgram generated, string directory) {
        Directory.CreateDirectory(directory);
        // First, so that a write that fails later does not leave a manifest of files that are gone.
        File.Delete(Path.Join(directory, GeneratedCodeManifest.FileName));
        DeleteStaleFiles(directory, generated, GeneratedOverrideNames.IsGeneratedSourceFile);
        if (generated.Files.Count == 0) {
            File.WriteAllText(Path.Join(directory, GeneratedOverrideNames.DumpFileSuffix), generated.SourceText);
        }
        foreach (GeneratedSourceFile file in generated.Files) {
            File.WriteAllText(Path.Join(directory, file.Name), file.Text);
        }
        WriteManifest(generated, directory);
    }

    /// <summary>Writes the program's manifest into <paramref name="directory"/>.</summary>
    private static void WriteManifest(GeneratedCSharpProgram generated, string directory) {
        File.WriteAllText(Path.Join(directory, GeneratedCodeManifest.FileName), generated.Manifest.ToJson());
    }


    /// <summary>Deletes the files directly in <paramref name="directory"/> whose name matches
    /// <paramref name="isGenerated"/> and that <paramref name="generated"/> does not rewrite: a re-dump
    /// with another segment set would otherwise leave a partial class that no longer compiles.</summary>
    private static void DeleteStaleFiles(string directory, GeneratedCSharpProgram generated,
        Func<string, bool> isGenerated) {
        HashSet<string> kept = generated.Files.Select(file => file.Name).ToHashSet();
        foreach (string path in Directory.EnumerateFiles(directory)) {
            string name = Path.GetFileName(path);
            if (isGenerated(name) && !kept.Contains(name)) {
                File.Delete(path);
            }
        }
    }

    /// <summary>
    /// Emits a self-contained, runnable project (csproj + Program.cs + <paramref name="generated"/>'s source
    /// text as the overrides file) into <paramref name="projectDirectory"/>. Re-running overwrites the files in
    /// place and removes the other override files of an earlier dump. Users rewrite the generated code in this
    /// project, so the globals and tables classes of an earlier dump stay: each one compiles on its own. For the
    /// same reason, do not call it for an empty program.
    /// </summary>
    /// <param name="generated">The generated program, from <see cref="Generate"/>.</param>
    /// <param name="projectDirectory">The target project folder; created if missing.</param>
    /// <param name="expectedChecksum">Uppercase SHA-256 hex of the program, baked into Program.cs.</param>
    public void WriteProject(GeneratedCSharpProgram generated, string projectDirectory, string expectedChecksum) {
        Directory.CreateDirectory(projectDirectory);

        string csProjPath = Path.Join(projectDirectory, GeneratedProjectScaffolder.CsProjFileName);
        string programPath = Path.Join(projectDirectory, GeneratedProjectScaffolder.ProgramFileName);

        File.WriteAllText(csProjPath, BuildCsProjAndPropsForCurrentInstall(projectDirectory));
        File.WriteAllText(programPath, GeneratedProjectScaffolder.BuildProgramCs(expectedChecksum));
        DeleteStaleFiles(projectDirectory, generated, GeneratedOverrideNames.IsOverrideSourceFile);
        foreach (GeneratedSourceFile file in generated.Files) {
            File.WriteAllText(Path.Join(projectDirectory, file.Name), file.Text);
        }
        WriteManifest(generated, projectDirectory);
    }

    /// <summary>
    /// Picks the csproj reference for the running install and builds the project text accordingly. When the
    /// Spice86 source tree is found, a <c>ProjectReference</c> is used so the overrides build against the exact
    /// source being run (development), and a sibling <c>Directory.Build.props</c> is written pointing central
    /// package management at the source tree's <c>Directory.Packages.props</c> so restored package versions match
    /// the ones the already-built Spice86.Core.dll/Spice86.dll were compiled against. Otherwise a
    /// <c>PackageReference</c> pinned to the running version is used (release / NuGet install). The chosen
    /// reference is logged so users can diagnose build/restore problems.
    /// </summary>
    private string BuildCsProjAndPropsForCurrentInstall(string projectDirectory) {
        if (GeneratedProjectScaffolder.TryResolveSpice86CsprojPath(out string? spice86CsprojPath)
            && spice86CsprojPath is not null) {
            // Relative reference keeps the generated project portable when the whole tree is moved together.
            string referencePath = Path.GetRelativePath(projectDirectory, spice86CsprojPath);
            if (_loggerService.IsEnabled(LogLevel.Information)) {
                _loggerService.LogInformation(
                    "Generated project references the Spice86 source tree via ProjectReference to {Spice86CsprojPath}. " +
                    "This is expected for a development build run from the source tree.",
                    spice86CsprojPath);
            }

            string? directoryBuildProps = GeneratedProjectScaffolder.BuildDirectoryBuildPropsForProjectReference(referencePath);
            if (directoryBuildProps is not null) {
                string directoryBuildPropsPath = Path.Join(projectDirectory, GeneratedProjectScaffolder.DirectoryBuildPropsFileName);
                File.WriteAllText(directoryBuildPropsPath, directoryBuildProps);
            }

            return GeneratedProjectScaffolder.BuildCsProjWithProjectReference(referencePath);
        }

        string version = GeneratedProjectScaffolder.GetRunningSpice86Version();
        if (_loggerService.IsEnabled(LogLevel.Information)) {
            _loggerService.LogInformation(
                "Spice86 source tree not found next to the running assembly; generated project references the " +
                "{PackageId} NuGet package version {Version} via PackageReference. Restoring it requires that this " +
                "package version is available on a configured NuGet feed.",
                GeneratedProjectScaffolder.Spice86PackageId, version);
        }
        return GeneratedProjectScaffolder.BuildCsProjWithPackageReference(version);
    }
}

