namespace Spice86.Tests.Dos;

using System;

using FluentAssertions;

using NSubstitute;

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

public class MscdexDeviceRequestTests {
    [Fact]
    public void AddDrive_ReplacesADriveByStoppingAndDisposingThePreviousImage() {
        // Arrange
        State state = new(CpuModel.INTEL_80286);
        IMemory memory = new Memory(new(), new Ram(0x200000), new A20Gate(), new RealModeMmu386(), false);
        Mscdex mscdex = new Mscdex(state, memory, Substitute.For<ILogger>(), new DriveActivityNotifier());
        ICdRomDrive previousDrive = Substitute.For<ICdRomDrive>();
        ICdRomImage previousImage = Substitute.For<ICdRomImage>();
        previousDrive.Image.Returns(previousImage);
        mscdex.AddDrive(new MscdexDriveEntry('D', 3, previousDrive));

        // Act
        mscdex.AddDrive(new MscdexDriveEntry('D', 3, Substitute.For<ICdRomDrive>()));

        // Assert
        previousDrive.Received(1).StopAudio();
        previousImage.Received(1).Dispose();
    }

    [Fact]
    public void GetDirectoryEntry_DirectCopy_ReturnsIsoDirectoryRecord() {
        using TempFile tempFile = new("cdrom-mscdex-directory");
        CdRomDrive drive = CdRomTestFixture.CreateCookedOnlyCdRomDrive(tempFile, out ICdRomImage image);
        using (image) {
            MscdexTestHarness harness = new(drive);

            harness.DispatchGetDirectoryEntry("README.TXT", copyFlag: false);

            harness.State.AX.Should().Be(0);
            harness.Memory.UInt8[harness.BufferBaseAddress].Should().BeGreaterThan((byte)0);
            harness.Memory.UInt8[harness.BufferBaseAddress + 32].Should().BeGreaterThan((byte)0);
        }
    }

    [Fact]
    public void GetDirectoryEntry_MissingEntry_ReturnsFileNotFound() {
        using TempFile tempFile = new("cdrom-mscdex-directory-missing");
        CdRomDrive drive = CdRomTestFixture.CreateCookedOnlyCdRomDrive(tempFile, out ICdRomImage image);
        using (image) {
            MscdexTestHarness harness = new(drive);

            bool error = harness.DispatchGetDirectoryEntry("MISSING.TXT", copyFlag: false);

            error.Should().BeTrue();
            harness.State.AX.Should().Be((ushort)MscdexErrorCode.FileNotFound);
        }
    }

    [Fact]
    public void SendDeviceDriverRequest_IoctlMediaChanged_UsesDosBoxSwapRequestCodes() {
        // Arrange
        using TempFile tempFile = new("cdrom-mscdex-audio");
        CdRomDrive drive = CdRomTestFixture.CreateAudioCueBinDrive(
            tempFile,
            CdRomTestFixture.CreateAudioDiscBytes(200),
            out ICdRomImage image,
            out _,
            out _,
            out _);
        using (image) {
            MscdexTestHarness harness = new(drive);

            // Act
            harness.DispatchIoctlInput((byte)MscdexIoctlInputCode.MediaChanged);
            byte firstStatus = harness.Memory.UInt8[harness.BufferBaseAddress + 1];

            harness.DispatchIoctlInput((byte)MscdexIoctlInputCode.MediaChanged);
            byte secondStatus = harness.Memory.UInt8[harness.BufferBaseAddress + 1];

            // Assert
            firstStatus.Should().Be(0xFF,
                "MSCDEX IOCTL media-change should report swap requested on the first query after media insertion");
            secondStatus.Should().Be(0x01,
                "MSCDEX IOCTL media-change should report 0x01 once the pending swap notification has been consumed");
        }
    }

    [Fact]
    public void SendDeviceDriverRequest_Seek_UpdatesCurrentPositionWhenPlaybackIsIdle() {
        // Arrange
        using TempFile tempFile = new("cdrom-mscdex-audio");
        CdRomDrive drive = CdRomTestFixture.CreateAudioCueBinDrive(
            tempFile,
            CdRomTestFixture.CreateAudioDiscBytes(200),
            out ICdRomImage image,
            out _,
            out _,
            out _);
        using (image) {
            MscdexTestHarness harness = new(drive);

            // Act
            harness.DispatchSeek(321);
            harness.DispatchIoctlInput((byte)MscdexIoctlInputCode.CurrentPosition, 0);
            uint currentLba = harness.Memory.UInt32[harness.BufferBaseAddress + 2];

            // Assert
            currentLba.Should().Be(321u,
                "MSCDEX seek should update the idle current-position state used by IOCTL current-position queries");
        }
    }

