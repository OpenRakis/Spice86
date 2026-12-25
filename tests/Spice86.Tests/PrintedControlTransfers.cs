namespace Spice86.Tests;

using FluentAssertions;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;

/// <summary>
/// Compares the control transfers of a manifest with the printed source: every method a generated method
/// goes to by a <c>return</c>, a <c>JumpDispatcher.Jump</c> or a fault handler is in its manifest entry, and
/// the manifest names no other. Return landings print as plain returns, so they are left out.
/// </summary>
internal static class PrintedControlTransfers {
    private const string EntrySuffix = "Entry";
    private const string WrapperSuffix = "_Asm";

    public static void AssertInManifest(GeneratedCSharpProgram program, IReadOnlyList<SyntaxTree> trees,
        string key) {
        Dictionary<string, GeneratedMethodManifest> methods =
            program.Manifest.Methods.ToDictionary(method => method.Name);
        IEnumerable<MethodDeclarationSyntax> declarations = trees
            .SelectMany(tree => tree.GetRoot().DescendantNodes())
            .OfType<MethodDeclarationSyntax>()
            .Where(declaration => methods.ContainsKey(declaration.Identifier.Text));
        foreach (MethodDeclarationSyntax declaration in declarations) {
            string name = declaration.Identifier.Text;
            IEnumerable<string> printed = declaration.DescendantNodes()
                .Where(IsTransfer)
                .SelectMany(node => node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                .Select(identifier => MethodNameOf(identifier.Identifier.Text, methods))
                .OfType<string>()
                .Distinct();
            IEnumerable<string> listed = methods[name].Transfers
                .Where(transfer => transfer.Kind != ControlTransferKind.ReturnElsewhere)
                .Select(transfer => transfer.TargetMethod)
                .OfType<string>()
                .Distinct();
            listed.Should().BeEquivalentTo(printed, "the manifest of {0} lists where {1} goes", key, name);
        }
    }

    private static bool IsTransfer(SyntaxNode node) => node switch {
        ReturnStatementSyntax => true,
        // A typed method without outputs prints a tail call as a call statement and an empty return.
        ExpressionStatementSyntax {
            Expression: InvocationExpressionSyntax { Expression: IdentifierNameSyntax } } statement =>
            NextStatement(statement) is ReturnStatementSyntax { Expression: null },
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } =>
            access.ToString() == "JumpDispatcher.Jump",
        _ => false
    };

    private static StatementSyntax? NextStatement(StatementSyntax statement) =>
        statement.Parent is BlockSyntax block
            ? block.Statements.SkipWhile(candidate => candidate != statement).Skip(1).FirstOrDefault()
            : null;

    private static string? MethodNameOf(string identifier, Dictionary<string, GeneratedMethodManifest> methods) {
        int secondaryEntry = identifier.LastIndexOf(EntrySuffix + "_", StringComparison.Ordinal);
        string name = secondaryEntry >= 0
            ? identifier[..secondaryEntry]
            : WithoutSuffix(identifier, EntrySuffix);
        name = WithoutSuffix(name, WrapperSuffix);
        return methods.ContainsKey(name) ? name : null;
    }

    private static string WithoutSuffix(string text, string suffix) =>
        text.EndsWith(suffix, StringComparison.Ordinal) ? text[..^suffix.Length] : text;
}
