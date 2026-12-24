namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.StateSerialization;
using Spice86.Tests.AsmFixtures;
using Spice86.Tests.Utility;

using Xunit;

/// <summary>
/// Checks that a real run through <see cref="Spice86DependencyInjection"/> reports the recorded-data
/// dump through <see cref="DumpProgressReporter"/>: devices are shut down before the dump starts,
/// phases run in order, and failures still raise the finished event.
/// </summary>
public class DumpProgressTest {
    private static readonly DumpPhase[] ExpectedPhaseOrder = [
        DumpPhase.CpuRegisters,
        DumpPhase.Memory,
        DumpPhase.Listing,
        DumpPhase.CfgSnapshot,
        DumpPhase.CfgBlocks,
        DumpPhase.CfgPartitions,
        DumpPhase.CfgReload,
        DumpPhase.ExecutionFlow,
        DumpPhase.CodeAnalysis,
        DumpPhase.CodePlan,
        DumpPhase.CodeMethods,
        DumpPhase.CodeProgramAnalysis,
        DumpPhase.CodePrinting,
        DumpPhase.CodeSource,
        DumpPhase.CodeProject,
        DumpPhase.Symbols,
        DumpPhase.Breakpoints
    ];

    [Fact]
    public void DumpReportsStartedPhasesInOrderAndFinished() {
        using Spice86Creator creator = new("add");
        using Spice86DependencyInjection di = creator.Create();
        List<DumpPhase> phases = new();
        int started = 0;
        int finished = 0;
        di.DumpProgressReporter.DumpStarted += () => started++;
        di.DumpProgressReporter.PhaseBegan += phases.Add;
        di.DumpProgressReporter.DumpFinished += () => finished++;

        di.ProgramExecutor.Run();

        started.Should().Be(1);
        finished.Should().Be(1);
        phases.Should().Equal(ExpectedPhaseOrder);
    }

    [Fact]
    public void DumpFinishedIsRaisedWhenAPhaseThrows() {
        using TempFile dumpDirectory = new(nameof(DumpFinishedIsRaisedWhenAPhaseThrows));
        using Spice86Creator creator = new("add", recordedDataDirectory: dumpDirectory.Path);
        using Spice86DependencyInjection di = creator.Create();
        int finished = 0;
        di.DumpProgressReporter.DumpFinished += () => finished++;
        Directory.Delete(dumpDirectory.Path, recursive: true);

        Exception? error = Record.Exception(() => di.ProgramExecutor.Run());

        error.Should().NotBeNull();
        finished.Should().Be(1);
    }

    [Fact]
    public void DevicesAreShutDownBeforeTheDumpStarts() {
        using TempFile dumpDirectory = new(nameof(DevicesAreShutDownBeforeTheDumpStarts));
        using Spice86Creator creator = new("add", recordedDataDirectory: dumpDirectory.Path);
        using Spice86DependencyInjection di = creator.Create();
        bool? machineDisposedAtDumpStart = null;
        di.DumpProgressReporter.DumpStarted += () => machineDisposedAtDumpStart = di.Machine.IsDisposed;

        di.ProgramExecutor.Run();

        machineDisposedAtDumpStart.Should().BeTrue(
            "the dump must only run after the shutdown coordinator stopped all devices");
        // The dump lands in a program-hash subdirectory of the recorded-data directory.
        Directory.EnumerateDirectories(dumpDirectory.Path, "spice86dumpCfgGeneratedOverrides",
            SearchOption.AllDirectories).Should().NotBeEmpty(
            "the generated C# dump proves every dump step can run after device shutdown");
    }