    [Fact]
    public void SendDeviceDriverRequest_StopAndResume_PreservePausedAudioSessionAndDosBoxAudioStatus() {
        // Arrange
        using TempFile tempFile = new("cdrom-mscdex-audio");
        CdRomDrive drive = CdRomTestFixture.CreateAudioCueBinDrive(
            tempFile,
            CdRomTestFixture.CreateAudioDiscBytes(200),
            out ICdRomImage image,
            out _,
            out _,
            out State clockState);
        using (image) {
            MscdexTestHarness harness = new(drive);

            // Act
            harness.DispatchPlayAudio(100, 75);
            clockState.Cycles += 20;
            harness.DispatchStopAudio();
            harness.DispatchIoctlInput((byte)MscdexIoctlInputCode.AudioStatus);

            byte pauseFlag = harness.Memory.UInt8[harness.BufferBaseAddress + 1];
            byte startMinute = harness.Memory.UInt8[harness.BufferBaseAddress + 3];
            byte startSecond = harness.Memory.UInt8[harness.BufferBaseAddress + 4];
            byte startFrame = harness.Memory.UInt8[harness.BufferBaseAddress + 5];
            byte endMinute = harness.Memory.UInt8[harness.BufferBaseAddress + 7];
            byte endSecond = harness.Memory.UInt8[harness.BufferBaseAddress + 8];
            byte endFrame = harness.Memory.UInt8[harness.BufferBaseAddress + 9];

            harness.DispatchResumeAudio();
            CdAudioPlayback resumedPlayback = drive.GetAudioStatus();

            // Assert
            pauseFlag.Should().Be(1,
                "MSCDEX stop should preserve a resumable paused audio session instead of discarding playback state");
            startMinute.Should().Be(0);
            startSecond.Should().Be(3);
            startFrame.Should().Be(45,
                "MSCDEX audio status should report the paused playback position in Red Book MSF");
            endMinute.Should().Be(0);
            endSecond.Should().Be(3);
            endFrame.Should().Be(0,
                "MSCDEX audio status should report the requested playback length, not an absolute end LBA");
            resumedPlayback.Status.Should().Be(CdAudioStatus.Playing,
                "MSCDEX resume should restart a previously paused audio session");
        }
    }

    [Fact]
    public void SendDeviceDriverRequest_PlayAndResume_SetAudioPlayingBitInStatusWord() {
        // Arrange
        using TempFile tempFile = new("cdrom-mscdex-audio");
        CdRomDrive drive = CdRomTestFixture.CreateAudioCueBinDrive(
            tempFile,
            CdRomTestFixture.CreateAudioDiscBytes(200),
            out ICdRomImage image,
            out _,
            out _,
            out State clockState);
        using (image) {
            MscdexTestHarness harness = new(drive);

            // Act
            harness.DispatchPlayAudio(100, 75);
            ushort playStatus = harness.RequestStatusWord;

            clockState.Cycles += 20;
            harness.DispatchStopAudio();
            ushort stopStatus = harness.RequestStatusWord;

            harness.DispatchResumeAudio();
            ushort resumeStatus = harness.RequestStatusWord;

            // Assert
            playStatus.Should().Be(0x0300,
                "MSCDEX request status should set the audio-playing bit while playback is active");
            stopStatus.Should().Be(0x0100,
                "MSCDEX stop should clear the audio-playing bit once playback has been paused");
            resumeStatus.Should().Be(0x0300,
                "MSCDEX resume should restore the audio-playing bit when playback becomes active again");
        }
    }

