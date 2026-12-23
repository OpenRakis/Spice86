namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;

/// <summary>
/// Stack bytes an instruction of the original program writes and the generated code leaves as they were, or
/// writes with other flag values.
/// </summary>
/// <param name="Segment">Segment of the instruction.</param>
/// <param name="Offset">Offset of the instruction.</param>
/// <param name="SpOffset">Where the bytes start, relative to SP before the instruction.</param>
/// <param name="Bytes">How many bytes.</param>
public sealed record SkippedStackWriteManifest(ushort Segment, ushort Offset, int SpOffset, int Bytes);
