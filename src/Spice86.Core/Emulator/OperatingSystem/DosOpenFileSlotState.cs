namespace Spice86.Core.Emulator.OperatingSystem;

/// <summary>
///     One slot in use of the DOS open file table. It holds either a device or a disk file.
/// </summary>
/// <param name="Slot">Index of the slot in <see cref="DosFileManager.OpenFiles" />.</param>
/// <param name="DeviceName">Name of the device, or <see langword="null" /> for a disk file.</param>
/// <param name="DiskFileIndex">
///     Index of the file in <see cref="DosOpenFilesState.DiskFiles" />, or <see langword="null" /> for a device.
/// </param>
/// <param name="ReferenceCount">Number of job file table entries that use the slot.</param>
/// <param name="DevicePosition">File position DOS keeps in the slot for a character device.</param>
public readonly record struct DosOpenFileSlotState(
    byte Slot,
    string? DeviceName,
    int? DiskFileIndex,
    byte ReferenceCount,
    uint DevicePosition);
