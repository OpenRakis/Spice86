namespace Spice86.Tests.Dos;

using FluentAssertions;

using Spice86.Core.Emulator.OperatingSystem.Structures;
using Spice86.Tests.Dos.FileSystem;
using Spice86.Tests.Utility;

using System;
using System.IO;

using Xunit;

public sealed class MountStatusBatchCommandTests : IDisposable {
    private readonly TempFile _tempFile;
    private readonly DosTestFixture _fixture;

    public MountStatusBatchCommandTests() {
        _tempFile = new TempFile("MountStatusTest");
        _fixture = new DosTestFixture(_tempFile.Path);
    }

    public void Dispose() {
        _fixture.Dispose();
        _tempFile.Dispose();
    }

    [Fact]
    public void Mount_NoArguments_ListsDriveLabels() {
        FolderDrive cDrive = _fixture.DriveManager.GetDrive<FolderDrive>('C');
        cDrive.Label = "HOSTDRV";

        string output = ExecuteAndReadOutput("MOUNT", "MOUNT.TXT");
        string expectedMountedPath = _tempFile.Path.Replace('\\', '/');

        output.Should().Contain("Label");
        output.Should().Contain("HOSTDRV");
        output.Should().Contain(expectedMountedPath);
    }

    [Fact]
    public void ImgMount_NoArguments_ListsMountedImageSetAndLabels() {
        string imagePath1 = Path.Join(_tempFile.Path, "DISK1.IMG");
        string imagePath2 = Path.Join(_tempFile.Path, "DISK2.IMG");
        byte[] imageData1 = new Fat12ImageBuilder().Build();
        byte[] imageData2 = new Fat12ImageBuilder().Build();
        File.WriteAllBytes(imagePath1, imageData1);
        File.WriteAllBytes(imagePath2, imageData2);

        _fixture.DriveManager.MountFloppyImage('A', imageData1, imagePath1);
        _fixture.DriveManager.AddFloppyImage('A', imageData2, imagePath2);

        FloppyDiskDrive floppyDrive = _fixture.DriveManager.GetDrive<FloppyDiskDrive>('A');
        floppyDrive.Label = "DISKSET";

        string output = ExecuteAndReadOutput("IMGMOUNT", "IMGMOUNT.TXT");

        output.Should().Contain("Label");
        output.Should().Contain("DISKSET");
        output.Should().Contain(imagePath1);
        output.Should().Contain(imagePath2);
    }

    [Fact]
    public void ImgMount_CdromAlias_WithAbsoluteCuePath_MountsCdRomDrive() {
        byte[] discBytes = CdRomTestFixture.CreateAudioDiscBytes(300);
        string imageDirectory = Path.Join(Path.GetTempPath(), $"Spice86_ImgMountCdromAlias_{Guid.NewGuid():N}");
        Directory.CreateDirectory(imageDirectory);
        string binPath = Path.Join(imageDirectory, "disc.bin");
        string cuePath = Path.Join(imageDirectory, "disc.cue");
        File.WriteAllBytes(binPath, discBytes);
        File.WriteAllText(cuePath,
            "FILE \"disc.bin\" BINARY\r\n" +
            "TRACK 01 AUDIO\r\n" +
            "INDEX 01 00:00:00\r\n");

        bool launched = _fixture.ProcessManager.BatchExecutionEngine.TryExecuteCommandLine(
            $"IMGMOUNT D \"{cuePath}\" -t cdrom", out _);

        launched.Should().BeFalse();
        bool hasCdRomDrive = _fixture.DriveManager.TryGetDrive<CdRomDosDrive>('D', out CdRomDosDrive? mountedDrive);
        hasCdRomDrive.Should().BeTrue();
        mountedDrive.Should().NotBeNull();
        _fixture.ProcessManager.BatchExecutionEngine.TryExecuteCommandLine("IMGMOUNT -u D:", out _);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void RemountCd_KeepsMscdexAndFilesAvailable(bool useBatchCommand, bool useImage) {
        string imagePath = CdRomTestFixture.CreateIsoFile(_tempFile);
        string folderPath = Path.Join(_tempFile.Path, "source");

        for (int i = 0; i < 2; i++) {
            if (useBatchCommand && useImage) {
                _fixture.ProcessManager.BatchExecutionEngine.TryExecuteCommandLine(
                    $"IMGMOUNT D \"{imagePath}\" -t iso", out _);
            } else if (useBatchCommand) {
                _fixture.ProcessManager.BatchExecutionEngine.TryExecuteCommandLine(
                    $"MOUNT D \"{folderPath}\" -t cdrom", out _);
            } else if (useImage) {
                _fixture.DriveManager.MountImageAsCdRom('D', imagePath);
            } else {
                _fixture.DriveManager.MountFolderAsCdRom('D', folderPath);
            }
        }

        try {
            _fixture.State.AX = 0x1500;
            _fixture.Dos.DosInt2FHandler.Run();
            _fixture.State.BX.Should().Be(1);

            _fixture.ProcessManager.BatchExecutionEngine.TryExecuteCommandLine(
                "COPY D:\\README.TXT C:\\RESULT.TXT", out _);
            File.ReadAllText(Path.Join(_tempFile.Path, "RESULT.TXT")).Should().Be("Spice86");
        } finally {
            _fixture.ProcessManager.BatchExecutionEngine.TryExecuteCommandLine("IMGMOUNT -u D:", out _);
        }
    }

    [Fact]
    public void LoadOverlay_FromCdRom_LoadsAndRelocatesImage() {
        string cdRoot = _tempFile.CreateDirectory("CD");
        File.Copy(Path.Join(AppContext.BaseDirectory, "Resources", "DosProcessManagerTests",
            "overlay_exe_image_with_relocation.bin"), Path.Join(cdRoot, "OVERLAY.EXE"));
        _fixture.DriveManager.MountFolderAsCdRom('D', cdRoot);
        const ushort parameterSegment = 0x2000;
        const ushort loadSegment = 0x4000;
        const ushort relocationFactor = 0x1234;
        _fixture.Memory.UInt16[0x20000] = loadSegment;
        _fixture.Memory.UInt16[0x20002] = relocationFactor;

        (ushort ax, ushort dx, bool failed) = _fixture.DosInt21Handler.LoadProgramOverlay(
            "D:\\OVERLAY.EXE", parameterSegment, 0, 0x4B03, 0);

        failed.Should().BeFalse();
        ax.Should().Be(0);
        dx.Should().Be(0);
        _fixture.Memory.UInt16[0x40000].Should().Be((ushort)(0x0042 + relocationFactor));
    }

    private string ExecuteAndReadOutput(string commandName, string outputFileName) {
        string dosOutputPath = $"C:\\{outputFileName}";

        bool launched = _fixture.ProcessManager.BatchExecutionEngine.TryExecuteCommandLine(
            $"{commandName} > {dosOutputPath}", out _);

        launched.Should().BeFalse();

        string hostOutputPath = Path.Join(_tempFile.Path, outputFileName);
        File.Exists(hostOutputPath).Should().BeTrue();
        return File.ReadAllText(hostOutputPath);
    }
}
