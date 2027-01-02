namespace Spice86.Tests.Dos;

using FluentAssertions;

using NSubstitute;

using Spice86.Audio.Common;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.CdRom;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.InterruptHandlers.Mscdex;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.Mmu;
using Spice86.Shared.Emulator.Storage.CdRom;
using Spice86.Shared.Interfaces;
using Spice86.Shared.Utils;
using Spice86.Tests.Utility;

using Xunit;

/// <summary>
/// Checks that a restored CD-ROM drive plays, reports and answers as it did when its state was captured.
/// </summary>
public sealed class CdRomDriveStateTests {
    private const ushort RequestSegment = 0x2000;
    private const ushort BufferSegment = 0x2100;
    private const int FramesPerSector = 588;

    [Fact]
    public void PlaybackGoesOnFromTheCapturedPosition() {
        // Arrange
        using TempFile tempFile = new("cdrom-state-playing");
        CdRomDrive drive = CdRomTestFixture.CreateAudioCueBinDrive(tempFile, CdRomTestFixture.CreateAudioDiscBytes(20),
            out ICdRomImage image, out Action<int> audioCallback, out SoundChannel channel, out State clockState);
        using (image) {
            drive.PlayAudio(2, 10);
            clockState.Cycles += 3;
            CdRomDriveState captured = drive.CaptureState();

            // Act
            drive.StopAudio();
            drive.PlayAudio(0, 1);
            clockState.Cycles += 1;
            audioCallback(FramesPerSector);
            bool enabledAfterTheEnd = channel.IsEnabled;
            drive.RestoreState(captured);
            CdRomDriveState restored = drive.CaptureState();
            bool enabledAfterRestore = channel.IsEnabled;
            clockState.Cycles += 1;

            // Assert
            captured.AudioPlayback.Should().Be(new CdAudioPlaybackState(2, 12, 5, CdAudioStatus.Playing));
            restored.Should().Be(captured);
            enabledAfterTheEnd.Should().BeFalse();
            enabledAfterRestore.Should().BeTrue();
            drive.GetAudioStatus().CurrentLba.Should().Be(6);
        }
    }

    [Theory]
    [InlineData(CdAudioStatus.Paused)]
    [InlineData(CdAudioStatus.Stopped)]
    public void ADriveThatDidNotPlayIsSilentAfterTheRestore(CdAudioStatus status) {
        // Arrange
        using TempFile tempFile = new("cdrom-state-silent");
        CdRomDrive drive = CdRomTestFixture.CreateAudioCueBinDrive(tempFile, CdRomTestFixture.CreateAudioDiscBytes(20),
            out ICdRomImage image, out Action<int> audioCallback, out SoundChannel channel, out State clockState);
        using (image) {
            drive.PlayAudio(2, 10);
            clockState.Cycles += 1;
            if (status == CdAudioStatus.Paused) {
                drive.PauseAudio();
            } else {
                drive.StopAudio();
            }
            CdRomDriveState captured = drive.CaptureState();

            // Act
            drive.PlayAudio(0, 20);
            drive.RestoreState(captured);
            audioCallback(FramesPerSector);

            // Assert
            channel.IsEnabled.Should().BeFalse();
            drive.CaptureState().Should().Be(captured);
            drive.GetAudioStatus().Status.Should().Be(status);
            drive.GetAudioStatus().CurrentLba.Should().Be(3);
        }
    }

    [Fact]
    public void TheDiscInTheDriveAndTheDoorFlagsComeBack() {
        // Arrange
        ICdRomImage first = Substitute.For<ICdRomImage>();
        ICdRomImage second = Substitute.For<ICdRomImage>();
        CdRomDrive drive = CdRomTestFixture.CreateDrive(first, out _, out _, out _);
        drive.AddImage(second);
        drive.MediaState.ReadAndClearMediaChanged();
        drive.MediaState.IsLocked = true;
        CdRomDriveState captured = drive.CaptureState();

        // Act
        drive.SwapToNextDisc();
        drive.MediaState.IsLocked = false;
        drive.MediaState.IsDoorOpen = true;
        drive.RestoreState(captured);

        // Assert
        captured.AudioPlayback.Should().BeNull();
        drive.Image.Should().BeSameAs(first);
        drive.MediaState.MediaChanged.Should().BeFalse();
        drive.MediaState.IsLocked.Should().BeTrue();
        drive.MediaState.IsDoorOpen.Should().BeFalse();
        drive.SwapToNextDisc();
        drive.Image.Should().BeSameAs(second);
    }

