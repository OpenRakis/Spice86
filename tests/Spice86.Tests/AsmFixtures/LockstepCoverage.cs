namespace Spice86.Tests.AsmFixtures;

/// <summary>How far an <see cref="InstructionLockstepObserver"/> compared the generated run with the
/// interpreted trace.</summary>
internal enum LockstepCoverage {
    /// <summary>The generated run was compared with the whole interpreted trace, or failed on the
    /// way; at most one run took a hardware interrupt.</summary>
    Full,

    /// <summary>Both runs took a hardware interrupt, at points that need not match, so comparing
    /// stopped at the first one.</summary>
    InterruptTruncated,

    /// <summary>The interpreted run recorded no printed instruction and the generated run fired no
    /// probe, so nothing was compared, and not both runs took a hardware interrupt.</summary>
    NoObservation
}
