namespace Spice86.Tests.Dos;

using System;
using System.Linq;

using FluentAssertions;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.CdRom;
using Spice86.Shared.Emulator.Storage.CdRom;
using Spice86.Tests.Dos.FileSystem;
using Spice86.Tests.Utility;

using Xunit;

public class CueBinImageLayoutTests {
    private const int RawSectorSize = 2352;

    [Fact]
    public void ImgMount_CueWithOneFilePerTrack_FindsFilesOfTheDataTrack() {
        // Arrange
        using TempFile tempFile = new("cue_file_per_track_mount");
        using TempFile driveC = new("cue_file_per_track_c");
        using DosTestFixture fixture = new(driveC.Path);
        string isoPath = CdRomTestFixture.CreateIsoFile(tempFile);
        tempFile.CreateFile("audio.bin", new byte[RawSectorSize * 200]);
        string cuePath = tempFile.CreateTextFile("disc.cue",
            $"FILE \"{isoPath}\" BINARY\r\n" +
            "  TRACK 01 MODE1/2048\r\n" +
            "    INDEX 01 00:00:00\r\n" +
            "FILE \"audio.bin\" BINARY\r\n" +
            "  TRACK 02 AUDIO\r\n" +
            "    INDEX 00 00:00:00\r\n" +
            "    INDEX 01 00:02:00\r\n");

        // Act
        fixture.ProcessManager.BatchExecutionEngine.TryExecuteCommandLine($"IMGMOUNT D \"{cuePath}\" -t cue", out _);
        bool exists = fixture.DosFileManager.FileOrDeviceExists("D:\\README.TXT");
        fixture.ProcessManager.BatchExecutionEngine.TryExecuteCommandLine("IMGMOUNT -u D:", out _);

        // Assert
        exists.Should().BeTrue();
    }

    [Fact]
    public void CueWithOneFilePerTrack_PlacesEachFileAfterThePreviousOne() {
        // Arrange
        using TempFile tempFile = new("cue_file_per_track");
        tempFile.CreateFile("track1.bin", CreateNumberedSectors(100, 1));
        tempFile.CreateFile("track2.bin", CreateNumberedSectors(200, 2));
        tempFile.CreateFile("track3.bin", CreateNumberedSectors(50, 3));
        string cuePath = tempFile.CreateTextFile("disc.cue",
            "FILE \"track1.bin\" BINARY\r\n" +
            "  TRACK 01 MODE1/2352\r\n" +
            "    INDEX 01 00:00:00\r\n" +
            "FILE \"track2.bin\" BINARY\r\n" +
            "  TRACK 02 AUDIO\r\n" +
            "    INDEX 00 00:00:00\r\n" +
            "    INDEX 01 00:02:00\r\n" +
            "FILE \"track3.bin\" BINARY\r\n" +
            "  TRACK 03 AUDIO\r\n" +
            "    INDEX 01 00:00:00\r\n");

        // Act
        using CueBinImage image = new(cuePath);

        // Assert
        image.Tracks.Select(track => (track.StartLba, track.LengthSectors)).Should()
            .Equal((0, 100), (250, 50), (300, 50));
        image.TotalSectors.Should().Be(350);
        ReadSectorMark(image, 250).Should().Be((2, 150));
        ReadSectorMark(image, 300).Should().Be((3, 0));
    }

    [Fact]
    public void CueWithOneFile_StartsEachTrackAtItsIndexInTheFile() {
        // Arrange
        using TempFile tempFile = new("cue_single_file");
        tempFile.CreateFile("disc.bin", CreateNumberedSectors(600, 1));
        string cuePath = tempFile.CreateTextFile("disc.cue",
            "FILE \"disc.bin\" BINARY\r\n" +
            "  TRACK 01 MODE1/2352\r\n" +
            "    INDEX 01 00:00:00\r\n" +
            "  TRACK 02 AUDIO\r\n" +
            "    INDEX 00 00:02:00\r\n" +
            "    INDEX 01 00:04:00\r\n" +
            "  TRACK 03 AUDIO\r\n" +
            "    INDEX 01 00:06:00\r\n");

        // Act
        using CueBinImage image = new(cuePath);

        // Assert
        image.Tracks.Select(track => (track.StartLba, track.LengthSectors)).Should()
            .Equal((0, 150), (300, 150), (450, 150));
        image.TotalSectors.Should().Be(600);
        ReadSectorMark(image, 300).Should().Be((1, 300));
        ReadSectorMark(image, 450).Should().Be((1, 450));
    }