    [Fact]
    public void SendDeviceDriverRequest_IoctlChannelControl_ClampsDosBoxRoutingAndAppliesLiveMixerState() {
        // Arrange
        using TempFile tempFile = new("cdrom-mscdex-audio");
        CdRomDrive drive = CdRomTestFixture.CreateAudioCueBinDrive(
            tempFile,
            CdRomTestFixture.CreateAudioDiscBytes(200),
            out ICdRomImage image,
            out _,
            out SoundChannel channel,
            out _);
        using (image) {
            MscdexTestHarness harness = new(drive);

            // Act
            harness.DispatchIoctlOutputChannelControl(3, 64, 9, 192, 2, 111, 3, 222);
            harness.DispatchIoctlInput((byte)MscdexIoctlInputCode.ChannelControl);

            // Assert
            channel.AppVolume.Left.Should().BeApproximately(64.0f / 255.0f, 0.0001f,
                "MSCDEX IOCTL channel-control should update the live left application gain on the CD audio mixer channel");
            channel.AppVolume.Right.Should().BeApproximately(192.0f / 255.0f, 0.0001f,
                "MSCDEX IOCTL channel-control should update the live right application gain on the CD audio mixer channel");
            channel.ChannelMap.Should().Be(StereoLine.StereoMap,
                "Emulator should clamp invalid channel-control output routes back to left/right before applying them");
            harness.Memory.UInt8[harness.BufferBaseAddress + 1].Should().Be(0,
                "invalid left output routes should round-trip as the left default");
            harness.Memory.UInt8[harness.BufferBaseAddress + 2].Should().Be(64);
            harness.Memory.UInt8[harness.BufferBaseAddress + 3].Should().Be(1,
                "invalid right output routes should round-trip as the right default");
            harness.Memory.UInt8[harness.BufferBaseAddress + 4].Should().Be(192);
            harness.Memory.UInt8[harness.BufferBaseAddress + 5].Should().Be(2);
            harness.Memory.UInt8[harness.BufferBaseAddress + 6].Should().Be(111);
            harness.Memory.UInt8[harness.BufferBaseAddress + 7].Should().Be(3);
            harness.Memory.UInt8[harness.BufferBaseAddress + 8].Should().Be(222);
        }
    }

    [Fact]
    public void SendDeviceDriverRequest_ReadLong_FailsWhenDriveReturnsShortRawSector() {
        // Arrange
        using TempFile tempFile = new("cdrom-mscdex-cooked");
        CdRomDrive drive = CdRomTestFixture.CreateCookedOnlyCdRomDrive(tempFile, out ICdRomImage image);
        using (image) {
            MscdexTestHarness harness = new(drive);
            harness.Memory.UInt8[harness.BufferBaseAddress] = 0x5A;

            // Act
            harness.DispatchReadLong(16, 1, rawFlag: 1);

            // Assert
            harness.RequestStatusWord.Should().Be(0x8000,
                "MSCDEX Read Long should fail when the drive cannot supply a full raw 2352-byte sector");
            harness.Memory.UInt8[harness.BufferBaseAddress].Should().Be(0x5A,
                "failed Read Long requests should not overwrite the caller buffer with truncated sector data");
        }
    }

    private sealed class MscdexTestHarness {
        private const ushort RequestSegment = 0x2000;
        private const ushort BufferSegment = 0x2100;

        public State State { get; }
        public Memory Memory { get; }
        public ICdRomDrive Drive { get; }
        public Mscdex Mscdex { get; }
        public uint RequestBaseAddress { get; }
        public uint BufferBaseAddress { get; }
        public ushort RequestStatusWord => Memory.UInt16[RequestBaseAddress + MscdexRequestOffsets.RequestStatusOffset];

        public MscdexTestHarness(ICdRomDrive drive) {
            Drive = drive;
            State = new State(CpuModel.INTEL_80286);
            Memory = new Memory(new(), new Ram(0x200000), new A20Gate(), new RealModeMmu386(), false);
            ILogger loggerService = Substitute.For<ILogger>();
            Mscdex = new Mscdex(State, Memory, loggerService, new DriveActivityNotifier());
            Mscdex.AddDrive(new MscdexDriveEntry('D', 3, drive));
            RequestBaseAddress = MemoryUtils.ToPhysicalAddress(RequestSegment, 0);
            BufferBaseAddress = MemoryUtils.ToPhysicalAddress(BufferSegment, 0);
        }

        public void DispatchIoctlInput(byte controlCode) {
            DispatchIoctlInput(controlCode, 0);
        }

        public void DispatchIoctlInput(byte controlCode, byte addressMode) {
            PrepareRequest((byte)MscdexDeviceDriverCommand.IoctlInput);
            Memory.UInt16[RequestBaseAddress + MscdexRequestOffsets.IoctlBufferPtrOffset] = 0;
            Memory.UInt16[RequestBaseAddress + MscdexRequestOffsets.IoctlBufferPtrOffset + 2] = BufferSegment;
            Memory.UInt8[BufferBaseAddress] = controlCode;
            Memory.UInt8[BufferBaseAddress + 1] = addressMode;
            Mscdex.Dispatch();
        }

