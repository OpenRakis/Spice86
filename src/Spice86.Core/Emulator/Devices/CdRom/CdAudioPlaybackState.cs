namespace Spice86.Core.Emulator.Devices.CdRom;

/// <summary>
///     State of a <see cref="CdAudioPlayback" />, part of <see cref="CdRomDriveState" />.
/// </summary>
/// <param name="StartLba">Value of <see cref="CdAudioPlayback.StartLba" />.</param>
/// <param name="EndLba">Value of <see cref="CdAudioPlayback.EndLba" />.</param>
/// <param name="CurrentLba">Value of <see cref="CdAudioPlayback.CurrentLba" />.</param>
/// <param name="Status">Value of <see cref="CdAudioPlayback.Status" />.</param>
public sealed record CdAudioPlaybackState(int StartLba, int EndLba, int CurrentLba, CdAudioStatus Status);
