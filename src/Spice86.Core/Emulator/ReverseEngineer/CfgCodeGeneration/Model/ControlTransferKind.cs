namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;

/// <summary>How control leaves a generated method for code of the program, other than by calling a method or
/// by returning to its caller.</summary>
public enum ControlTransferKind {
    /// <summary>A jump, conditional or not, to a target written in the instruction. A tail call is one.</summary>
    Jump,

    /// <summary>A jump to a target the program computes or reads from memory.</summary>
    ComputedJump,

    /// <summary>The next instruction in memory belongs to the target method.</summary>
    FallThrough,

    /// <summary>The instruction after a call or an interrupt belongs to the target method, which runs when the
    /// call returns.</summary>
    CallContinuation,

    /// <summary>A call or an interrupt returned to another address than the instruction after it, and the
    /// method goes on there.</summary>
    CallReturnedElsewhere,

    /// <summary>A return instruction that went to an address where no call that runs this method, directly or
    /// through jumps, expects its return: a <c>push</c> and <c>ret</c> used as a jump, a dropped return address,
    /// or a handler that resumes faulted code.</summary>
    ReturnElsewhere,

    /// <summary>Emulator code run by the method moved CS:IP, as when DOS starts or ends a program.</summary>
    Callback,

    /// <summary>The CPU fault handler that runs when the instruction faults.</summary>
    CpuFault,

    /// <summary>Self-modified code: the bytes now in memory are the variant that the target method starts
    /// with.</summary>
    CodeVariant
}
