namespace Spice86.Tests.Dos;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using FluentAssertions;

using NSubstitute;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.CdRom;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Shared.Emulator.Storage.CdRom;
using Spice86.Shared.Interfaces;
using Spice86.Tests.Utility;

using Xunit;

public class CdRomParityTests {
    [Fact]
    public void VirtualIsoImage_Read_RawModeOnCookedTrack_ReturnsZero() {
        // Arrange
        using TempFile tempFile = new("cdrom-parity");
        using VirtualIsoImage image = CdRomTestFixture.CreateVirtualIsoImage(tempFile);
        byte[] buffer = new byte[2352];

        // Act
        int bytesRead = image.Read(16, buffer, CdSectorMode.Raw2352);

        // Assert
        bytesRead.Should().Be(0,
            "reject raw 2352-byte reads from cooked-only virtual ISO tracks");
    }

    [Fact]
    public void IsoImage_Read_RawModeOnCookedTrack_ReturnsZero() {
        // Arrange
        using TempFile tempFile = new("cdrom-parity");
        string isoPath = CdRomTestFixture.CreateIsoFile(tempFile);
        using IsoImage image = new(isoPath);
        byte[] buffer = new byte[2352];

        // Act
        int bytesRead = image.Read(16, buffer, CdSectorMode.Raw2352);

        // Assert
        bytesRead.Should().Be(0,
            "reject raw 2352-byte reads from plain ISO images because they only expose cooked 2048-byte sectors");
    }

    [Fact]
    public void CdRomDrive_Eject_DoesNotOpenDoorOrFlagMediaChangedForMountedImages() {
        // Arrange
        using TempFile tempFile = new("cdrom-parity");
        using VirtualIsoImage image = CdRomTestFixture.CreateVirtualIsoImage(tempFile);
        ISoundChannelCreator channelCreator = Substitute.For<ISoundChannelCreator>();
        channelCreator
            .AddChannel(Arg.Any<Action<int>>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<HashSet<ChannelFeature>>())
            .Returns(callInfo => {
                if (callInfo[0] is not Action<int> handler ||
                    callInfo[2] is not string name ||
                    callInfo[3] is not HashSet<ChannelFeature> features) {
                    throw new InvalidOperationException("CD audio channel registration arguments were invalid.");
                }

                return new SoundChannel(handler, name, features);
            });
        IDriveActivityNotifier activityNotifier = Substitute.For<IDriveActivityNotifier>();
        CdRomDrive drive = new(image, channelCreator, activityNotifier, driveLetter: 'D', CdRomTestFixture.CreateSectorsPerSecondClock(out _));
        bool initialMediaChanged = drive.MediaState.ReadAndClearMediaChanged();

        // Act
        drive.Eject();
        bool postEjectMediaChanged = drive.MediaState.ReadAndClearMediaChanged();

        // Assert
        initialMediaChanged.Should().BeTrue(
            "newly mounted images should expose the initial media-changed notification before the eject check runs");
        drive.MediaState.IsDoorOpen.Should().BeFalse(
            "image-backed drives do not transition to an open tray state on eject requests");
        postEjectMediaChanged.Should().BeFalse(
            "image-backed drives treat eject as a no-op rather than a media change");
    }

