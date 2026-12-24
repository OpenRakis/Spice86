namespace Spice86.Tests.Dos;

using FluentAssertions;

using Spice86.Core.Emulator.Errors;
using Spice86.Shared.Emulator.Errors;

using System.Text;

using Xunit;

/// <summary>
/// Loading the startup program from the host folder mounted as C:.
/// </summary>
public class DosProgramLoaderTests {
    private const byte HltOpcode = 0xF4;
    private const ushort ComProgramEntryOffset = 0x0100;

    /// <summary>
    /// The command line takes the C: drive folder as typed, often relative to the working directory, while
    /// the program path is made absolute, so the loader must not assume both paths are spelled the same way.
    /// This is an initialization-only test, not an execution test.
    /// </summary>
    [Fact]
    public void ProgramIsLoadedWhenCDriveIsRelativeToWorkingDirectory() {
        string relativeCDrive = $"relative_c_drive_{Guid.NewGuid():N}";
        Directory.CreateDirectory(relativeCDrive);
        try {
            // Arrange
            string programPath = Path.GetFullPath(Path.Join(relativeCDrive, "HALT.COM"));
            File.WriteAllBytes(programPath, [HltOpcode]);

            // Act
            using Spice86Creator creator = new(
                binName: programPath,
                maxCycles: 1000L,
                installInterruptVectors: true,
                cDrive: relativeCDrive);
            using Spice86DependencyInjection spice86 = creator.Create();

            // Assert
            spice86.Machine.CpuState.IsRunning.Should().BeTrue("the program on the relative C: drive must be found and loaded");
            spice86.Machine.CpuState.IP.Should().Be(ComProgramEntryOffset, "a COM program starts at offset 0x100 of its PSP");
        } finally {
            Directory.Delete(relativeCDrive, true);
        }
    }

    /// <summary>
    /// A program outside the C: drive folder has no DOS path. Resolving its file name on C: instead would
    /// start whichever program of that name the C: folder holds, not the one the user selected.
    /// This is an initialization-only test, not an execution test.
    /// </summary>
    [Fact]
    public void ProgramOutsideOfCDriveIsNotReplacedByAProgramOfTheSameNameOnC() {
        string cDrive = Path.GetFullPath($"c_drive_{Guid.NewGuid():N}");
        string otherFolder = Path.GetFullPath($"outside_c_drive_{Guid.NewGuid():N}");
        Directory.CreateDirectory(cDrive);
        Directory.CreateDirectory(otherFolder);
        try {
            // Arrange
            File.WriteAllBytes(Path.Join(cDrive, "HALT.COM"), [HltOpcode]);
            string programPath = Path.Join(otherFolder, "HALT.COM");
            File.WriteAllBytes(programPath, [HltOpcode]);

            // Act
            using Spice86Creator creator = new(
                binName: programPath,
                maxCycles: 1000L,
                installInterruptVectors: true,
                cDrive: cDrive);
            using Spice86DependencyInjection spice86 = creator.Create();

            // Assert
            spice86.Machine.CpuState.IsRunning.Should().BeFalse("the selected program is not on the C: drive");
            AssertRunReportsFailedStart(spice86, programPath, "outside of the C: drive folder");
        } finally {
            Directory.Delete(cDrive, true);
            Directory.Delete(otherFolder, true);
        }
    }

    [Theory]
    [InlineData("HALT.COM", "< MISSING.TXT", "redirection")]
    [InlineData("HALT.COM", ">", "command line")]
    [InlineData("START.BAT", ">", "command line")]
    public void ProgramWhoseCommandLineCannotBeAppliedIsAFailedStart(string fileName, string arguments, string reason) {
        RunFromTemporaryCDrive(fileName, [HltOpcode], arguments,
            (spice86, programPath) => AssertRunReportsFailedStart(spice86, programPath, reason));
    }

    [Fact]
    public void ProgramThatNeedsTooMuchMemoryIsAFailedStart() {
        // MZ header of 2 paragraphs with no relocation, one 512-byte page of file, and a minimum
        // allocation of 0xF000 paragraphs.
        byte[] executable = new byte[512];
        new byte[] { (byte)'M', (byte)'Z', 0, 0, 1, 0, 0, 0, 2, 0, 0x00, 0xF0, 0xFF, 0xFF }.CopyTo(executable, 0);

        RunFromTemporaryCDrive("BIG.EXE", executable, null,
            (spice86, programPath) => AssertRunReportsFailedStart(spice86, programPath, "InsufficientMemory"));
    }

