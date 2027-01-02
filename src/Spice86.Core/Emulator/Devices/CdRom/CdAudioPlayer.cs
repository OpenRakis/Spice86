namespace Spice86.Core.Emulator.Devices.CdRom;

using Spice86.Shared.Emulator.Storage.CdRom;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Shared.Interfaces;
using Spice86.Audio.Common;
using Spice86.Audio.Filters;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;

/// <summary>Manages real-time CD audio streaming through the software mixer.</summary>
public sealed class CdAudioPlayer {
    private const int CdAudioSampleRateHz = 44100;
    private const int AudioSectorSizeBytes = 2352;
    private const int SamplesPerSector = 588;

    private readonly SoundChannel _soundChannel;
    private readonly IDriveActivityNotifier _activityNotifier;
    private readonly ICdRomDrive _drive;
    private readonly char _driveLetter = '\0';
    private byte[] _rawAudioBuffer = [];
    private float[] _floatSampleBuffer = [];
    private readonly Lock _playbackMutex = new();
    private bool _playbackRequested;

    // The emulated playback position is derived from the clock and never moves with the mixer.
    // This is the mixer's own read cursor: it makes consecutive callbacks read consecutive
    // sectors, so audible audio does not repeat or skip.
    private int _nextReadLba;

    /// <summary>Initialises a new <see cref="CdAudioPlayer"/> with an activity notifier.</summary>
    /// <param name="cdRomDrive">The CD-ROM drive</param>
    /// <param name="channelCreator">The sound channel creator used to register the CD audio channel.</param>
    /// <param name="activityNotifier">Notifier that surfaces per-drive read activity for streamed audio sectors.</param>
    /// <param name="driveLetter">The DOS drive letter that owns the audio stream.</param>
    public CdAudioPlayer(ICdRomDrive cdRomDrive, ISoundChannelCreator channelCreator, IDriveActivityNotifier activityNotifier, char driveLetter) {
        _soundChannel = channelCreator.AddChannel(AudioCallback, CdAudioSampleRateHz, "CD Audio",
            new HashSet<ChannelFeature> { ChannelFeature.DigitalAudio, ChannelFeature.Stereo, ChannelFeature.ReverbSend });
        _soundChannel.Enable(false);
        _drive = cdRomDrive;
        _activityNotifier = activityNotifier;
        _driveLetter = char.ToUpperInvariant(driveLetter);
    }

    /// <summary>Enables the sound channel to begin streaming audio.</summary>
    public void StartPlayback() {
        SetPlaybackRequested(true);
    }

    /// <summary>
    /// Disables the sound channel and halts audio streaming.
    /// Does not return while an audio callback that is already reading the image is still in flight.
    /// </summary>
    public void StopPlayback() {
        SetPlaybackRequested(false);
    }

    /// <summary>Disables the sound channel without resetting the playback position.</summary>
    public void PausePlayback() {
        SetPlaybackRequested(false);
    }

    /// <summary>Re-enables the sound channel to continue streaming audio.</summary>
    public void ResumePlayback() {
        SetPlaybackRequested(true);
    }

    // The flag write and the channel enable share one lock, so concurrent start/stop
    // callers can never leave the channel enabled while the playback gate is closed.
    private void SetPlaybackRequested(bool requested) {
        lock (_playbackMutex) {
            _playbackRequested = requested;
            _soundChannel.Enable(requested);
            if (requested) {
                // A new session, a resume, or a restore after a state capture all come through
                // here: the cursor starts where the emulated position is now.
                _nextReadLba = _drive.GetAudioStatus().CurrentLba;
            }
        }
    }

    /// <summary>Captures a playback while no audio callback is moving its position.</summary>
    /// <param name="playback">The playback this player streams.</param>
    /// <returns>The state of the playback.</returns>
    public CdAudioPlaybackState CapturePlayback(CdAudioPlayback playback) {
        lock (_playbackMutex) {
            return new CdAudioPlaybackState(playback.StartLba, playback.EndLba, playback.CurrentLba, playback.Status);
        }
    }

