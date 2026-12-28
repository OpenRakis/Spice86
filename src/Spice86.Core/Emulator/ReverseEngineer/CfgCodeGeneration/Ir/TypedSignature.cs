namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.ReverseEngineer.Contracts;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

/// <summary>The typed signature of a single-entry method that always returns the same way:
/// parameters for its inputs, a return value for its outputs.</summary>
internal sealed class TypedSignature {
    /// <summary>The parameters, one per input, in <see cref="IrCallingConventions"/> describe order.</summary>
    public required List<TypedParameter> Parameters { get; init; }

    /// <summary>The bytes the parameters cover.</summary>
    public CpuValues ParameterMask =>
        Parameters.Aggregate(CpuValues.None, (mask, parameter) => mask | parameter.Mask);

    /// <summary>The outputs, one per changed value callers read, in describe order.</summary>
    public required List<TypedParameter> Outputs { get; init; }

    /// <summary>Whether every return of the method is near or far.</summary>
    public required CallDistance Distance { get; init; }

    /// <summary>The operand width of every return and of every typed call site
    /// (<c>ret</c>/<c>retf</c> or their <c>o32</c> forms).</summary>
    public required BitWidth Width { get; init; }

    /// <summary>The bytes every return pops after the return address (<c>ret n</c> / <c>retf n</c>).</summary>
    public required int PoppedBytes { get; init; }

    /// <summary>The IR block the method's single entry maps to.</summary>
    public required IrBlock EntryBlock { get; init; }

    /// <summary>The method names every bare-<see cref="MethodCallNode"/> exit targets, or
    /// <c>null</c> when the method has no tail-call exit. <see cref="TypedSignatures.Compute"/>
    /// keeps the list after confirmation because every refinement round checks the outputs again.</summary>
    public List<string>? TailCallTargets { get; set; }

    /// <summary>The C# return type: <c>void</c>, the single output's type, or a named tuple.</summary>
    public string ReturnType => Outputs.Count switch {
        0 => "void",
        1 => Outputs[0].Type,
        _ => $"({string.Join(", ", Outputs.Select(output => $"{output.Type} {output.Name}"))})"
    };

    /// <summary>The parameter list of the signature, <c>ushort ax, byte al, ...</c>.</summary>
    public string ParameterList =>
        string.Join(", ", Parameters.Select(parameter => $"{parameter.Type} {parameter.Name}"));

    /// <summary>The argument list of the wrapper and of typed call sites: the parameters' registers,
    /// <c>AX, AL, CarryFlag, ...</c>.</summary>
    public string ArgumentList => string.Join(", ", Parameters.Select(parameter => parameter.Register));

    /// <summary>The text a typed <c>ret</c> prints after its <c>NearReturn</c> / <c>FarReturn</c>:
    /// <c>return;</c>, <c>return AX;</c> or <c>return (AX, DX);</c>.</summary>
    public string ReturnStatement => ReturnStatementText(
        [.. Outputs.Select(output => output.Register)]);

    /// <summary>The <c>return</c> text of one ordered element list: <c>return;</c>,
    /// <c>return x;</c> or <c>return (a, b);</c>.</summary>
    internal static string ReturnStatementText(IReadOnlyList<string> elements) =>
        elements.Count switch {
            0 => "return;",
            1 => $"return {elements[0]};",
            _ => $"return ({string.Join(", ", elements)});"
        };
}
