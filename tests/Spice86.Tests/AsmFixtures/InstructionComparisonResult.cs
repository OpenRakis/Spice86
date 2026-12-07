namespace Spice86.Tests.AsmFixtures;

/// <summary>The per-instruction comparison of one execution (one scenario variant).</summary>
/// <param name="Variant">The execution's variant name.</param>
/// <param name="Failure">The first difference, or null.</param>
/// <param name="Compared">How many instructions the generated run compared.</param>
/// <param name="Recorded">How many instructions the interpreted run recorded.</param>
/// <param name="InterpreterInterrupted">Whether the interpreted run stopped recording at a hardware
/// interrupt.</param>
/// <param name="GeneratedInterrupted">Whether the generated run stopped comparing at a hardware
/// interrupt.</param>
internal sealed record InstructionComparisonResult(string Variant, string? Failure, int Compared, int Recorded,
    bool InterpreterInterrupted, bool GeneratedInterrupted);
