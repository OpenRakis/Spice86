namespace Spice86.Tests.Dos;

using FluentAssertions;

using Spice86.Core.Emulator.InterruptHandlers.Dos;
using Spice86.Core.Emulator.OperatingSystem;
using Spice86.Core.Emulator.OperatingSystem.Structures;
using Spice86.Tests.Dos.FileSystem;
using Spice86.Tests.Utility;

using System.Text;
using System.Text.Json;

using Xunit;

/// <summary>
/// Checks <see cref="DosFileManager.CaptureOpenFiles" /> and <see cref="DosFileManager.RestoreOpenFiles" /> through
/// the INT 21h file services. The job file table is in emulated memory, so the tests restore that memory too.
/// </summary>
public sealed class DosOpenFilesStateTests {
    private const string Content = "0123456789";
    private const byte ReadOnly = 0;
    private const byte WriteOnly = 1;
    private const byte ReadWrite = 2;
    private const byte CloseFunction = 0x3E;
    private const ushort ConHandle = 1;
    private const ushort BufferSegment = 0x4000;
    private const uint BufferAddress = 0x40000;
    private const uint ConventionalMemoryLength = 0xA0000;

    [Theory]
    [InlineData(ReadOnly, true, false)]
    [InlineData(WriteOnly, false, true)]
    [InlineData(ReadWrite, true, true)]
    public void RestoreAfterAJsonRoundTripReopensAClosedFileWithItsPositionAndAccess(byte accessMode, bool canRead,
        bool canWrite) {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        ushort handle = Open(fixture, "FILE.DAT", accessMode);
        Seek(fixture, SeekOrigin.Begin, handle, 4);
        byte[] memory = ReadMemory(fixture);
        string json = JsonSerializer.Serialize(fixture.DosFileManager.CaptureOpenFiles());

        // Act
        Close(fixture, handle);
        Restore(fixture, memory, json);

        // Assert
        Seek(fixture, SeekOrigin.Current, handle, 0).Should().Be(4);
        DosFile reopened = fixture.DosFileManager.OpenFiles.OfType<DosFile>().Should().ContainSingle().Subject;
        reopened.CanRead.Should().Be(canRead);
        reopened.CanWrite.Should().Be(canWrite);
        JsonSerializer.Serialize(JsonSerializer.Deserialize<DosOpenFilesState>(json)).Should().Be(json);
    }

    [Fact]
    public void RestoreBringsBackTheReferencesOfDuplicatedHandles() {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        ushort handle = Open(fixture, "FILE.DAT", ReadOnly);
        (ushort duplicate, bool duplicateFailed) = fixture.DosInt21Handler.DuplicateHandle(handle);
        (ushort forced, bool forceFailed) = fixture.DosInt21Handler.ForceDuplicateHandle(handle, 15);
        byte[] memory = ReadMemory(fixture);
        string json = JsonSerializer.Serialize(fixture.DosFileManager.CaptureOpenFiles());

        // Act
        Close(fixture, handle);
        Close(fixture, duplicate);
        Close(fixture, forced);
        Restore(fixture, memory, json);

        // Assert: the close service returns the number of references left
        duplicateFailed.Should().BeFalse();
        forceFailed.Should().BeFalse();
        Seek(fixture, SeekOrigin.Begin, handle, 7);
        Seek(fixture, SeekOrigin.Current, duplicate, 0).Should().Be(7);
        Close(fixture, handle).Should().Be(2);
        Close(fixture, duplicate).Should().Be(1);
        Seek(fixture, SeekOrigin.Current, forced, 0).Should().Be(7);
        Close(fixture, forced).Should().Be(0);
    }

