namespace Spice86.Tests.Dos;

using FluentAssertions;

using Spice86.Shared.Emulator.Errors;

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
    [InlineData("< MISSING.TXT", "redirection")]
    [InlineData(">", "command line")]
    public void ProgramWhoseCommandLineCannotBeAppliedIsAFailedStart(string arguments, string reason) {
        RunFromTemporaryCDrive("HALT.COM", [HltOpcode], arguments,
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

    /// <summary>
    /// A command that already carries an extension is probed by its exact name only: the FOO.EXE.BAT shadow,
    /// which holds only a comment and would end normally, must not run when FOO.EXE is absent.
    /// </summary>
    [Fact]
    public void BatchFileWhoseFirstProgramIsMissingIsAFailedStart() {
        RunFromTemporaryCDrive("START.BAT", "FOO.EXE"u8.ToArray(), null,
            (spice86, programPath) => AssertRunReportsFailedStart(spice86, programPath, "FOO.EXE"),
            cDrive => File.WriteAllText(Path.Join(cDrive, "FOO.EXE.BAT"), "REM"));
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

    private static void RunFromTemporaryCDrive(string fileName, byte[] content, string? arguments,
        Action<Spice86DependencyInjection, string> assert, Action<string>? prepareCDrive = null) {
        string cDrive = Path.GetFullPath($"c_drive_{Guid.NewGuid():N}");
        Directory.CreateDirectory(cDrive);
        try {
            string programPath = Path.Join(cDrive, fileName);
            File.WriteAllBytes(programPath, content);
            prepareCDrive?.Invoke(cDrive);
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
