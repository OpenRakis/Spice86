namespace Spice86.Core.Emulator.Function;

/// <summary>Result of one attempt to run code at the current address.</summary>
internal enum OverrideChainStepResult {
    /// <summary>Code ran; the chain checks the new CS:IP.</summary>
    Ran,

    /// <summary>The call ended inside the code; the chain stops.</summary>
    CallEnded,

    /// <summary>No code could run at this address. The chain must unwind.</summary>
    NothingToRun
}
