namespace Spice86.Core.Emulator.Function;

/// <summary>Result of running the code a call allows at one landed address.</summary>
internal enum LandingRun {
    /// <summary>Code ran; the chain looks at the new landing.</summary>
    Ran,

    /// <summary>The call ended inside the code; the chain stops.</summary>
    CallEnded,

    /// <summary>Nothing ran; the chain ends at the expected return or throws.</summary>
    NothingToRun
}
