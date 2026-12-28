namespace Spice86.Core.Emulator.Devices.CdRom;

/// <summary>
///     State of a CD-ROM drive, as captured by <see cref="CdRomDrive.CaptureState" />.
/// </summary>
/// <remarks>
///     The disc images are not part of it: the drive that is restored must have the same images mounted in
///     the same order, which the caller makes sure of. Audio frames already queued for the mixer are not held either.
/// </remarks>
/// <param name="ImageIndex">Index of the disc in the drive among its images.</param>
/// <param name="IsDoorOpen">Whether the door is open.</param>
/// <param name="IsLocked">Whether the door is locked.</param>
/// <param name="MediaChanged">Whether the disc changed since a program last asked.</param>
/// <param name="AudioPlayback">The last audio playback, or <see langword="null" /> when there was none.</param>
/// <param name="AudioChannelControl">Routing and volume of the CD audio channels.</param>
public sealed record CdRomDriveState(
    int ImageIndex,
    bool IsDoorOpen,
    bool IsLocked,
    bool MediaChanged,
    CdAudioPlaybackState? AudioPlayback,
    CdAudioChannelControl AudioChannelControl);