    [Fact]
    public void DumpBeforeAnyInstructionReportsThatNoCodeIsGenerated() {
        // Arrange: a dump of a full run, then a machine that shares its folder and runs nothing.
        using TempFile dumpDirectory = new(nameof(DumpBeforeAnyInstructionReportsThatNoCodeIsGenerated));
        using Spice86Creator firstCreator = new("add", recordedDataDirectory: dumpDirectory.Path);
        using Spice86DependencyInjection firstRun = firstCreator.Create();
        firstRun.ProgramExecutor.Run();
        string dumpFolder = firstRun.EmulatorStateSerializer.EmulatorStateSerializationFolder.Folder;
        string projectFolder = Path.Join(dumpFolder, "GeneratedProject");
        File.AppendAllText(Path.Join(projectFolder, "CfgGeneratedOverrides.cs"), "// user edit\n");
        Dictionary<string, string> projectFiles = ReadFiles(projectFolder);
        using Spice86Creator secondCreator = new("add", recordedDataDirectory: dumpDirectory.Path);
        using Spice86DependencyInjection secondRun = secondCreator.Create();
        List<string> messages = new();
        List<DumpPhase> phases = new();
        secondRun.DumpProgressReporter.MessageLogged += messages.Add;
        secondRun.DumpProgressReporter.PhaseBegan += phases.Add;

        // Act
        secondRun.EmulatorStateSerializer.EmulationStateDataWriter.Write();

        // Assert
        messages.Should().ContainSingle(message => message.StartsWith("No C# code was generated")
            && message.Contains("no instruction ran"));
        phases.Should().EndWith([DumpPhase.CodeSource, DumpPhase.Symbols, DumpPhase.Breakpoints],
            "no project is written and the rest of the dump still runs");
        string sourceFolder = Path.Join(dumpFolder, "spice86dumpCfgGeneratedOverrides");
        Directory.EnumerateFiles(sourceFolder).Select(Path.GetFileName).Should().BeEquivalentTo(
            ["CfgGeneratedOverrides.cs", GeneratedCodeManifest.FileName]);
        File.ReadAllText(Path.Join(sourceFolder, "CfgGeneratedOverrides.cs"))
            .Should().StartWith("// No CFG partitions were observed.");
        GeneratedCodeManifest manifest = GeneratedCodeManifest.FromJson(
            File.ReadAllText(Path.Join(sourceFolder, GeneratedCodeManifest.FileName)));
        manifest.Methods.Should().BeEmpty("the manifest of the first dump describes files that are gone");
        manifest.AddressMap.Should().BeEmpty();
        ReadFiles(projectFolder).Should().BeEquivalentTo(projectFiles, "users rewrite the generated code in the project");
    }

    [Fact]
    public void DumpWithAFailedPartitioningReportsThatNoCodeIsGenerated() {
        // Arrange: a dump of a full run, then one of a graph without the roots the partitioner needs.
        using TempFile dumpDirectory = new(nameof(DumpWithAFailedPartitioningReportsThatNoCodeIsGenerated));
        using Spice86Creator creator = new("add", recordedDataDirectory: dumpDirectory.Path);
        using Spice86DependencyInjection run = creator.Create();
        run.ProgramExecutor.Run();
        string dumpFolder = run.EmulatorStateSerializer.EmulatorStateSerializationFolder.Folder;
        Dictionary<string, string> projectFiles = ReadFiles(Path.Join(dumpFolder, "GeneratedProject"));
        RemovePartitionRoots(run);
        List<string> messages = new();
        run.DumpProgressReporter.MessageLogged += messages.Add;

        // Act
        run.EmulatorStateSerializer.EmulationStateDataWriter.Write();

        // Assert
        messages.Should().ContainSingle(message => message.StartsWith("No C# code was generated")
            && message.Contains("could not be partitioned"));
        string sourceFolder = Path.Join(dumpFolder, "spice86dumpCfgGeneratedOverrides");
        Directory.EnumerateFiles(sourceFolder).Select(Path.GetFileName).Should().BeEquivalentTo(
            ["CfgGeneratedOverrides.cs", GeneratedCodeManifest.FileName]);
        File.ReadAllText(Path.Join(sourceFolder, "CfgGeneratedOverrides.cs"))
            .Should().StartWith("// The CFG could not be partitioned");
        ReadFiles(Path.Join(dumpFolder, "GeneratedProject")).Should().BeEquivalentTo(projectFiles);
    }

