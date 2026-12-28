namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;

/// <summary>One way control leaves a generated method without a call or a return to the caller.</summary>
/// <param name="Kind">How control leaves.</param>
/// <param name="Segment">Segment of the instruction that transfers control.</param>
/// <param name="Offset">Offset of that instruction.</param>
/// <param name="TargetMethod">Name of the generated method that holds the target, or <c>null</c> when no
/// target is known.</param>
/// <param name="TargetSegment">Segment of the target, or <c>null</c> when no target is known.</param>
/// <param name="TargetOffset">Offset of the target, or <c>null</c> when no target is known.</param>
public sealed record ControlTransferManifest(ControlTransferKind Kind, ushort Segment, ushort Offset,
    string? TargetMethod, ushort? TargetSegment, ushort? TargetOffset) {
    /// <summary>Whether the target depends on values at run time. A known target is then one the recorded
    /// runs reached, and the instruction can reach others, which generated code refuses as untested.</summary>
    public bool TargetChosenAtRunTime => Kind is ControlTransferKind.ComputedJump
        or ControlTransferKind.CallReturnedElsewhere or ControlTransferKind.ReturnElsewhere
        or ControlTransferKind.Callback or ControlTransferKind.CpuFault or ControlTransferKind.CodeVariant;
}
