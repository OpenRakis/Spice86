namespace Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;

/// <summary>A pure static flag calculation. Only its arguments can have side effects.</summary>
internal sealed record AluFlagCallNode : MethodCallValueNode {
    internal AluFlagCallNode(string methodName, params IVisitableAstNode[] arguments)
        : base(DataType.BOOL, nameof(AluFlags), methodName, arguments) {
    }

    /// <inheritdoc />
    public override AluFlagCallNode WithArguments(IVisitableAstNode[] arguments) =>
        new(CallNode.MethodName, arguments);
}