    [Fact]
    public void DumpWithoutCodeSavesTheRestWhenTheSourceFolderCannotBeWritten() {
        // Arrange: a run that records its input, and a file with the name of the generated source folder.
        using TempFile dumpDirectory = new(nameof(DumpWithoutCodeSavesTheRestWhenTheSourceFolderCannotBeWritten));
        AsmRunSettings settings = new() {
            BinName = "add",
            ScenarioName = nameof(DumpWithoutCodeSavesTheRestWhenTheSourceFolderCannotBeWritten),
            MaxCycles = 100000,
            RecordedDataDirectory = dumpDirectory.Path,
            ReproducibleRun = 1_000_000
        };
        using Spice86Creator creator = new(settings, JitMode.InterpretedOnly, null);
        using Spice86DependencyInjection run = creator.Create();
        run.ProgramExecutor.Run();
        string dumpFolder = run.EmulatorStateSerializer.EmulatorStateSerializationFolder.Folder;
        string sourceFolder = Path.Join(dumpFolder, "spice86dumpCfgGeneratedOverrides");
        Directory.Delete(sourceFolder, recursive: true);
        File.WriteAllText(sourceFolder, "not a folder");
        RemovePartitionRoots(run);
        EmulationStateDataWriter writer = run.EmulatorStateSerializer.EmulationStateDataWriter;
        File.Delete(writer.InputRecordingFile);
        List<string> messages = new();
        List<DumpPhase> phases = new();
        List<DumpPhase> endedPhases = new();
        run.DumpProgressReporter.MessageLogged += messages.Add;
        run.DumpProgressReporter.PhaseBegan += phases.Add;
        run.DumpProgressReporter.PhaseEnded += endedPhases.Add;

        // Act
        writer.Write();

        // Assert
        phases.Should().EndWith([DumpPhase.CodeSource, DumpPhase.Symbols, DumpPhase.Breakpoints, DumpPhase.InputRecording]);
        endedPhases.Should().Equal(phases);
        File.Exists(writer.InputRecordingFile).Should().BeTrue();
        messages.Should().ContainSingle(message => message.StartsWith("spice86dumpCfgGeneratedOverrides could not be written"));
        messages.Should().ContainSingle(message => message.StartsWith("No C# code was generated"));
    }

    [Fact]
    public void DumpWithoutCodeKeepsTheOldSourcesWhenTheManifestCannotBeReplaced() {
        // Arrange: a folder with the name of the manifest, which cannot be deleted or written as a file.
        using Spice86Creator creator = new("add");
        using Spice86DependencyInjection run = creator.Create();
        run.ProgramExecutor.Run();
        string sourceFolder = Path.Join(run.EmulatorStateSerializer.EmulatorStateSerializationFolder.Folder,
            "spice86dumpCfgGeneratedOverrides");
        string manifest = Path.Join(sourceFolder, GeneratedCodeManifest.FileName);
        File.Delete(manifest);
        Directory.CreateDirectory(manifest);
        Dictionary<string, string> sources = ReadFiles(sourceFolder);
        RemovePartitionRoots(run);

        // Act
        run.EmulatorStateSerializer.EmulationStateDataWriter.Write();

        // Assert
        sources.Should().NotBeEmpty();
        ReadFiles(sourceFolder).Should().BeEquivalentTo(sources);
    }

    /// <summary>Removes the roots the partitioner needs, so that partitioning fails.</summary>
    private static void RemovePartitionRoots(Spice86DependencyInjection run) {
        run.Machine.CfgCpu.ExecutionContextManager.ExecutionContextEntryPoints.Clear();
        run.FunctionCatalogue.FunctionInformations.Clear();
    }

    private static Dictionary<string, string> ReadFiles(string directory) =>
        Directory.EnumerateFiles(directory).ToDictionary(path => Path.GetFileName(path), File.ReadAllText);

    [Fact]
    public void TwoWritesDoNotOverlap() {
        // Arrange
        using Spice86Creator creator = new("add");
        using Spice86DependencyInjection di = creator.Create();
        di.ProgramExecutor.Run();
        EmulationStateDataWriter writer = di.EmulatorStateSerializer.EmulationStateDataWriter;
        using ManualResetEventSlim firstDumpMayFinish = new();
        using ManualResetEventSlim secondDumpStarted = new();
        int started = 0;
        di.DumpProgressReporter.DumpStarted += () => {
            if (Interlocked.Increment(ref started) == 1) {
                firstDumpMayFinish.Wait();
            } else {
                secondDumpStarted.Set();
            }
        };

        // Act
        Thread first = new(writer.Write);
        Thread second = new(writer.Write);
        first.Start();
        second.Start();
        bool secondStartedWhileFirstWrites = secondDumpStarted.Wait(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
        firstDumpMayFinish.Set();
        first.Join();
        second.Join();

        // Assert
        secondStartedWhileFirstWrites.Should().BeFalse(
            "a second write must wait for the write in progress to end");
        started.Should().Be(2);
    }
}
