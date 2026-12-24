namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;

/// <summary>
/// An instruction that can end a run of a generated method, with the registers and flags that are not proved to
/// have the original program's values once the call of the method has returned. Every other register and flag
/// is equal if the call started with equal registers, flags and memory, read the same values from devices and
/// took the same hardware interrupts at the same instructions.
/// </summary>
/// <param name="Segment">Segment of the return, of the instruction that transfers to another method, or of
/// a call of a method that can return past this one.</param>
/// <param name="Offset">Offset of that instruction.</param>
/// <param name="UnreliableRegisters">The registers and flags that can differ, by their names in
/// <c>CSharpOverrideHelper</c> (<c>AX</c>, <c>AH</c>, <c>CarryFlag</c>). They hold for the
/// return of the call: after a transfer, when the methods it transfers to have run.</param>
public sealed record MethodExitManifest(ushort Segment, ushort Offset, IReadOnlyList<string> UnreliableRegisters);
