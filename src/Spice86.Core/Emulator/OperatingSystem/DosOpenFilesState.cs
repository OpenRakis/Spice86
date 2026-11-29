namespace Spice86.Core.Emulator.OperatingSystem;

using System.Collections.Immutable;

/// <summary>
///     The DOS open file table, as captured by <see cref="DosFileManager.CaptureOpenFiles" />.
/// </summary>
/// <remarks>
///     The content of the files is not part of it, and neither are the job file tables, which are in emulated
///     memory.
/// </remarks>
/// <param name="DiskFiles">The open disk files. Several slots can use the same one.</param>
/// <param name="Slots">The slots in use, in slot order. The other slots are free.</param>
public sealed record DosOpenFilesState(
    ImmutableArray<DosDiskFileState> DiskFiles,
    ImmutableArray<DosOpenFileSlotState> Slots);
