namespace Spice86.Core.Emulator.Function;

using Spice86.Shared.Emulator.Memory;

/// <summary>
/// The code waiting for an override chain started by one call: either the interpreter, which executed
/// the call instruction, or C# code, which called <c>NearCall</c>, <c>FarCall</c> or <c>InterruptCall</c>.
/// </summary>
internal interface IOverrideChainCaller {
    /// <summary>Address the call expects to return to, or null when the call defines none.</summary>
    SegmentedAddress? ExpectedReturnAddress { get; }

    /// <summary>Generated calls can end at an observed redirected return when the stack is back
    /// at or above its pre-call level. The interpreter accepts no redirected returns.</summary>
    bool AcceptsRedirectedReturn(SegmentedAddress currentAddress, uint stackPhysicalAddress);

    /// <summary>Runs an override or a detour if the call allows it at the current address.</summary>
    OverrideChainStepResult TryRunAtAddress(SegmentedAddress currentAddress, FunctionInformation? registeredOverride);

    /// <summary>Called when the machine stopped during the chain, before the chain ends.</summary>
    void OnMachineStopped();
}