    [Theory]
    [InlineData("FOO.EXE\r\nBAR.EXE\r\nREM", "FOO.EXE")]
    [InlineData("FOO.BAT", "FOO.BAT")]
    [InlineData(":TOP\r\nFOO.EXE\r\nGOTO TOP", "FOO.EXE")]
    public void BatchFileThatStartsNoneOfItsProgramsIsAFailedStart(string script, string firstMissingProgram) {
        RunFromTemporaryCDrive("START.BAT", Encoding.ASCII.GetBytes(script), null,
            (spice86, programPath) => AssertRunReportsFailedStart(spice86, programPath, firstMissingProgram));
    }

    [Theory]
    [InlineData("HALT.COM", new byte[] { HltOpcode })]
    [InlineData("INTERNAL.BAT", new byte[] { (byte)'R', (byte)'E', (byte)'M' })]
    public void ProgramThatEndsNormallyIsNotAFailedStart(string fileName, byte[] content) {
        RunFromTemporaryCDrive(fileName, content, null, (spice86, _) => {
            Action run = spice86.ProgramExecutor.Run;

            spice86.ProgramExecutor.StartError.Should().BeNull();
            run.Should().NotThrow();
        });
    }

    /// <summary>
    /// COMMAND.COM searches for the program before it opens the redirections.
    /// </summary>
    [Theory]
    [InlineData("FOO.EXE")]
    [InlineData("FOO.BAT")]
    public void MissingProgramDoesNotOverwriteItsOutputRedirection(string missingProgram) {
        byte[] script = Encoding.ASCII.GetBytes($"ECHO KEEP> OUT.TXT\r\n{missingProgram} > OUT.TXT");

        RunFromTemporaryCDrive("START.BAT", script, null, (spice86, programPath) => {
            AssertRunReportsFailedStart(spice86, programPath, missingProgram);
            string outputFile = Path.Join(Path.GetDirectoryName(programPath), "OUT.TXT");
            File.ReadAllText(outputFile).Should().Contain("KEEP");
        });
    }

    [Fact]
    public void BatchFileThatLoopsAroundMissingProgramsAfterAProgramRanIsAFailedRun() {
        byte[] script = Encoding.ASCII.GetBytes("END.COM\r\n:TOP\r\nFOO.EXE | BAR.EXE\r\nGOTO TOP");

        RunFromTemporaryCDrive("START.BAT", script, null, (spice86, programPath) => {
            string cDrive = Path.GetDirectoryName(programPath) ?? string.Empty;
            Action run = spice86.ProgramExecutor.Run;

            spice86.ProgramExecutor.StartError.Should().BeNull("END.COM was loaded");
            run.Should().Throw<InvalidVMOperationException>().Which.Message.Should().Contain("FOO.EXE");
            Directory.GetFiles(cDrive, "*.TMP").Should().BeEmpty("the temporary file of the pipe must be deleted");
        }, ("END.COM", [0xB8, 0x00, 0x4C, 0xCD, 0x21]));
    }

    private static void RunFromTemporaryCDrive(string fileName, byte[] content, string? arguments,
        Action<Spice86DependencyInjection, string> assert, params (string Name, byte[] Content)[] otherFiles) {
        string cDrive = Path.GetFullPath($"c_drive_{Guid.NewGuid():N}");
        Directory.CreateDirectory(cDrive);
        try {
            string programPath = Path.Join(cDrive, fileName);
            File.WriteAllBytes(programPath, content);
            foreach ((string name, byte[] otherContent) in otherFiles) {
                File.WriteAllBytes(Path.Join(cDrive, name), otherContent);
            }
            using Spice86Creator creator = new(
                binName: programPath,
                maxCycles: 1000L,
                installInterruptVectors: true,
                cDrive: cDrive,
                exeArgs: arguments);
            using Spice86DependencyInjection spice86 = creator.Create();
            assert(spice86, programPath);
        } finally {
            Directory.Delete(cDrive, true);
        }
    }

    private static void AssertRunReportsFailedStart(Spice86DependencyInjection spice86, string programPath, string reason) {
        Action run = spice86.ProgramExecutor.Run;

        spice86.ProgramExecutor.StartError.Should().Contain(programPath).And.Contain(reason);
        run.Should().Throw<UnrecoverableException>().Which.Message.Should().Be(spice86.ProgramExecutor.StartError);
    }
}
