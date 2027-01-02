namespace Spice86.Tests.Dos;

using FluentAssertions;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.CdRom;
using Spice86.Shared.Emulator.Storage.CdRom;
using Spice86.Tests.Utility;

using Xunit;

/// <summary>
/// The CD audio position and the end of playback are a function of emulated time: playback advances at
/// 75 sectors per second of the emulated clock, and the host audio mixer thread never moves the position.
/// </summary>
public sealed class CdAudioEmulatedTimeTests {
    [Fact]
    public void ThePositionFollowsEmulatedTimeWithoutAnyMixerCallback() {
        // Arrange
        using TempFile tempFile = new("cd-audio-emulated-time");
        CdRomDrive drive = CdRomTestFixture.CreateAudioCueBinDrive(tempFile, CdRomTestFixture.CreateAudioDiscBytes(20),
            out ICdRomImage image, out _, out _, out State clockState);
        using (image) {
            // Act
            drive.PlayAudio(2, 10);
            clockState.Cycles += 3;

            // Assert
            drive.GetAudioStatus().CurrentLba.Should().Be(5,
                "the position is 75 sectors per second of emulated time, whatever the audio thread does");
        }
    }

    [Fact]
    public void ThePlaybackEndsAtTheEmulatedMomentTheRangeIsOver() {
        // Arrange
        using TempFile tempFile = new("cd-audio-emulated-time-end");
        CdRomDrive drive = CdRomTestFixture.CreateAudioCueBinDrive(tempFile, CdRomTestFixture.CreateAudioDiscBytes(20),
            out ICdRomImage image, out _, out _, out State clockState);
        using (image) {
            // Act
            drive.PlayAudio(2, 10);
            clockState.Cycles += CdAudioPlayback.SectorsPerSecond;

            // Assert
            drive.GetAudioStatus().Status.Should().Be(CdAudioStatus.Stopped,
                "a 10-sector range ends after 10 sectors of emulated time, one second at the Red Book rate");
            drive.GetAudioStatus().CurrentLba.Should().Be(12);
        }
    }

    [Fact]
    public void PauseFreezesThePositionWhileEmulatedTimeRunsOn() {
        // Arrange
        using TempFile tempFile = new("cd-audio-emulated-time-pause");
        CdRomDrive drive = CdRomTestFixture.CreateAudioCueBinDrive(tempFile, CdRomTestFixture.CreateAudioDiscBytes(20),
            out ICdRomImage image, out _, out _, out State clockState);
        using (image) {
            drive.PlayAudio(0, 20);
            clockState.Cycles += 10;

            // Act
            drive.PauseAudio();
            clockState.Cycles += 30;

            // Assert
            drive.GetAudioStatus().Status.Should().Be(CdAudioStatus.Paused);
            drive.GetAudioStatus().CurrentLba.Should().Be(10,
                "a paused session keeps the position it had when it was paused");

            // Act
            drive.ResumeAudio();
            clockState.Cycles += 5;

            // Assert
            drive.GetAudioStatus().CurrentLba.Should().Be(15,
                "a resumed session goes on from the position it was paused at");
        }
    }

    [Fact]
    public void TheMixerCallbackDoesNotMoveThePosition() {
        // Arrange
        using TempFile tempFile = new("cd-audio-emulated-time-mixer");
        CdRomDrive drive = CdRomTestFixture.CreateAudioCueBinDrive(tempFile, CdRomTestFixture.CreateAudioDiscBytes(20),
            out ICdRomImage image, out Action<int> audioCallback, out _, out State clockState);
        using (image) {
            // Act
            drive.PlayAudio(0, 20);
            audioCallback(588 * 20);

            // Assert
            drive.GetAudioStatus().CurrentLba.Should().Be(0,
                "the host audio thread only outputs samples; the position comes from the emulated clock");
            clockState.Cycles.Should().Be(0);
        }
    }
}