    [Fact]
    public void RestoreKeepsOneFileSharedByTwoSlots() {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        DosFileManager files = fixture.DosFileManager;
        ushort slot = (ushort)(files.OpenFileOrDevice("FILE.DAT", default).Value ?? 0);
        ushort otherSlot = (ushort)(files.DuplicateFileHandle(slot).Value ?? 0);
        DosOpenFilesState captured = files.CaptureOpenFiles();

        // Act
        files.CloseFileOrDevice(slot);
        files.CloseFileOrDevice(otherSlot);
        files.RestoreOpenFiles(captured);

        // Assert
        captured.DiskFiles.Should().ContainSingle();
        files.OpenFiles[slot].Should().NotBeNull();
        files.OpenFiles[otherSlot].Should().BeSameAs(files.OpenFiles[slot]);
        files.CloseFileOrDevice(slot).RefCount.Should().Be(1);
        files.MoveFilePointerUsingHandle(SeekOrigin.Begin, otherSlot, 3).Value.Should().Be(3);
    }

    [Fact]
    public void RestoreBringsBackAMovedDevicePositionInTheSameSlot() {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        ushort handle = Open(fixture, "CON", ReadWrite);
        Seek(fixture, SeekOrigin.Begin, handle, 0x12345);
        Seek(fixture, SeekOrigin.Begin, ConHandle, 0x77);
        byte[] memory = ReadMemory(fixture);
        string json = JsonSerializer.Serialize(fixture.DosFileManager.CaptureOpenFiles());

        // Act
        Seek(fixture, SeekOrigin.Begin, ConHandle, 1);
        Close(fixture, handle);
        ushort fileInTheSlot = Open(fixture, "FILE.DAT", ReadOnly);
        Restore(fixture, memory, json);

        // Assert
        fileInTheSlot.Should().Be(handle);
        Seek(fixture, SeekOrigin.Current, handle, 0).Should().Be(0x12345);
        Seek(fixture, SeekOrigin.Current, ConHandle, 0).Should().Be(0x77);
        fixture.DosInt21Handler.WriteFile(handle, 2, BufferSegment, 0).failed.Should().BeFalse();
        Seek(fixture, SeekOrigin.Current, handle, 0).Should().Be(0x12347);
    }

