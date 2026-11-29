namespace Spice86.Core.Emulator.OperatingSystem;

using Spice86.Core.Emulator.OperatingSystem.Structures;

/// <summary>
///     One open disk file: where it is, and the state its <see cref="DosFile" /> holds.
/// </summary>
/// <param name="Name">The <see cref="DosFile.Name" />, which can be relative to a current directory.</param>
/// <param name="FullDosPath">
///     Drive letter and path from the root of the drive, such as <c>C:\DATA\FILE.DAT</c>. The file is reopened from
///     it. On a drive mounted from a host folder, the path uses the names of the host files and folders.
/// </param>
/// <param name="Access">Access the file was opened with.</param>
/// <param name="Position">Position of the next read or write.</param>
/// <param name="Descriptor">The <see cref="DosFile.Descriptor" />.</param>
/// <param name="Drive">The <see cref="DosFile.Drive" />.</param>
/// <param name="DeviceInformation">The <see cref="DosFile.DeviceInformation" />.</param>
/// <param name="Flags">The <see cref="DosFile.Flags" />.</param>
/// <param name="Date">The <see cref="DosFile.Date" />.</param>
/// <param name="Time">The <see cref="DosFile.Time" />.</param>
/// <param name="ContentHash">
///     SHA-256 of the content of a file from a disk image or a memory drive, or <see langword="null" /> for a host
///     file. A restore refuses a file with another content, such as one on another disk.
/// </param>
public sealed record DosDiskFileState(
    string Name,
    string FullDosPath,
    FileAccess Access,
    long Position,
    int Descriptor,
    byte Drive,
    ushort DeviceInformation,
    byte Flags,
    ushort Date,
    ushort Time,
    string? ContentHash);
