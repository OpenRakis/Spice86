namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ast;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Shared.Emulator.Memory;

/// <summary>Marks the start of an instruction inside a method; prints <c>// <paramref name="Comment"/></c> like <see cref="CommentNode"/>.</summary>
/// <param name="Comment">The comment text, printed after <c>//</c>.</param>
internal sealed record InstructionStartNode(string Comment) : IVisitableAstNode {
    /// <summary>Address of the instruction the comment describes; the address map records it even
    /// when the comment is not printed. Test-built nodes may leave it unset.</summary>
    public SegmentedAddress? Address { get; init; }

    /// <summary>Whether this start prints no instruction probe. Set on the start of the selector that
    /// chooses among the variants of a self-modified instruction: the chosen variant has its own start
    /// at the same address, which prints the probe.</summary>
    public bool OmitsProbe { get; init; }

    /// <summary>Whether the start prints an instruction probe, which runs code, when probes are on;
    /// otherwise it prints a comment only.</summary>
    public bool PrintsProbe(bool instructionProbes) => instructionProbes && !OmitsProbe && Address is not null;

    /// <inheritdoc />
    public T Accept<T>(IAstVisitor<T> astVisitor) => CodeGenerationNode.RequireVisitor(astVisitor, this).VisitInstructionStartNode(this);
}