    [Fact]
    public void CueWithPregapDirective_MovesTheTrackOnTheDiscButNotInTheFile() {
        // Arrange
        using TempFile tempFile = new("cue_pregap");
        tempFile.CreateFile("disc.bin", CreateNumberedSectors(300, 1));
        string cuePath = tempFile.CreateTextFile("disc.cue",
            "FILE \"disc.bin\" BINARY\r\n" +
            "  TRACK 01 MODE1/2352\r\n" +
            "    INDEX 01 00:00:00\r\n" +
            "  TRACK 02 AUDIO\r\n" +
            "    PREGAP 00:02:00\r\n" +
            "    INDEX 01 00:02:00\r\n");

        // Act
        using CueBinImage image = new(cuePath);

        // Assert
        image.Tracks.Select(track => (track.StartLba, track.LengthSectors)).Should().Equal((0, 150), (300, 150));
        ReadSectorMark(image, 300).Should().Be((1, 150));
    }

    [Fact]
    public void CueWithPostgapDirective_MovesTheNextTrackAndTheLeadOut() {
        // Arrange
        using TempFile tempFile = new("cue_postgap");
        tempFile.CreateFile("track1.bin", CreateNumberedSectors(100, 1));
        tempFile.CreateFile("track2.bin", CreateNumberedSectors(50, 2));
        string cuePath = tempFile.CreateTextFile("disc.cue",
            "FILE \"track1.bin\" BINARY\r\n" +
            "  TRACK 01 MODE1/2352\r\n" +
            "    INDEX 01 00:00:00\r\n" +
            "    POSTGAP 00:02:00\r\n" +
            "FILE \"track2.bin\" BINARY\r\n" +
            "  TRACK 02 AUDIO\r\n" +
            "    INDEX 01 00:00:00\r\n" +
            "    POSTGAP 00:01:00\r\n");

        // Act
        using CueBinImage image = new(cuePath);

        // Assert
        image.Tracks.Select(track => (track.StartLba, track.LengthSectors)).Should().Equal((0, 100), (250, 50));
        image.TotalSectors.Should().Be(375);
        ReadSectorMark(image, 250).Should().Be((2, 0));
    }

    [Fact]
    public void Read_BeforeTheFirstIndexOfAFile_ReturnsTheSectorsOfTheFile() {
        // Arrange
        using TempFile tempFile = new("cue_file_prefix");
        tempFile.CreateFile("disc.bin", CreateNumberedSectors(100, 1));
        string cuePath = tempFile.CreateTextFile("disc.cue",
            "FILE \"disc.bin\" BINARY\r\n" +
            "  TRACK 01 AUDIO\r\n" +
            "    INDEX 01 00:00:50\r\n");

        // Act
        using CueBinImage image = new(cuePath);

        // Assert
        image.Tracks.Select(track => (track.StartLba, track.LengthSectors)).Should().Equal((50, 50));
        ReadSectorMark(image, 10).Should().Be((1, 10));
    }

    [Fact]
    public void PlayAudio_PlaysTheGapsBetweenTracks() {
        // Arrange
        using TempFile tempFile = new("cue_play_gaps");
        tempFile.CreateFile("disc.bin", CreateNumberedSectors(300, 1));
        string cuePath = tempFile.CreateTextFile("disc.cue",
            "FILE \"disc.bin\" BINARY\r\n" +
            "  TRACK 01 AUDIO\r\n" +
            "    INDEX 01 00:00:00\r\n" +
            "  TRACK 02 AUDIO\r\n" +
            "    INDEX 00 00:01:00\r\n" +
            "    INDEX 01 00:02:00\r\n" +
            "  TRACK 03 AUDIO\r\n" +
            "    PREGAP 00:02:00\r\n" +
            "    INDEX 01 00:03:00\r\n");
        using CueBinImage image = new(cuePath);
        CdRomDrive drive = CdRomTestFixture.CreateDrive(image, out _, out _, out State clockState);

        // Act
        drive.PlayAudio(0, 400);
        clockState.Cycles += 390;

        // Assert
        drive.GetAudioStatus().Status.Should().Be(CdAudioStatus.Playing);
        drive.GetAudioStatus().CurrentLba.Should().Be(390);
        ReadSectorMark(image, 100).Should().Be((1, 100), "the gap from INDEX 00 to INDEX 01 is stored in the file");
        ReadSectorMark(image, 300).Should().Be((0, 0), "a PREGAP is silence that is not in the file");
        ReadSectorMark(image, 375).Should().Be((1, 225));
    }

    /// <summary>Marks each raw sector with the file number and its index in the file.</summary>
    private static byte[] CreateNumberedSectors(int count, byte fileNumber) {
        byte[] data = new byte[count * RawSectorSize];
        for (int i = 0; i < count; i++) {
            data[i * RawSectorSize] = fileNumber;
            BitConverter.TryWriteBytes(data.AsSpan(i * RawSectorSize + 1), i);
        }
        return data;
    }

    private static (int File, int Sector) ReadSectorMark(CueBinImage image, int lba) {
        byte[] sector = new byte[RawSectorSize];
        image.Read(lba, sector, CdSectorMode.AudioRaw2352).Should().Be(RawSectorSize);
        return (sector[0], BitConverter.ToInt32(sector, 1));
    }
}
