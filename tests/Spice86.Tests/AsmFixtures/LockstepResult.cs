namespace Spice86.Tests.AsmFixtures;

/// <summary>The lockstep result of one execution.</summary>
/// <param name="Variant">The execution's variant name.</param>
/// <param name="Failure">The first difference, or null.</param>
/// <param name="Compared">How many instructions were compared.</param>
/// <param name="Coverage">How far the comparison reached.</param>
internal sealed record LockstepResult(string Variant, string? Failure, int Compared, LockstepCoverage Coverage);
