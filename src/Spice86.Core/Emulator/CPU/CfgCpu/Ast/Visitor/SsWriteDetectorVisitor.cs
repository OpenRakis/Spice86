namespace Spice86.Core.Emulator.CPU.CfgCpu.Ast.Visitor;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Operations;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Value;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Value.Constant;
using Spice86.Core.Emulator.CPU.Registers;

/// <summary>
/// Detects direct assignments to SS and checked segment loads targeting SS.
/// </summary>
internal sealed class SsWriteDetectorVisitor : StatementPredicateVisitor {
    private static readonly SsWriteDetectorVisitor Instance = new();

    /// <summary>
    /// Returns whether the given AST tree writes SS.
    /// </summary>
    public static bool WritesSs(IVisitableAstNode node) {
        return node.Accept(Instance);
    }

    public override bool VisitBinaryOperationNode(BinaryOperationNode node) {
        return node is {
            BinaryOperation: BinaryOperation.ASSIGN,
            Left: SegmentRegisterNode { RegisterIndex: (int)SegmentRegisterIndex.SsIndex }
        };
    }

    public override bool VisitMethodCallNode(MethodCallNode node) => node is InstructionExecutionHelperCallNode {
        Operation: InstructionExecutionHelperOperation.LoadSegmentRegister or InstructionExecutionHelperOperation.PopSegmentRegister,
        Arguments: [ConstantNode { Value: (ulong)SegmentRegisterIndex.SsIndex }, _]
    };
}
