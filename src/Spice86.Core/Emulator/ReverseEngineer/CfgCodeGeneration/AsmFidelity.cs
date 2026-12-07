namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;

/// <summary>How close the generated code stays to the machine state of the ASM.</summary>
internal enum AsmFidelity {
    /// <summary>Every rewrite the policy proves is applied.</summary>
    Optimized,
    /// <summary>Machine state equals the ASM state after every instruction: each instruction prints
    /// from its own lift, with no rewrite across instructions.</summary>
    Exact
}
