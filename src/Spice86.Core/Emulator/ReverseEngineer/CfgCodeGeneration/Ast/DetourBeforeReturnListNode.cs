namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ast;

using Spice86.Shared.Emulator.Memory;

/// <summary>The observed detours before return of one call site, printed as the arms of the wiring
/// constructor's <c>DefineDetoursBeforeReturn</c> line for the site's expected return address.</summary>
/// <param name="Arms">The observed detours to arm: each address and the generated entry running there.</param>
internal sealed record DetourBeforeReturnListNode(
    IReadOnlyList<(SegmentedAddress Address, MethodGroupNode Entry)> Arms);