    [Fact]
    public void AStateOfADiscTheDriveDoesNotHaveIsRefusedAndChangesNothing() {
        // Arrange
        ICdRomImage first = Substitute.For<ICdRomImage>();
        CdRomDrive drive = CdRomTestFixture.CreateDrive(first, out _, out _, out _);
        drive.PlayAudio(1, 2);
        CdRomDriveState before = drive.CaptureState();
        Mscdex mscdex = CreateMscdex(drive, out _, out _);
        MscdexState captured = mscdex.CaptureState();
        CdRomDriveState secondDisc = before with { ImageIndex = 1, AudioPlayback = null };

        // Act
        Action restoreDrive = () => drive.RestoreState(secondDisc);
        Action restoreMscdex = () => mscdex.RestoreState(captured with {
            Drives = [captured.Drives[0] with { Drive = secondDisc }]
        });

        // Assert
        restoreDrive.Should().Throw<InvalidOperationException>();
        restoreMscdex.Should().Throw<InvalidOperationException>();
        drive.CaptureState().Should().Be(before);
    }

    [Fact]
    public void AStateWithADriveThatIsNotMountedIsRefusedAndChangesNothing() {
        // Arrange
        CdRomDrive drive = CdRomTestFixture.CreateDrive(Substitute.For<ICdRomImage>(), out _, out _, out _);
        Mscdex mscdex = CreateMscdex(drive, out _, out _);
        MscdexState captured = mscdex.CaptureState();
        drive.PlayAudio(1, 2);

        // Act
        Action restore = () => mscdex.RestoreState(captured with {
            Drives = [captured.Drives[0], captured.Drives[0] with { DriveLetter = 'E' }]
        });

        // Assert
        restore.Should().Throw<KeyNotFoundException>();
        drive.IsAudioPlaying.Should().BeTrue();
    }

    [Fact]
    public void ProgramsReachTheSameDrivesAfterOneWasMountedAgain() {
        // Arrange
        CdRomDrive driveE = CdRomTestFixture.CreateDrive(Substitute.For<ICdRomImage>(), out _, out _, out _);
        CdRomDrive driveD = CdRomTestFixture.CreateDrive(Substitute.For<ICdRomImage>(), out _, out _, out _);
        Mscdex mscdex = CreateMscdex(driveD, out State state, out _);
        mscdex.AddDrive(new MscdexDriveEntry('E', 4, driveE));
        MscdexState captured = mscdex.CaptureState();

        // Act
        mscdex.AddDrive(new MscdexDriveEntry('D', 3, driveD));
        ushort firstDriveAfterMount = ReadFirstDriveIndex(mscdex, state);
        mscdex.RestoreState(captured);

        // Assert
        firstDriveAfterMount.Should().Be(4);
        ReadFirstDriveIndex(mscdex, state).Should().Be(3);
        mscdex.Drives.Should().HaveCount(2);
    }

    [Fact]
    public void ProgramsReadTheCapturedAudioSessionAndChannelControlAfterTheRestore() {
        // Arrange
        CdRomDrive drive = CdRomTestFixture.CreateDrive(Substitute.For<ICdRomImage>(), out _, out SoundChannel channel, out _);
        Mscdex mscdex = CreateMscdex(drive, out State state, out Memory memory);
        SetChannelControl(mscdex, state, memory, [1, 51, 0, 102, 2, 3, 3, 4]);
        PlayAudio(mscdex, state, memory, start: 300, length: 75);
        byte[] sessionAtCapture = ReadIoctl(mscdex, state, memory, MscdexIoctlInputCode.AudioStatus);
        byte[] controlAtCapture = ReadIoctl(mscdex, state, memory, MscdexIoctlInputCode.ChannelControl);
        MscdexState captured = mscdex.CaptureState();

        // Act
        SetChannelControl(mscdex, state, memory, [0, 255, 1, 255, 2, 255, 3, 255]);
        PlayAudio(mscdex, state, memory, start: 10, length: 20);
        byte[] sessionAfterChange = ReadIoctl(mscdex, state, memory, MscdexIoctlInputCode.AudioStatus);
        byte[] controlAfterChange = ReadIoctl(mscdex, state, memory, MscdexIoctlInputCode.ChannelControl);
        mscdex.RestoreState(captured);

        // Assert
        sessionAfterChange.Should().NotEqual(sessionAtCapture);
        controlAfterChange.Should().NotEqual(controlAtCapture);
        ReadIoctl(mscdex, state, memory, MscdexIoctlInputCode.AudioStatus).Should().Equal(sessionAtCapture);
        ReadIoctl(mscdex, state, memory, MscdexIoctlInputCode.ChannelControl).Should().Equal(controlAtCapture);
        channel.AppVolume.Should().Be(new AudioFrame(51 / 255.0f, 102 / 255.0f));
    }