    [Fact]
    public async Task CdAudioPlayer_StopPlayback_WaitsForAnInFlightAudioCallback() {
        // Arrange: an audio channel over a drive whose image read blocks until the test releases it.
        BlockingAudioImage image = new();
        SoundChannel[] channelSlot = new SoundChannel[1];
        ISoundChannelCreator channelCreator = Substitute.For<ISoundChannelCreator>();
        channelCreator
            .AddChannel(Arg.Any<Action<int>>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<HashSet<ChannelFeature>>())
            .Returns(callInfo => {
                Action<int> handler = (Action<int>)callInfo[0];
                channelSlot[0] = new SoundChannel(handler, "CD Audio", new HashSet<ChannelFeature>());
                channelSlot[0].SampleRate = 44100;
                return channelSlot[0];
            });
        CdRomDrive drive = new(image, channelCreator, Substitute.For<IDriveActivityNotifier>(), 'D', CdRomTestFixture.CreateSectorsPerSecondClock(out _));
        CdAudioPlayer player = new(drive, channelCreator, Substitute.For<IDriveActivityNotifier>(), 'D');
        drive.PlayAudio(0, 4);
        player.StartPlayback();

        // Act: the mixer thread calls the audio callback while another thread stops playback.
        Task<bool> mixTask = Task.Run(() => {
            channelSlot[0].Mix(588);
            return true;
        }, TestContext.Current.CancellationToken);
        (await image.ReadEntered.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Should()
            .BeTrue("the audio callback should reach the drive read");
        Task<bool> stopTask = Task.Run(() => {
            player.StopPlayback();
            return true;
        }, TestContext.Current.CancellationToken);

        // Assert
        Task finished = await Task.WhenAny(stopTask, Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken));
        ReferenceEquals(finished, stopTask).Should().BeFalse(
            "StopPlayback must not return while an audio callback is still reading the image");
        image.ReleaseRead.Release();
        (await stopTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Should().BeTrue();
        image.InFlight.Should().Be(0, "no callback may still touch the image after StopPlayback returns");
        (await mixTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Should().BeTrue(
            "the mixer loop must exit once the channel is disabled instead of spinning on a stopped playback");
    }

    [Fact]
    public async Task CdAudioPlayer_ConcurrentStartStop_NeverLeavesTheChannelEnabledWithThePlaybackGateClosed() {
        // Arrange: a real channel whose handler reads an image that returns no bytes.
        EmptyAudioImage image = new();
        int callbackEntries = 0;
        SoundChannel[] channelSlot = new SoundChannel[1];
        ISoundChannelCreator channelCreator = Substitute.For<ISoundChannelCreator>();
        channelCreator
            .AddChannel(Arg.Any<Action<int>>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<HashSet<ChannelFeature>>())
            .Returns(callInfo => {
                Action<int> handler = (Action<int>)callInfo[0];
                channelSlot[0] = new SoundChannel(frames => {
                    Interlocked.Increment(ref callbackEntries);
                    handler(frames);
                }, "CD Audio", new HashSet<ChannelFeature>());
                channelSlot[0].SampleRate = 44100;
                return channelSlot[0];
            });
        CdRomDrive drive = new(image, channelCreator, Substitute.For<IDriveActivityNotifier>(), 'D', CdRomTestFixture.CreateSectorsPerSecondClock(out _));
        CdAudioPlayer player = new(drive, channelCreator, Substitute.For<IDriveActivityNotifier>(), 'D');
        drive.PlayAudio(0, 4);
        using CancellationTokenSource stopToggling = new(TimeSpan.FromMilliseconds(500));

        // Act: two threads flip playback on and off while the main thread runs the mixer loop.
        Task[] togglers = [
            Task.Run(() => {
                while (!stopToggling.IsCancellationRequested) {
                    player.StartPlayback();
                    player.StopPlayback();
                }
            }, TestContext.Current.CancellationToken),
            Task.Run(() => {
                while (!stopToggling.IsCancellationRequested) {
                    player.ResumePlayback();
                    player.PausePlayback();
                }
            }, TestContext.Current.CancellationToken),
        ];
        CancellationToken testCancellation = TestContext.Current.CancellationToken;
        Task<bool> mixTask = Task.Run(() => {
            // The stress window can close before this task is scheduled, so keep attempting
            // until the callback has been entered once. Each attempt re-opens the playback
            // gate so a delayed start cannot skip callback coverage.
            while (Volatile.Read(ref callbackEntries) == 0 && !testCancellation.IsCancellationRequested) {
                player.ResumePlayback();
                channelSlot[0].Mix(588);
            }
            return true;
        }, testCancellation);

        (await mixTask.WaitAsync(TimeSpan.FromSeconds(30), testCancellation)).Should().BeTrue();
        player.StopPlayback();
        await Task.WhenAll(togglers);

        // Assert
        channelSlot[0].IsEnabled.Should().BeFalse(
            "a completed StopPlayback must leave the channel disabled even when concurrent callers flip the gate");
        Volatile.Read(ref callbackEntries).Should().BeGreaterThan(0,
            "the mixer must actually reach the audio callback while playback is enabled");
    }

    private sealed class EmptyAudioImage : ICdRomImage {
        public IReadOnlyList<CdTrack> Tracks { get; } = new List<CdTrack>();
        public int TotalSectors => 4;
        public IsoVolumeDescriptor PrimaryVolume { get; } = new(string.Empty, 0, 0, 2048, 4);
        public string? UpcEan => null;
        public string ImagePath => string.Empty;

        public int Read(int lba, Span<byte> destination, CdSectorMode mode) {
            return 0;
        }

        public void Dispose() { }
    }

    private sealed class BlockingAudioImage : ICdRomImage {
        private int _inFlight;

        public SemaphoreSlim ReadEntered { get; } = new(0, 1);
        public SemaphoreSlim ReleaseRead { get; } = new(0, 1);
        public IReadOnlyList<CdTrack> Tracks { get; } = new List<CdTrack>();
        public int TotalSectors => 4;
        public IsoVolumeDescriptor PrimaryVolume { get; } = new(string.Empty, 0, 0, 2048, 4);
        public string? UpcEan => null;
        public string ImagePath => string.Empty;
        public int InFlight => Volatile.Read(ref _inFlight);

        public int Read(int lba, Span<byte> destination, CdSectorMode mode) {
            Interlocked.Increment(ref _inFlight);
            ReadEntered.Release();
            ReleaseRead.Wait();
            Interlocked.Decrement(ref _inFlight);
            return 0;
        }

        public void Dispose() { }
    }

    [Fact]
    public void CdRomDrive_AudioEndFollowsTheClockAndAShortReadOnlyDisablesOutput() {
        // Arrange/Act/Assert (playback end)
        using (TempFile playbackEndTempFile = new("cdrom-parity-audio-playback-end")) {
            CdRomDrive playbackEndDrive = CdRomTestFixture.CreateAudioCueBinDrive(
                playbackEndTempFile,
                CdRomTestFixture.CreateAudioDiscBytes(1),
                out ICdRomImage playbackEndImage,
                out Action<int> playbackEndCallback,
                out SoundChannel playbackEndChannel,
                out State playbackEndClockState);
            using (playbackEndImage) {
                playbackEndDrive.PlayAudio(0, 1);
                playbackEndClockState.Cycles += 1;
                playbackEndCallback(588 * 2);
                CdAudioPlayback playbackEndStatus = playbackEndDrive.GetAudioStatus();

                playbackEndStatus.CurrentLba.Should().Be(1,
                    "the position follows emulated time, one sector per cycle at 75 sectors per second");
                playbackEndStatus.Status.Should().Be(CdAudioStatus.Stopped,
                    "the playback reports stopped once the emulated time reached the end of the range");
                playbackEndChannel.IsEnabled.Should().BeFalse(
                    "the mixer callback disables the output once the range is consumed");
            }
        }

        // Arrange/Act/Assert (short read)
        using (TempFile shortReadTempFile = new("cdrom-parity-audio-short-read")) {
            byte[] shortDiscBytes = new byte[2352 + 1176];
            for (int i = 0; i < shortDiscBytes.Length; i++) {
                shortDiscBytes[i] = (byte)(i & 0xFF);
            }
            CdRomDrive shortReadDrive = CdRomTestFixture.CreateAudioCueBinDrive(
                shortReadTempFile,
                shortDiscBytes,
                out ICdRomImage shortReadImage,
                out Action<int> shortReadCallback,
                out SoundChannel shortReadChannel,
                out _);
            using (shortReadImage) {
                shortReadDrive.PlayAudio(0, 2);
                shortReadCallback(588 * 2);
                CdAudioPlayback shortReadStatus = shortReadDrive.GetAudioStatus();

                shortReadStatus.CurrentLba.Should().Be(0,
                    "the position comes from emulated time, never from what the drive read returned");
                shortReadStatus.Status.Should().Be(CdAudioStatus.Playing,
                    "the session is only stopped by the end of the range in emulated time");
                shortReadChannel.IsEnabled.Should().BeFalse(
                    "a truncated trailing sector disables the output, but nothing else");
            }
        }
    }
}