        public bool DispatchGetDirectoryEntry(string path, bool copyFlag) {
            uint pathAddress = MemoryUtils.ToPhysicalAddress(RequestSegment, 0x0100);
            Memory.UInt8[pathAddress] = (byte)path.Length;
            Memory.SetZeroTerminatedString(pathAddress + 1, path, path.Length + 1);
            State.AL = 0x0F;
            State.CL = 3;
            State.CH = copyFlag ? (byte)1 : (byte)0;
            State.ES = RequestSegment;
            State.BX = 0x0100;
            State.SI = BufferSegment;
            State.DI = 0;
            return Mscdex.Dispatch();
        }

        public void DispatchSeek(uint lba) {
            PrepareRequest((byte)MscdexDeviceDriverCommand.Seek);
            Memory.UInt8[RequestBaseAddress + MscdexRequestOffsets.RequestAddressingModeOffset] = 0;
            Memory.UInt32[RequestBaseAddress + MscdexRequestOffsets.ReadLongStartSectorOffset] = lba;
            Mscdex.Dispatch();
        }

        public void DispatchPlayAudio(uint startLba, uint sectorCount) {
            PrepareRequest((byte)MscdexDeviceDriverCommand.PlayAudio);
            Memory.UInt8[RequestBaseAddress + MscdexRequestOffsets.RequestAddressingModeOffset] = 0;
            Memory.UInt32[RequestBaseAddress + MscdexRequestOffsets.PlayAudioStartLbaOffset] = startLba;
            Memory.UInt32[RequestBaseAddress + MscdexRequestOffsets.PlayAudioSectorCountOffset] = sectorCount;
            Mscdex.Dispatch();
        }

        public void DispatchIoctlOutputChannelControl(byte output0, byte volume0, byte output1, byte volume1,
            byte output2, byte volume2, byte output3, byte volume3) {
            PrepareRequest((byte)MscdexDeviceDriverCommand.IoctlOutput);
            Memory.UInt16[RequestBaseAddress + MscdexRequestOffsets.IoctlBufferPtrOffset] = 0;
            Memory.UInt16[RequestBaseAddress + MscdexRequestOffsets.IoctlBufferPtrOffset + 2] = BufferSegment;
            Memory.UInt8[BufferBaseAddress] = (byte)MscdexIoctlOutputCode.ChannelControl;
            Memory.UInt8[BufferBaseAddress + 1] = output0;
            Memory.UInt8[BufferBaseAddress + 2] = volume0;
            Memory.UInt8[BufferBaseAddress + 3] = output1;
            Memory.UInt8[BufferBaseAddress + 4] = volume1;
            Memory.UInt8[BufferBaseAddress + 5] = output2;
            Memory.UInt8[BufferBaseAddress + 6] = volume2;
            Memory.UInt8[BufferBaseAddress + 7] = output3;
            Memory.UInt8[BufferBaseAddress + 8] = volume3;
            Mscdex.Dispatch();
        }

        public void DispatchReadLong(uint startLba, ushort sectorCount, byte rawFlag) {
            PrepareRequest((byte)MscdexDeviceDriverCommand.ReadLong);
            Memory.UInt8[RequestBaseAddress + MscdexRequestOffsets.RequestAddressingModeOffset] = 0;
            Memory.UInt16[RequestBaseAddress + MscdexRequestOffsets.IoctlBufferPtrOffset] = 0;
            Memory.UInt16[RequestBaseAddress + MscdexRequestOffsets.IoctlBufferPtrOffset + 2] = BufferSegment;
            Memory.UInt16[RequestBaseAddress + MscdexRequestOffsets.ReadLongSectorCountOffset] = sectorCount;
            Memory.UInt32[RequestBaseAddress + MscdexRequestOffsets.ReadLongStartSectorOffset] = startLba;
            Memory.UInt8[RequestBaseAddress + MscdexRequestOffsets.ReadLongRawFlagOffset] = rawFlag;
            Mscdex.Dispatch();
        }

        public void DispatchStopAudio() {
            PrepareRequest((byte)MscdexDeviceDriverCommand.StopAudio);
            Mscdex.Dispatch();
        }

        public void DispatchResumeAudio() {
            PrepareRequest((byte)MscdexDeviceDriverCommand.ResumeAudio);
            Mscdex.Dispatch();
        }

        private void PrepareRequest(byte command) {
            State.AL = 0x10;
            State.ES = RequestSegment;
            State.BX = 0;
            Memory.UInt8[RequestBaseAddress + MscdexRequestOffsets.RequestSubunitOffset] = 0;
            Memory.UInt8[RequestBaseAddress + MscdexRequestOffsets.RequestCommandOffset] = command;
            Memory.UInt16[RequestBaseAddress + MscdexRequestOffsets.RequestStatusOffset] = 0;
        }
    }
}