    private static Mscdex CreateMscdex(ICdRomDrive drive, out State state, out Memory memory) {
        state = new State(CpuModel.INTEL_80286);
        memory = new Memory(new(), new Ram(0x200000), new A20Gate(), new RealModeMmu386(), false);
        Mscdex mscdex = new(state, memory, Substitute.For<ILogger>(), new DriveActivityNotifier());
        mscdex.AddDrive(new MscdexDriveEntry('D', 3, drive));
        return mscdex;
    }

    private static ushort ReadFirstDriveIndex(Mscdex mscdex, State state) {
        state.AL = 0x00;
        mscdex.Dispatch();
        return state.CX;
    }

    private static void PlayAudio(Mscdex mscdex, State state, Memory memory, uint start, uint length) {
        uint request = MemoryUtils.ToPhysicalAddress(RequestSegment, 0);
        memory.UInt8[request + MscdexRequestOffsets.RequestAddressingModeOffset] = 0;
        memory.UInt32[request + MscdexRequestOffsets.PlayAudioStartLbaOffset] = start;
        memory.UInt32[request + MscdexRequestOffsets.PlayAudioSectorCountOffset] = length;
        Send(mscdex, state, memory, MscdexDeviceDriverCommand.PlayAudio);
    }

    private static void SetChannelControl(Mscdex mscdex, State state, Memory memory, byte[] outputsAndVolumes) {
        uint buffer = MemoryUtils.ToPhysicalAddress(BufferSegment, 0);
        memory.UInt8[buffer] = (byte)MscdexIoctlOutputCode.ChannelControl;
        memory.LoadData(buffer + 1, outputsAndVolumes);
        SendIoctl(mscdex, state, memory, MscdexDeviceDriverCommand.IoctlOutput);
    }

    private static byte[] ReadIoctl(Mscdex mscdex, State state, Memory memory, MscdexIoctlInputCode code) {
        uint buffer = MemoryUtils.ToPhysicalAddress(BufferSegment, 0);
        memory.LoadData(buffer, new byte[16]);
        memory.UInt8[buffer] = (byte)code;
        SendIoctl(mscdex, state, memory, MscdexDeviceDriverCommand.IoctlInput);
        return memory.ReadRam(16, buffer);
    }

    private static void SendIoctl(Mscdex mscdex, State state, Memory memory, MscdexDeviceDriverCommand command) {
        uint request = MemoryUtils.ToPhysicalAddress(RequestSegment, 0);
        memory.UInt16[request + MscdexRequestOffsets.IoctlBufferPtrOffset] = 0;
        memory.UInt16[request + MscdexRequestOffsets.IoctlBufferPtrOffset + 2] = BufferSegment;
        Send(mscdex, state, memory, command);
    }

    private static void Send(Mscdex mscdex, State state, Memory memory, MscdexDeviceDriverCommand command) {
        state.AL = 0x10;
        state.ES = RequestSegment;
        state.BX = 0;
        uint request = MemoryUtils.ToPhysicalAddress(RequestSegment, 0);
        memory.UInt8[request + MscdexRequestOffsets.RequestSubunitOffset] = 0;
        memory.UInt8[request + MscdexRequestOffsets.RequestCommandOffset] = (byte)command;
        memory.UInt16[request + MscdexRequestOffsets.RequestStatusOffset] = 0;
        mscdex.Dispatch();
    }
}
