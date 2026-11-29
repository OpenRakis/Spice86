namespace Spice86.Core.Emulator.CPU.CfgCpu.Feeder;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction.ControlFlow;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Operations;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Value;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Value.Constant;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Visitor;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.InterruptHandlers;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

/// <summary>
/// Facts an <c>int</c> instruction node carries: which vector it calls, and the AH, AL or AX
/// value the code right before it loads. Shared by the speculative explorer (handler seeding,
/// DOS-exit detection) and the callee write scanner (service contract dispatch).
/// </summary>
internal static class InterruptCallFacts {
    /// <summary>The interrupt vector of <paramref name="node"/>, when it is an <c>int</c>
    /// instruction whose vector number is a constant.</summary>
    public static bool TryGetInterruptVector(CfgInstruction node, out byte vector) {
        vector = 0;
        if (node.ExecutionAst is not InterruptCallNode call) {
            return false;
        }
        ulong? number = call.VectorNumber switch {
            ConstantNode constant => constant.Value,
            InstructionFieldNode field => field.ConstantValue,
            _ => null
        };
        if (number is null) {
            return false;
        }
        vector = (byte)number.Value;
        return true;
    }

    /// <summary>The service the selector register picks for an interrupt call, or null when the
    /// installed handler, current vector target, selector value or declared service does not resolve.</summary>
    public static InterruptServiceEntry? SelectedService(CfgInstruction intNode, byte vector,
        InstalledInterruptHandlers installedHandlers, InterruptVectorTable interruptVectorTable) {
        if (!installedHandlers.TryGetInstalledAddress(vector, out SegmentedAddress installed)
            || installed != interruptVectorTable[vector]
            || !installedHandlers.Handlers.TryGetValue(vector, out IInterruptHandler? handler)) {
            return null;
        }
        if (handler.Services is HandlerServices.SingleService single) {
            return single.Service;
        }
        if (handler.Services is not HandlerServices.SelectedServices selected) {
            return null;
        }
        (byte? al, byte? ah) = AxBytesLoadedBefore(intNode);
        int? selector = selected.Selector switch {
            ServiceSelector.Ah => ah,
            ServiceSelector.Al => al,
            _ => al is null || ah is null ? null : ah.Value << 8 | al.Value
        };
        return selector is { } value ? selected.Services.GetValueOrDefault(value) : null;
    }

    /// <summary>
    /// The constant AL and AH the straight-line run of in-block predecessors leaves right before
    /// <paramref name="node"/>, each null when the run does not set it. <c>mov ax,imm16</c> and
    /// <c>xor ax,ax</c> set both bytes, <c>mov al,imm8</c> and <c>mov ah,imm8</c> set one; any
    /// other instruction that may write AX clears both.
    /// </summary>
    public static (byte? Al, byte? Ah) AxBytesLoadedBefore(CfgInstruction node) {
        List<CfgInstruction> run = [];
        CfgInstruction? cursor = SingleBlockPredecessor(node);
        while (cursor is not null && run.Count < MaxStraightLineRun) {
            run.Add(cursor);
            cursor = SingleBlockPredecessor(cursor);
        }
        byte? al = null;
        byte? ah = null;
        for (int i = run.Count - 1; i >= 0; i--) {
            ApplyAxWrite(run[i], ref al, ref ah);
        }
        return (al, ah);
    }

    private const int AxIndex = 0;
    private const int AhByteIndex = 4;
    private const int MaxStraightLineRun = 16;

    private static void ApplyAxWrite(CfgInstruction instruction, ref byte? al, ref byte? ah) {
        if (FirstAssignment(instruction) is { Left: RegisterNode destination } assign) {
            ulong? immediate = Immediate(assign.Right);
            switch (destination) {
                case { DataType.BitWidth: BitWidth.WORD_16, RegisterIndex: AxIndex } when immediate is { } word:
                    al = (byte)word;
                    ah = (byte)(word >> 8);
                    return;
                case { DataType.BitWidth: BitWidth.WORD_16, RegisterIndex: AxIndex } when IsXorAxAx(assign.Right):
                    al = 0;
                    ah = 0;
                    return;
                case { DataType.BitWidth: BitWidth.BYTE_8, RegisterIndex: AxIndex } when immediate is { } low:
                    al = (byte)low;
                    return;
                case { DataType.BitWidth: BitWidth.BYTE_8, RegisterIndex: AhByteIndex } when immediate is { } high:
                    ah = (byte)high;
                    return;
            }
        }
        if ((RegisterWriteSet.MayWrite(instruction) & (ushort)RegisterBits.Ax) != 0) {
            al = null;
            ah = null;
        }
    }

    private static bool IsXorAxAx(IVisitableAstNode value) => value is AluCallValueNode {
        Operation: AluOperation.Xor,
        CallNode.Arguments: [
            RegisterNode { DataType.BitWidth: BitWidth.WORD_16, RegisterIndex: AxIndex },
            RegisterNode { DataType.BitWidth: BitWidth.WORD_16, RegisterIndex: AxIndex }
        ]
    };

    /// <summary>The only predecessor of <paramref name="node"/> inside its own block, or null when
    /// there is none or more than one.</summary>
    private static CfgInstruction? SingleBlockPredecessor(CfgInstruction node) {
        CfgInstruction? previous = null;
        foreach (CfgInstruction instruction in node.Predecessors.OfType<CfgInstruction>()
            .Where(instruction => instruction.ContainingBlock == node.ContainingBlock)) {
            if (previous is not null) {
                return null;
            }
            previous = instruction;
        }
        return previous;
    }

    private static BinaryOperationNode? FirstAssignment(CfgInstruction instruction) =>
        instruction.ExecutionAst is BlockNode { Statements: [BinaryOperationNode { BinaryOperation: BinaryOperation.ASSIGN } assign, ..] }
            ? assign
            : null;

    private static ulong? Immediate(IVisitableAstNode value) => value switch {
        ConstantNode constant => constant.Value,
        InstructionFieldNode field => field.ConstantValue,
        _ => null
    };
}