    /// <summary>Applies MSCDEX channel-control routing and gain to the live CD audio mixer channel.</summary>
    /// <param name="leftOutput">Mapped destination for the left CD channel.</param>
    /// <param name="leftVolume">Gain for the left CD channel in the 0-255 MSCDEX range.</param>
    /// <param name="rightOutput">Mapped destination for the right CD channel.</param>
    /// <param name="rightVolume">Gain for the right CD channel in the 0-255 MSCDEX range.</param>
    public void ApplyChannelControl(byte leftOutput, byte leftVolume, byte rightOutput, byte rightVolume) {
        _soundChannel.AppVolume = new AudioFrame(leftVolume / 255.0f, rightVolume / 255.0f);
        _soundChannel.SetChannelMap(new StereoLine {
            Left = leftOutput == 1 ? LineIndex.Right : LineIndex.Left,
            Right = rightOutput == 0 ? LineIndex.Left : LineIndex.Right,
        });
    }

    private void AudioCallback(int framesRequested) {
        if (_drive == null) {
            return;
        }
        // Hold the playback gate for the whole callback: a concurrent Stop/Pause waits on
        // this lock, so the image is not disposed while the callback reads it.
        lock (_playbackMutex) {
            if (!_playbackRequested) {
                return;
            }
            StreamAudioFrames(framesRequested);
        }
    }

    private void StreamAudioFrames(int framesRequested) {
        CdAudioPlayback status = _drive.GetAudioStatus();
        if (status.Status != CdAudioStatus.Playing) {
            _soundChannel.Enable(false);
            return;
        }
        // The emulated position can move ahead of the mixer's read cursor when the emulated
        // clock runs faster than the host consumes samples (for example under a high time
        // multiplier). Keep the cursor within one second of the emulated position so audible
        // audio catches up instead of falling further behind.
        int emulatedLba = status.CurrentLba;
        if (Math.Abs(emulatedLba - _nextReadLba) > CdAudioPlayback.SectorsPerSecond) {
            _nextReadLba = emulatedLba;
        }
        int remainingSectors = status.EndLba - _nextReadLba;
        if (remainingSectors <= 0) {
            _soundChannel.Enable(false);
            return;
        }
        int sectorsNeeded = (framesRequested + SamplesPerSector - 1) / SamplesPerSector;
        int sectorsToRead = Math.Min(sectorsNeeded, remainingSectors);
        int rawBytesNeeded = sectorsToRead * AudioSectorSizeBytes;
        if (_rawAudioBuffer.Length < rawBytesNeeded) {
            _rawAudioBuffer = new byte[rawBytesNeeded];
        }
        Span<byte> rawAudio = _rawAudioBuffer.AsSpan(0, rawBytesNeeded);
        int bytesRead = _drive.Read(_nextReadLba, sectorsToRead, rawAudio, CdSectorMode.AudioRaw2352);
        int completeSectorsRead = bytesRead / AudioSectorSizeBytes;
        _nextReadLba += completeSectorsRead;
        if (completeSectorsRead <= 0) {
            _soundChannel.Enable(false);
            return;
        }
        int completeBytesRead = completeSectorsRead * AudioSectorSizeBytes;
        if (_driveLetter != '\0') {
            _activityNotifier.NotifyRead(_driveLetter);
        }
        int sampleCount = completeBytesRead / 2;
        if (_floatSampleBuffer.Length < sampleCount) {
            _floatSampleBuffer = new float[sampleCount];
        }
        // CD-DA on a BIN image is signed 16-bit little-endian PCM (Red Book)
        ReadOnlySpan<byte> rawAudioRead = _rawAudioBuffer.AsSpan(0, completeBytesRead);
        for (int i = 0; i < sampleCount; i++) {
            short sample = BinaryPrimitives.ReadInt16LittleEndian(rawAudioRead.Slice(i * 2, 2));
            _floatSampleBuffer[i] = sample;
        }
        int numFrames = sampleCount / 2;
        _soundChannel.AddSamplesFloat(numFrames, _floatSampleBuffer.AsSpan(0, sampleCount));
        if (_nextReadLba >= status.EndLba || completeSectorsRead < sectorsToRead) {
            _soundChannel.Enable(false);
        }
    }
}
