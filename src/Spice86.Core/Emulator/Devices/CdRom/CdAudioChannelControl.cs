namespace Spice86.Core.Emulator.Devices.CdRom;

/// <summary>
///     Routing and volume of a drive's CD audio, as last given to <see cref="ICdRomDrive.ApplyChannelControl" />.
/// </summary>
/// <param name="LeftOutput">Destination of the left CD channel.</param>
/// <param name="LeftVolume">Volume of the left CD channel, from 0 to 255.</param>
/// <param name="RightOutput">Destination of the right CD channel.</param>
/// <param name="RightVolume">Volume of the right CD channel, from 0 to 255.</param>
public sealed record CdAudioChannelControl(byte LeftOutput, byte LeftVolume, byte RightOutput, byte RightVolume);
