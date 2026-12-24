namespace Spice86.Core.Emulator.InterruptHandlers.Mscdex;

using Spice86.Core.Emulator.Devices.CdRom;

/// <summary>
///     State of one CD-ROM drive, part of <see cref="MscdexState" />.
/// </summary>
/// <param name="DriveLetter">DOS drive letter.</param>
/// <param name="AudioStartLba">Start of the audio session, which the audio status request returns.</param>
/// <param name="AudioLength">Length value of the audio session, which the audio status request returns.</param>
/// <param name="Drive">State of the drive itself.</param>
public sealed record MscdexDriveState(char DriveLetter, int AudioStartLba, int AudioLength, CdRomDriveState Drive);
