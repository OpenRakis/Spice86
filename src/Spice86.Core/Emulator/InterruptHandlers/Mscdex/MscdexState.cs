namespace Spice86.Core.Emulator.InterruptHandlers.Mscdex;

using System.Collections.Immutable;

/// <summary>
///     State of MSCDEX and its CD-ROM drives, as captured by <see cref="Mscdex.CaptureState" />.
/// </summary>
/// <param name="Drives">The registered drives, in the order MSCDEX lists them.</param>
/// <param name="ChannelOutputMap">The output each of the four audio channels goes to, as programs read it back.</param>
/// <param name="ChannelVolumes">The volume of each of the four audio channels, as programs read it back.</param>
public sealed record MscdexState(
    ImmutableArray<MscdexDriveState> Drives,
    ImmutableArray<byte> ChannelOutputMap,
    ImmutableArray<byte> ChannelVolumes);
