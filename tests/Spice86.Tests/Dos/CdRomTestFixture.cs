namespace Spice86.Tests.Dos;

using Microsoft.Extensions.Logging.Abstractions;

using System;
using System.Collections.Generic;
using System.IO;

using NSubstitute;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.CdRom;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Shared.Emulator.Storage.CdRom;
using Spice86.Shared.Interfaces;
using Spice86.Tests.Utility;

internal static class CdRomTestFixture {
    public static CdRomDrive CreateAudioCueBinDrive(
        TempFile tempFile,
        byte[] discBytes,
        out ICdRomImage image,
        out Action<int> audioCallback,
        out SoundChannel channel,
        out State clockState) {
        tempFile.CreateFile("disc.bin", discBytes);
        string cuePath = tempFile.CreateTextFile("disc.cue",
            "FILE \"disc.bin\" BINARY\r\n" +
            "TRACK 01 AUDIO\r\n" +
            "INDEX 01 00:00:00\r\n");

        image = new CueBinImage(cuePath);
        return CreateDrive(image, out audioCallback, out channel, out clockState);
    }

    public static byte[] CreateAudioDiscBytes(int sectorCount) {
        byte[] binBytes = new byte[2352 * sectorCount];
        for (int i = 0; i < binBytes.Length; i++) {
            binBytes[i] = (byte)(i & 0xFF);
        }
        return binBytes;
    }

    public static VirtualIsoImage CreateVirtualIsoImage(TempFile tempFile) {
        string sourceDirectory = tempFile.CreateDirectory("source");
        File.WriteAllText(Path.Join(sourceDirectory, "README.TXT"), "Spice86");
        return new VirtualIsoImage(sourceDirectory, "SPICE86");
    }

    public static string CreateIsoFile(TempFile tempFile) {
        using VirtualIsoImage virtualIsoImage = CreateVirtualIsoImage(tempFile);
        byte[] isoBytes = new byte[virtualIsoImage.TotalSectors * 2048];
        for (int lba = 0; lba < virtualIsoImage.TotalSectors; lba++) {
            int offset = lba * 2048;
            int bytesRead = virtualIsoImage.Read(lba, isoBytes.AsSpan(offset, 2048), CdSectorMode.CookedData2048);
            if (bytesRead != 2048) {
                throw new InvalidOperationException($"Expected to materialize a full cooked sector at LBA {lba}.");
            }
        }

        return tempFile.CreateFile("disc.iso", isoBytes);
    }

    public static CdRomDrive CreateCookedOnlyCdRomDrive(TempFile tempFile, out ICdRomImage image) {
        image = CreateVirtualIsoImage(tempFile);
        return CreateDrive(image, out _, out _, out _);
    }

    /// <summary>
    /// Creates a clock over a fresh CPU state that ticks 75 cycles per second, so one cycle of emulated
    /// time equals one CD audio sector.
    /// </summary>
    internal static IEmulatedClock CreateSectorsPerSecondClock(out State clockState) {
        clockState = new State(CpuModel.INTEL_80286);
        return new CyclesClock(clockState, CdAudioPlayback.SectorsPerSecond, null, DateTimeOffset.UnixEpoch,
            NullLogger.Instance);
    }

    public static CdRomDrive CreateDrive(ICdRomImage image, out Action<int> audioCallback, out SoundChannel channel,
        out State clockState) {
        ISoundChannelCreator channelCreator = Substitute.For<ISoundChannelCreator>();
        Action<int>? capturedAudioCallback = null;
        SoundChannel? capturedChannel = null;
        channelCreator
            .AddChannel(Arg.Any<Action<int>>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<HashSet<ChannelFeature>>())
            .Returns(callInfo => {
                if (callInfo[0] is not Action<int> handler ||
                    callInfo[2] is not string name ||
                    callInfo[3] is not HashSet<ChannelFeature> features) {
                    throw new InvalidOperationException("CD audio channel registration arguments were invalid.");
                }

                SoundChannel createdChannel = new SoundChannel(handler, name, features);
                capturedAudioCallback = handler;
                capturedChannel = createdChannel;
                return createdChannel;
            });
        IDriveActivityNotifier activityNotifier = Substitute.For<IDriveActivityNotifier>();
        CdRomDrive drive = new(image, channelCreator, activityNotifier, 'D', CreateSectorsPerSecondClock(out clockState));
        if (capturedAudioCallback == null || capturedChannel == null) {
            throw new InvalidOperationException("CD audio channel was not registered.");
        }

        audioCallback = capturedAudioCallback;
        channel = capturedChannel;
        return drive;
    }
}