    [Fact]
    public void RestoreClosesFilesOpenedSinceTheCaptureAndGivesTheNextOpenTheSameSlot() {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        string newHostPath = directory.CreateTextFile("NEW.DAT", Content);
        using DosTestFixture fixture = CreateFixture(directory);
        DosFileManager files = fixture.DosFileManager;
        ushort first = Open(fixture, "FILE.DAT", ReadOnly);
        Open(fixture, "FILE.DAT", ReadOnly);
        Close(fixture, first);
        byte[] memory = ReadMemory(fixture);
        string json = JsonSerializer.Serialize(files.CaptureOpenFiles());

        // Act
        uint? slotAfterCapture = files.OpenFileOrDevice("NEW.DAT", default).Value;
        files.OpenFileOrDevice("NEW.DAT", default);
        VirtualFileBase?[] openedFiles = files.OpenFiles.Where(file => file?.Name.EndsWith("NEW.DAT") == true).ToArray();
        Restore(fixture, memory, json);

        // Assert: Windows refuses to open a file without sharing while another handle to it is open
        openedFiles.Should().HaveCount(2).And.OnlyContain(file => file != null && !file.CanRead);
        using (FileStream exclusive = new(newHostPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
            exclusive.CanWrite.Should().BeTrue();
        }
        files.OpenFileOrDevice("NEW.DAT", default).Value.Should().Be(slotAfterCapture);
    }

    [Fact]
    public void RestoreWithAMissingHostFileThrowsWithItsPathAndLeavesTheTableAsItIs() {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        string otherHostPath = directory.CreateTextFile("OTHER.DAT", Content);
        using DosTestFixture fixture = CreateFixture(directory);
        DosFileManager files = fixture.DosFileManager;
        ushort kept = Open(fixture, "FILE.DAT", ReadWrite);
        ushort missing = Open(fixture, "OTHER.DAT", ReadWrite);
        DosOpenFilesState captured = files.CaptureOpenFiles();
        Close(fixture, missing);
        File.Delete(otherHostPath);
        Seek(fixture, SeekOrigin.Begin, kept, 6);
        string before = JsonSerializer.Serialize(files.CaptureOpenFiles());

        // Act
        Action restore = () => files.RestoreOpenFiles(captured);

        // Assert
        restore.Should().Throw<InvalidOperationException>().WithMessage(@"*C:\OTHER.DAT*");
        File.Exists(otherHostPath).Should().BeFalse();
        JsonSerializer.Serialize(files.CaptureOpenFiles()).Should().Be(before);
        Read(fixture, kept, 2).Should().Be("67");
    }

    [Theory]
    [InlineData(@"C:\..\OUTSIDE.DAT")]
    [InlineData(@"Q:\FILE.DAT")]
    [InlineData("FILE.DAT")]
    public void RestoreRefusesAPathThatIsNotOnAMountedDrive(string path) {
        // Arrange: the first path names an existing host file next to the mounted folder
        using TempFile parent = new("DosOpenFilesState");
        parent.CreateTextFile("OUTSIDE.DAT", Content);
        string mounted = parent.CreateDirectory("mounted");
        File.WriteAllText(Path.Join(mounted, "FILE.DAT"), Content);
        using DosTestFixture fixture = new(mounted);
        fixture.ProcessManager.CreateRootCommandComPsp();
        Open(fixture, "FILE.DAT", ReadOnly);
        DosOpenFilesState captured = fixture.DosFileManager.CaptureOpenFiles();
        DosOpenFilesState changed = captured with {
            DiskFiles = [captured.DiskFiles[0] with { FullDosPath = path }]
        };

        // Act
        Action restore = () => fixture.DosFileManager.RestoreOpenFiles(changed);

        // Assert
        restore.Should().Throw<InvalidOperationException>().WithMessage($"*{path}*");
    }

    [Fact]
    public void RestoreFindsAFileOpenedByRelativeNameAfterTheCurrentDirectoryChanged() {
        // Arrange: both folders have a file with the name the program gave
        using TempFile directory = CreateDirectoryWithFile();
        string subDirectory = directory.CreateDirectory("SUB");
        File.WriteAllText(Path.Join(subDirectory, "FILE.DAT"), "abcdefghij");
        using DosTestFixture fixture = CreateFixture(directory);
        fixture.DosFileManager.SetCurrentDir(@"C:\SUB").IsError.Should().BeFalse();
        ushort handle = Open(fixture, "FILE.DAT", ReadWrite);
        Read(fixture, handle, 2).Should().Be("ab");
        DosOpenFilesState captured = fixture.DosFileManager.CaptureOpenFiles();
        fixture.DosFileManager.SetCurrentDir(@"C:\").IsError.Should().BeFalse();

        // Act
        fixture.DosFileManager.RestoreOpenFiles(captured);

        // Assert
        Read(fixture, handle, 2).Should().Be("cd");
    }

    [Fact]
    public void RestoreReopensAFileOfAMemoryDrive() {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        MemoryDrive drive = new() { DriveLetter = 'Y' };
        drive.AddFile("MEMORY.DAT", Encoding.ASCII.GetBytes(Content));
        fixture.DriveManager.MountMemoryDrive(drive);
        ushort handle = Open(fixture, @"Y:\MEMORY.DAT", ReadOnly);
        Read(fixture, handle, 3).Should().Be("012");
        byte[] memory = ReadMemory(fixture);
        string json = JsonSerializer.Serialize(fixture.DosFileManager.CaptureOpenFiles());

        // Act
        Close(fixture, handle);
        Restore(fixture, memory, json);

        // Assert
        Read(fixture, handle, 3).Should().Be("345");
    }

    [Fact]
    public void ClosingTheFilesBeforeRestoringTheHostFilesKeepsPendingWritesOutOfThem() {
        // Arrange: the write before the capture is pending too, so the host copy needs the capture to write it
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        string hostPath = Path.Join(directory.Path, "FILE.DAT");
        ushort handle = Open(fixture, "FILE.DAT", ReadWrite);
        Write(fixture, handle, "AB");
        byte[] memory = ReadMemory(fixture);
        string json = JsonSerializer.Serialize(fixture.DosFileManager.CaptureOpenFiles());
        byte[] hostContent = ReadShared(hostPath);

        // Act
        Write(fixture, handle, "XYZ");
        fixture.DosFileManager.CloseAllOpenFiles();
        File.WriteAllBytes(hostPath, hostContent);
        Restore(fixture, memory, json);

        // Assert
        Encoding.ASCII.GetString(hostContent).Should().Be("AB23456789");
        Encoding.ASCII.GetString(ReadShared(hostPath)).Should().Be("AB23456789");
        Read(fixture, handle, 3).Should().Be("234");
        fixture.DosInt21Handler.WriteFile(ConHandle, 1, BufferSegment, 0).Should().Be(((ushort)1, false));
    }

    [Fact]
    public void CaptureOfAClosedFileThrows() {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        Open(fixture, "FILE.DAT", ReadOnly);
        fixture.DosFileManager.CloseAllOpenFiles();

        // Act
        Action capture = () => fixture.DosFileManager.CaptureOpenFiles();

        // Assert
        capture.Should().Throw<InvalidOperationException>().WithMessage("*FILE.DAT*closed*");
    }

    [Fact]
    public void AReaderReadsTheSameDataAfterTheCaptureAndAfterTheRestore() {
        // Arrange: the first read fills the reader's buffer before the other handle writes
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        ushort reader = Open(fixture, "FILE.DAT", ReadOnly);
        ushort writer = Open(fixture, "FILE.DAT", ReadWrite);
        Read(fixture, reader, 2).Should().Be("01");
        Seek(fixture, SeekOrigin.Begin, writer, 2);
        Write(fixture, writer, "XY");
        byte[] memory = ReadMemory(fixture);
        string json = JsonSerializer.Serialize(fixture.DosFileManager.CaptureOpenFiles());

        // Act
        string afterCapture = Read(fixture, reader, 2);
        Restore(fixture, memory, json);
        string afterRestore = Read(fixture, reader, 2);

        // Assert
        afterRestore.Should().Be("XY");
        afterCapture.Should().Be(afterRestore);
    }

    [Fact]
    public void RestoreWithAPositionTheFileRefusesThrowsAndClosesTheFilesItOpened() {
        // Arrange: the host file is opened before the file that refuses its position
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        MemoryDrive drive = new() { DriveLetter = 'Y' };
        drive.AddFile("MEMORY.DAT", Encoding.ASCII.GetBytes(Content));
        fixture.DriveManager.MountMemoryDrive(drive);
        ushort hostFile = Open(fixture, "FILE.DAT", ReadOnly);
        ushort memoryFile = Open(fixture, @"Y:\MEMORY.DAT", ReadOnly);
        DosOpenFilesState captured = fixture.DosFileManager.CaptureOpenFiles();
        DosOpenFilesState changed = captured with {
            DiskFiles = [captured.DiskFiles[0], captured.DiskFiles[1] with { Position = long.MaxValue }]
        };
        Close(fixture, hostFile);
        Close(fixture, memoryFile);

        // Act
        Action restore = () => fixture.DosFileManager.RestoreOpenFiles(changed);

        // Assert
        restore.Should().Throw<InvalidOperationException>();
        CanOpenAlone(Path.Join(directory.Path, "FILE.DAT")).Should().BeTrue();
    }

    [Theory]
    [InlineData("no slots")]
    [InlineData("no disk files")]
    [InlineData("slot used twice")]
    [InlineData("disk file in no slot")]
    public void RestoreOfAnInvalidStateThrowsAndOpensNoFile(string problem) {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        ushort handle = Open(fixture, "FILE.DAT", ReadOnly);
        DosOpenFilesState captured = fixture.DosFileManager.CaptureOpenFiles();
        DosOpenFileSlotState fileSlot = captured.Slots.Single(slot => slot.DiskFileIndex is not null);
        DosOpenFilesState changed = problem switch {
            "no slots" => captured with { Slots = default },
            "no disk files" => captured with { DiskFiles = default },
            "slot used twice" => captured with { Slots = captured.Slots.Add(fileSlot) },
            _ => captured with { Slots = captured.Slots.Remove(fileSlot) }
        };
        Close(fixture, handle);

        // Act
        Action restore = () => fixture.DosFileManager.RestoreOpenFiles(changed);

        // Assert
        restore.Should().Throw<InvalidOperationException>();
        CanOpenAlone(Path.Join(directory.Path, "FILE.DAT")).Should().BeTrue();
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"Name\":\"FILE.DAT\",\"Access\":1}")]
    public void RestoreOfAStateWithAnIncompleteDiskFileThrows(string diskFile) {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        DosOpenFilesState state = JsonSerializer.Deserialize<DosOpenFilesState>(
            $"{{\"DiskFiles\":[{diskFile}],\"Slots\":[{{\"Slot\":7,\"DiskFileIndex\":0}}]}}")
            ?? throw new InvalidOperationException("The JSON holds no state.");

        // Act
        Action restore = () => fixture.DosFileManager.RestoreOpenFiles(state);

        // Assert
        restore.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void CaptureOfAFileFromAnotherFloppyThrows() {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        MountTwoFloppies(fixture);
        Open(fixture, @"A:\DATA.DAT", ReadOnly);
        fixture.DriveManager.SwapFloppyToIndex('A', 1);

        // Act
        Action capture = () => fixture.DosFileManager.CaptureOpenFiles();

        // Assert
        capture.Should().Throw<InvalidOperationException>().WithMessage("*DATA.DAT*");
    }

    [Fact]
    public void RestoreWithAnotherFloppyThrowsAndLeavesTheTableAsItIs() {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        MountTwoFloppies(fixture);
        ushort handle = Open(fixture, @"A:\DATA.DAT", ReadOnly);
        DosOpenFilesState captured = fixture.DosFileManager.CaptureOpenFiles();
        fixture.DriveManager.SwapFloppyToIndex('A', 1);

        // Act
        Action restore = () => fixture.DosFileManager.RestoreOpenFiles(captured);

        // Assert
        restore.Should().Throw<InvalidOperationException>().WithMessage("*DATA.DAT*");
        Read(fixture, handle, 3).Should().Be("one");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaptureOfARenamedFileThrows(bool createAnotherFile) {
        // Arrange
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows does not rename a file DOS has open.");
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        string hostPath = Path.Join(directory.Path, "FILE.DAT");
        Open(fixture, "FILE.DAT", ReadWrite);
        File.Move(hostPath, Path.Join(directory.Path, "RENAMED.DAT"));
        if (createAnotherFile) {
            File.WriteAllText(hostPath, "another file");
        }

        // Act
        Action capture = () => fixture.DosFileManager.CaptureOpenFiles();

        // Assert
        capture.Should().Throw<InvalidOperationException>().WithMessage("*FILE.DAT*");
    }

    [Fact]
    public void CaptureOfAFileReplacedByOneOfTheSameSizeAndTimeThrows() {
        // Arrange
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux tells such files apart.");
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        string hostPath = Path.Join(directory.Path, "FILE.DAT");
        Open(fixture, "FILE.DAT", ReadOnly);
        DateTime writeTime = File.GetLastWriteTimeUtc(hostPath);
        File.Delete(hostPath);
        File.WriteAllText(hostPath, "abcdefghij");
        File.SetLastWriteTimeUtc(hostPath, writeTime);

        // Act
        Action capture = () => fixture.DosFileManager.CaptureOpenFiles();

        // Assert
        capture.Should().Throw<InvalidOperationException>().WithMessage("*FILE.DAT*");
    }

    [Fact]
    public void CaptureOfAFileWithAPendingWriteThatMakesItLongerKeepsItsPosition() {
        // Arrange
        using TempFile directory = CreateDirectoryWithFile();
        using DosTestFixture fixture = CreateFixture(directory);
        ushort handle = Open(fixture, "FILE.DAT", WriteOnly);
        Write(fixture, handle, "longer than the content");

        // Act
        DosOpenFilesState captured = fixture.DosFileManager.CaptureOpenFiles();

        // Assert
        captured.DiskFiles.Should().ContainSingle().Which.Position.Should().Be("longer than the content".Length);
    }

    private static void MountTwoFloppies(DosTestFixture fixture) {
        byte[] first = new Fat12ImageBuilder().WithFile("DATA.DAT", Encoding.ASCII.GetBytes("one")).Build();
        byte[] second = new Fat12ImageBuilder().WithFile("DATA.DAT", Encoding.ASCII.GetBytes("two")).Build();
        fixture.DriveManager.MountFloppyImage('A', first, "first.img");
        fixture.DriveManager.AddFloppyImage('A', second, "second.img");
    }

    private static bool CanOpenAlone(string path) {
        try {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        } catch (IOException) {
            return false;
        }
    }

    private static TempFile CreateDirectoryWithFile() {
        TempFile directory = new("DosOpenFilesState");
        directory.CreateTextFile("FILE.DAT", Content);
        return directory;
    }

    private static DosTestFixture CreateFixture(TempFile directory) {
        DosTestFixture fixture = new(directory.Path);
        fixture.ProcessManager.CreateRootCommandComPsp();
        return fixture;
    }

    private static byte[] ReadMemory(DosTestFixture fixture) =>
        fixture.Memory.ReadRam(ConventionalMemoryLength, 0);

    private static void Restore(DosTestFixture fixture, byte[] memory, string json) {
        fixture.Memory.WriteRam(memory, 0);
        DosOpenFilesState state = JsonSerializer.Deserialize<DosOpenFilesState>(json)
            ?? throw new InvalidOperationException("The JSON holds no state.");
        fixture.DosFileManager.RestoreOpenFiles(state);
    }

    private static ushort Open(DosTestFixture fixture, string name, byte accessMode) {
        (ushort handle, bool failed) = fixture.DosInt21Handler.OpenFile(accessMode, name);
        failed.Should().BeFalse();
        return handle;
    }

    private static int Close(DosTestFixture fixture, ushort handle) {
        (ushort ax, bool failed) = fixture.DosInt21Handler.CloseFile(handle, CloseFunction);
        failed.Should().BeFalse();
        return ax & 0xFF;
    }

    private static int Seek(DosTestFixture fixture, SeekOrigin origin, ushort handle, int offset) {
        (ushort low, ushort high, bool failed) = fixture.DosInt21Handler.SeekFile(origin, handle,
            (ushort)(offset >> 16), (ushort)offset);
        failed.Should().BeFalse();
        return (high << 16) | low;
    }

    private static string Read(DosTestFixture fixture, ushort handle, ushort length) {
        fixture.DosInt21Handler.ReadFile(handle, length, BufferSegment, 0).Should().Be((length, false));
        return Encoding.ASCII.GetString(fixture.Memory.ReadRam(length, BufferAddress));
    }

    private static void Write(DosTestFixture fixture, ushort handle, string text) {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        fixture.Memory.WriteRam(bytes, BufferAddress);
        fixture.DosInt21Handler.WriteFile(handle, (ushort)bytes.Length, BufferSegment, 0)
            .Should().Be(((ushort)bytes.Length, false));
    }

    private static byte[] ReadShared(string path) {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        byte[] content = new byte[stream.Length];
        stream.ReadExactly(content);
        return content;
    }
}
