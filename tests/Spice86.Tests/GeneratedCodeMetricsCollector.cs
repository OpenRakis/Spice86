namespace Spice86.Tests;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.Devices.Timer;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.InterruptHandlers.Dos;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.ReverseEngineer;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Shared.Emulator.Memory;
using System.Collections.Immutable;

/// <summary>
/// Computes <see cref="GeneratedCodeMetrics"/> from a parsed syntax tree and compilation diagnostics.
/// Counting is done on the syntax tree rather than with text regexes so it stays robust to the formatting
/// changes later phases make to the generated output.
/// </summary>
internal static class GeneratedCodeMetricsCollector {
    private const string CheckExternalEventsName = "CheckExternalEvents";
    private const string InterruptCallName = "InterruptCall";
    private const string InterruptCallReturnedElsewhereName = "InterruptCallReturnedElsewhere";
    private const string VerifySpeculativeEntryOrFailName = "VerifySpeculativeEntryOrFail";
    private const string VerifySpeculativeRunOrFailName = "VerifySpeculativeRunOrFail";
    private const string FailAsUntestedName = "FailAsUntested";
    private static readonly HashSet<string> AluTargetNames = new(StringComparer.Ordinal) { "Alu8", "Alu16", "Alu32" };
    private static readonly HashSet<string> StatusFlagNames = new(StringComparer.Ordinal) {
        "CarryFlag", "ParityFlag", "AuxiliaryFlag", "ZeroFlag", "SignFlag", "OverflowFlag"
    };
    private static readonly HashSet<string> TypedFlagParameterNames = new(StringComparer.Ordinal) {
        "carryFlag", "parityFlag", "auxiliaryFlag", "zeroFlag", "signFlag", "overflowFlag"
    };

    /// <summary>The generic names of typed flag parameters (<c>flag1</c>, <c>flag2</c>).</summary>
    private static readonly System.Text.RegularExpressions.Regex TypedFlagParameterName =
        new("^flag[0-9]+$");
    private static readonly HashSet<string> StackMethodNames = new(StringComparer.Ordinal) {
        "Push16", "Push32", "Pop16", "Pop32", "Save", "Release",
        "Restore2", "Restore3", "Restore4", "Restore5", "Restore6"
    };
    private static readonly HashSet<string> MemoryIndexerNames = new(StringComparer.Ordinal) {
        "UInt8", "UInt16", "UInt32", "Int8", "Int16", "Int32",
        "SsUInt8", "SsUInt16", "SsUInt32", "SsInt8", "SsInt16", "SsInt32"
    };
    private static readonly HashSet<string> GlobalsClassNames = new(StringComparer.Ordinal) {
        "DsGlobals", "EsGlobals", "CsGlobals", "FsGlobals", "GsGlobals"
    };
    private static readonly System.Text.RegularExpressions.Regex LocationClassName = new(
        @"^(Segment[0-9A-F]{4}|Image(Minus)?[0-9A-F]{4})Globals$");
    private static readonly HashSet<string> TableClassNames = new(StringComparer.Ordinal) {
        "DsTables", "EsTables", "CsTables", "FsTables", "GsTables"
    };
    private static readonly System.Text.RegularExpressions.Regex LocationTableClassName = new(
        @"^(Segment[0-9A-F]{4}|Image(Minus)?[0-9A-F]{4})Tables$");
    /// <summary>The generic local names: a width prefix and a number (<c>word1</c>,
    /// <c>byte2</c>, <c>dword1</c>). The generator's temporaries and variables never take this
    /// shape (<c>flagOperand_0103</c>, <c>dxAx_003A</c>, <c>cs1</c>, <c>arg0</c>, <c>value</c>
    /// keyword arguments).</summary>
    private static readonly System.Text.RegularExpressions.Regex RegisterLocalName =
        new("^(byte|word|dword|flag)[0-9]+$");
    private static readonly HashSet<string> RegisterNames = new(StringComparer.Ordinal) {
        "AX", "CX", "DX", "BX", "SP", "BP", "SI", "DI",
        "ES", "CS", "SS", "DS", "FS", "GS", "IP",
        "AL", "CL", "DL", "BL", "AH", "CH", "DH", "BH",
        "EAX", "ECX", "EDX", "EBX", "ESP", "EBP", "ESI", "EDI"
    };

    /// <summary>Whether <paramref name="name"/> is a generated register local; every one of them is
    /// numbered.</summary>
    private static bool IsNumberedRegisterLocal(string name) =>
        RegisterLocalName.IsMatch(name);
    private static readonly HashSet<SyntaxKind> CompoundAssignmentKinds = new() {
        SyntaxKind.AddAssignmentExpression, SyntaxKind.SubtractAssignmentExpression,
        SyntaxKind.AndAssignmentExpression, SyntaxKind.OrAssignmentExpression,
        SyntaxKind.ExclusiveOrAssignmentExpression, SyntaxKind.LeftShiftAssignmentExpression,
        SyntaxKind.RightShiftAssignmentExpression
    };

    /// <summary>Metrics of one generated program, split along the file boundary S.1 established:
    /// every emulator-owned support file in <see cref="Support"/> and every other generated file
    /// in <see cref="Program"/>.</summary>
    internal sealed record GeneratedCodePartMetrics(GeneratedCodeMetrics Program, GeneratedCodeMetrics Support) {
        public IEnumerable<GeneratedCodeMetrics> Parts {
            get {
                yield return Program;
                yield return Support;
            }
        }
    }

    /// <summary>True for the support file names <see cref="GeneratedOverrideNames"/> assigns in S.1.</summary>
    public static bool IsSupportFileName(string fileName) =>
        fileName == GeneratedOverrideNames.SupplierFileName
        || (fileName.StartsWith(GeneratedOverrideNames.OverrideClassName + ".Support.", StringComparison.Ordinal)
            && fileName.EndsWith(".cs", StringComparison.Ordinal));

    public static GeneratedCodeMetrics Collect(string fixture, GeneratedCompilation compilation) {
        EnsureBinding(compilation);
        return Collect(fixture, compilation, compilation.SyntaxTrees.Select(tree => tree.GetRoot()).ToArray());
    }

    /// <summary>Measures the program part and the support part of <paramref name="compilation"/> separately.</summary>
    public static GeneratedCodePartMetrics CollectParts(string fixture, GeneratedCompilation compilation) {
        EnsureBinding(compilation);
        SyntaxNode[] programRoots = RootsOf(compilation.SyntaxTrees.Where(tree => !IsSupportFileName(tree.FilePath)));
        SyntaxNode[] supportRoots = RootsOf(compilation.SyntaxTrees.Where(tree => IsSupportFileName(tree.FilePath)));
        return new GeneratedCodePartMetrics(
            Collect(fixture, compilation, programRoots),
            Collect(fixture, compilation, supportRoots));
    }

    private static SyntaxNode[] RootsOf(IEnumerable<SyntaxTree> trees) =>
        trees.Select(tree => tree.GetRoot()).ToArray();

    public static IReadOnlyDictionary<string, GeneratedCodeMetrics> CollectMethods(
        string fixture, GeneratedCompilation compilation) {
        EnsureBinding(compilation);
        SortedDictionary<string, GeneratedCodeMetrics> methods = new(StringComparer.Ordinal);
        for (int treeIndex = 0; treeIndex < compilation.SyntaxTrees.Count; treeIndex++) {
            SyntaxTree tree = compilation.SyntaxTrees[treeIndex];
            SemanticModel model = compilation.Compilation.GetSemanticModel(tree);
            foreach (BaseMethodDeclarationSyntax method in tree.GetRoot().DescendantNodes()
                         .OfType<BaseMethodDeclarationSyntax>()) {
                IMethodSymbol symbol = model.GetDeclaredSymbol(method)
                    ?? throw new InvalidOperationException($"Unbound method in {fixture}.");
                string key = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                string fileLabel = tree.FilePath.Length == 0 ? $"tree={treeIndex}" : tree.FilePath;
                methods.Add(key, Collect(fixture, compilation, [method]) with {
                    SourceLocation = $"file={fileLabel},line={method.GetLocation().GetLineSpan().StartLinePosition.Line + 1}"
                });
            }
        }
        return methods;
    }

    private static void EnsureBinding(GeneratedCompilation compilation) {
        Diagnostic[] errors = compilation.Compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        if (errors.Length != 0) {
            throw new InvalidOperationException("Cannot measure unbound generated source:" + Environment.NewLine
                + string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        }
    }

    /// <summary>Sums the metrics over every syntax tree of one generated program; per-file invariants
    /// (for example every label being a goto target) are computed on the merged walk, which is the
    /// same as per-tree here because every counted construct is local to one method.</summary>
    private static GeneratedCodeMetrics Collect(string fixture, GeneratedCompilation compilation, IReadOnlyList<SyntaxNode> roots) {
        MetricsWalker walker = new(compilation.Compilation);
        int lines = 0;
        int dataComments = 0;
        foreach (SyntaxNode root in roots) {
            walker.Visit(root);
            if (root is CompilationUnitSyntax) {
                lines += root.SyntaxTree.GetText().Lines.Count;
            } else {
                lines += root.GetLocation().GetLineSpan().EndLinePosition.Line
                    - root.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            }
            dataComments += root.DescendantTrivia()
                .Count(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                    && trivia.ToString().TrimStart().StartsWith("// DOS ", StringComparison.Ordinal));
        }

        bool wholeFixture = roots.All(root => root is CompilationUnitSyntax);
        ImmutableArray<Diagnostic> warnings = compilation.EmitResult.Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning)
            .Where(diagnostic => wholeFixture || roots.Any(root => diagnostic.Location.SourceTree == root.SyntaxTree
                && root.FullSpan.Contains(diagnostic.Location.SourceSpan)))
            .ToImmutableArray();
        ImmutableArray<string> warningIds = warnings
            .Select(diagnostic => diagnostic.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToImmutableArray();

        return walker.ToMetrics(fixture, lines, dataComments, warnings.Length, warningIds);
    }

    private sealed class MetricsWalker(CSharpCompilation compilation) : CSharpSyntaxWalker {
        private readonly IReadOnlyDictionary<SyntaxTree, SemanticModel> _models =
            compilation.SyntaxTrees.ToDictionary(tree => tree, tree => compilation.GetSemanticModel(tree));
        public HashSet<ISymbol> Locals { get; } = new(SymbolEqualityComparer.Default);
        public Dictionary<string, int> DeviceCallsByReceiver { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> ServiceCallsByOperation { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> DeviceCallsByOperation { get; } = new(StringComparer.Ordinal);
        public int PortWrapperCalls { get; private set; }
        public int RawIoCalls { get; private set; }
        public int RegisterReads { get; private set; }
        public int RegisterWrites { get; private set; }
        public int PlainRegisterAssignments { get; private set; }
        public int LocalReads { get; private set; }
        public int LocalWrites { get; private set; }
        public int BookkeepingCalls { get; private set; }
        public int Statements { get; private set; }
        public int Methods { get; private set; }
        public int Labels { get; private set; }
        public int GotoStatements { get; private set; }
        public HashSet<string> GotoTargets { get; } = new(StringComparer.Ordinal);
        public int DistinctGotoTargetsPerMethod { get; private set; }
        public int CheckExternalEvents { get; private set; }
        public int VerifySpeculativeEntryOrFail { get; private set; }
        public int FailAsUntested { get; private set; }
        public int UncheckedExpressions { get; private set; }
        public int Casts { get; private set; }
        public int TryStatements { get; private set; }
        public int AluCalls { get; private set; }
        public int StatusFlagReads { get; private set; }
        public int DoLoops { get; private set; }
        public int WhileTrueLoops { get; private set; }
        public int ForLoops { get; private set; }
        public int IfStatements { get; private set; }
        public int BreakStatements { get; private set; }
        public int ContinueStatements { get; private set; }
        public int StackCalls { get; private set; }
        public int FlagAssignments { get; private set; }
        public int MethodVariables { get; private set; }
        public int CompoundAssignments { get; private set; }
        public int TupleSwaps { get; private set; }
        public int MemoryAccesses { get; private set; }
        public int GlobalAccesses { get; private set; }
        public int LocationAccesses { get; private set; }
        public int TableAccesses { get; private set; }
        public int InterruptCalls { get; private set; }
        public int InterruptCallReturnedElsewhere { get; private set; }
        public Dictionary<string, int> ServiceCallsByReceiver { get; } = new(StringComparer.Ordinal);
        public int StringServiceCalls { get; private set; }
        public int RegisterLocals { get; private set; }
        public int RegisterLocalsMulti { get; private set; }
        public int SignedLocals { get; private set; }
        public int WriteBacks { get; private set; }
        public int FrameAccesses { get; private set; }
        public int SavedPairs { get; private set; }

        /// <summary>Builds the <see cref="GeneratedCodeMetrics"/> of the walked roots from the
        /// counted state and the caller-measured line, comment and warning counts.</summary>
        public GeneratedCodeMetrics ToMetrics(string fixture, int lines, int dataComments,
            int warnings, ImmutableArray<string> warningIds) => new() {
            Fixture = fixture,
            Methods = Methods,
            Lines = lines,
            Labels = Labels,
            GotoStatements = GotoStatements,
            DistinctGotoTargets = DistinctGotoTargetsPerMethod,
            CheckExternalEvents = CheckExternalEvents,
            VerifySpeculativeEntryOrFail = VerifySpeculativeEntryOrFail,
            FailAsUntested = FailAsUntested,
            UncheckedExpressions = UncheckedExpressions,
            Casts = Casts,
            TryStatements = TryStatements,
            AluCalls = AluCalls,
            StatusFlagReads = StatusFlagReads,
            DoLoops = DoLoops,
            WhileTrueLoops = WhileTrueLoops,
            ForLoops = ForLoops,
            IfStatements = IfStatements,
            BreakStatements = BreakStatements,
            ContinueStatements = ContinueStatements,
            StackCalls = StackCalls,
            FlagAssignments = FlagAssignments,
            MethodVariables = MethodVariables,
            CompoundAssignments = CompoundAssignments,
            TupleSwaps = TupleSwaps,
            MemoryAccesses = MemoryAccesses,
            GlobalAccesses = GlobalAccesses,
            LocationAccesses = LocationAccesses,
            TableAccesses = TableAccesses,
            DataComments = dataComments,
            InterruptCalls = InterruptCalls,
            InterruptCallReturnedElsewhere = InterruptCallReturnedElsewhere,
            ServiceCallsByReceiver = ServiceCallsByReceiver,
            StringServiceCalls = StringServiceCalls,
            RegisterLocals = RegisterLocals,
            RegisterLocalsMulti = RegisterLocalsMulti,
            SignedLocals = SignedLocals,
            WriteBacks = WriteBacks,
            FrameAccesses = FrameAccesses,
            SavedPairs = SavedPairs,
            DeviceCallsByReceiver = DeviceCallsByReceiver,
            ServiceCallsByOperation = ServiceCallsByOperation,
            DeviceCallsByOperation = DeviceCallsByOperation,
            PortWrapperCalls = PortWrapperCalls,
            RawIoCalls = RawIoCalls,
            RegisterReads = RegisterReads,
            RegisterWrites = RegisterWrites,
            PlainRegisterAssignments = PlainRegisterAssignments,
            LocalVariables = Locals.Count,
            LocalReads = LocalReads,
            LocalWrites = LocalWrites,
            BookkeepingCalls = BookkeepingCalls,
            Statements = Statements,
            Warnings = warnings,
            WarningIds = warningIds
        };

        public override void Visit(SyntaxNode? node) {
            if (node is null) {
                return;
            }
            SemanticModel model = _models[node.SyntaxTree];
            if (node is InvocationExpressionSyntax && model.GetOperation(node) is INameOfOperation) {
                return;
            }
            if (node is StatementSyntax and not (BlockSyntax or LabeledStatementSyntax
                or EmptyStatementSyntax or LocalFunctionStatementSyntax)) {
                Statements++;
            }
            CountLocalDeclaration(node, model);
            if (node is IdentifierNameSyntax or MemberAccessExpressionSyntax
                && !(node.Parent is MemberAccessExpressionSyntax member && member.Name == node)) {
                CountValueAccess(model.GetOperation(node));
            }
            base.Visit(node);
        }

        private void CountLocalDeclaration(SyntaxNode node, SemanticModel model) {
            if (node is not (VariableDeclaratorSyntax or SingleVariableDesignationSyntax
                or ForEachStatementSyntax or CatchDeclarationSyntax)) {
                return;
            }
            if (model.GetDeclaredSymbol(node) is not ILocalSymbol local || !Locals.Add(local)) {
                return;
            }
            if (node is not VariableDeclaratorSyntax variable || variable.Initializer is not null) {
                LocalWrites++;
            }
        }

        private bool IsType(ITypeSymbol? symbol, Type type) =>
            SymbolEqualityComparer.Default.Equals(symbol, compilation.GetTypeByMetadataName(
                type.FullName ?? throw new InvalidOperationException($"Unnamed type {type}.")));

        private bool IsRegister(IPropertySymbol property) =>
            RegisterNames.Contains(property.Name)
            && (IsType(property.ContainingType, typeof(CSharpOverrideHelper))
                || IsType(property.ContainingType, typeof(State)));

        private void CountValueAccess(IOperation? operation) {
            if (operation is null) {
                return;
            }
            bool register = operation is IPropertyReferenceOperation property && IsRegister(property.Property);
            if (!register && operation is not ILocalReferenceOperation) {
                return;
            }
            (bool read, bool write) = AccessKind(operation);
            if (register) {
                RegisterReads += read ? 1 : 0;
                RegisterWrites += write ? 1 : 0;
            } else {
                LocalReads += read ? 1 : 0;
                LocalWrites += write ? 1 : 0;
            }
        }

        private static (bool Read, bool Write) AccessKind(IOperation operation) {
            IOperation target = operation;
            while (target.Parent is ITupleOperation or IConversionOperation
                or IParenthesizedOperation or IDeclarationExpressionOperation) {
                target = target.Parent;
            }
            return target.Parent switch {
                ICompoundAssignmentOperation assignment when ReferenceEquals(assignment.Target, target) => (true, true),
                IIncrementOrDecrementOperation => (true, true),
                IAssignmentOperation assignment when ReferenceEquals(assignment.Target, target) => (false, true),
                IArgumentOperation { Parameter.RefKind: RefKind.Out } => (false, true),
                IArgumentOperation { Parameter.RefKind: RefKind.Ref } => (true, true),
                _ => (true, false)
            };
        }

        /// <summary>The generic <c>flagN</c> names the current method binds to a status flag: an
        /// entry copy (<c>CarryFlag = flag1</c>) or the flag argument its <c>_Asm</c> wrapper passes
        /// at the parameter's position. Only those parameters stand for a census flag. A parameter
        /// bound to <c>DirectionFlag</c> or a promoted flag local of the same shape is not a flag
        /// read.</summary>
        private HashSet<string> _statusFlagParameterNames = new(StringComparer.Ordinal);

        public override void VisitMethodDeclaration(MethodDeclarationSyntax node) {
            Methods++;
            GotoTargets.Clear();
            _statusFlagParameterNames = StatusFlagBoundParameters(node);
            base.VisitMethodDeclaration(node);
            DistinctGotoTargetsPerMethod += GotoTargets.Count;
        }

        public override void VisitConstructorDeclaration(ConstructorDeclarationSyntax node) {
            GotoTargets.Clear();
            _statusFlagParameterNames = new(StringComparer.Ordinal);
            base.VisitConstructorDeclaration(node);
            DistinctGotoTargetsPerMethod += GotoTargets.Count;
        }

        /// <summary>The parameters of <paramref name="node"/> that hold the entry value of a status
        /// flag: the entry assignment copies them to a flag, or a caller passes a flag for them. A
        /// parameter the method assigns is a register local that starts with the entry value, so its
        /// reads are local reads and it is left out.</summary>
        private HashSet<string> StatusFlagBoundParameters(SyntaxNode node) {
            HashSet<string> names = new(StringComparer.Ordinal);
            SemanticModel model = _models[node.SyntaxTree];
            foreach (AssignmentExpressionSyntax assignment in node.DescendantNodes()
                    .OfType<AssignmentExpressionSyntax>()
                    .Where(assignment => assignment.Left is IdentifierNameSyntax flag
                        && StatusFlagNames.Contains(flag.Identifier.ValueText)
                        && assignment.Right is IdentifierNameSyntax parameter
                        && TypedFlagParameterName.IsMatch(parameter.Identifier.ValueText)
                        && model.GetSymbolInfo(parameter).Symbol is IParameterSymbol)) {
                names.Add(((IdentifierNameSyntax)assignment.Right).Identifier.ValueText);
            }
            if (model.GetDeclaredSymbol(node) is not IMethodSymbol method) {
                return names;
            }
            foreach (InvocationExpressionSyntax invocation in node.SyntaxTree.GetRoot()
                    .DescendantNodes().OfType<InvocationExpressionSyntax>()) {
                if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol invoked
                    || !SymbolEqualityComparer.Default.Equals(invoked, method)) {
                    continue;
                }
                SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
                for (int index = 0; index < arguments.Count && index < method.Parameters.Length;
                        index++) {
                    if (arguments[index].Expression is IdentifierNameSyntax flag
                        && StatusFlagNames.Contains(flag.Identifier.ValueText)) {
                        names.Add(method.Parameters[index].Name);
                    }
                }
            }
            names.ExceptWith(node.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(IsAssignmentTarget)
                .Select(target => target.Identifier.ValueText));
            return names;
        }

        public override void VisitLabeledStatement(LabeledStatementSyntax node) {
            Labels++;
            base.VisitLabeledStatement(node);
        }

        public override void VisitGotoStatement(GotoStatementSyntax node) {
            GotoStatements++;
            if (node.Expression is IdentifierNameSyntax identifier) {
                GotoTargets.Add(identifier.Identifier.ValueText);
            }
            base.VisitGotoStatement(node);
        }

        public override void VisitInvocationExpression(InvocationExpressionSyntax node) {
            string? name = GetInvokedName(node.Expression);
            if (name == CheckExternalEventsName) {
                CheckExternalEvents++;
            } else if (name == VerifySpeculativeEntryOrFailName
                || name == VerifySpeculativeRunOrFailName) {
                VerifySpeculativeEntryOrFail++;
            } else if (name == FailAsUntestedName) {
                FailAsUntested++;
            }
            CountOperationCall(node);
            if (node.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax target } member) {
                if (AluTargetNames.Contains(target.Identifier.ValueText)) {
                    AluCalls++;
                } else if (target.Identifier.ValueText == "Stack"
                    && StackMethodNames.Contains(member.Name.Identifier.ValueText)) {
                    StackCalls++;
                }
            }
            base.VisitInvocationExpression(node);
        }

        private void CountOperationCall(InvocationExpressionSyntax node) {
            if (_models[node.SyntaxTree].GetOperation(node) is not IInvocationOperation invocation) {
                return;
            }
            IMethodSymbol method = invocation.TargetMethod;
            if (IsType(method.ContainingType, typeof(CSharpOverrideHelper))) {
                if (method.Name == InterruptCallName) {
                    InterruptCalls++;
                } else if (method.Name == InterruptCallReturnedElsewhereName) {
                    InterruptCallReturnedElsewhere++;
                } else if (method.Name is "In8" or "In16" or "In32" or "Out8" or "Out16" or "Out32") {
                    RawIoCalls++;
                }
            }
            if (IsType(method.ContainingType, typeof(IOPortDispatcher))
                && method.Name is "ReadByte" or "ReadWord" or "ReadDWord" or "WriteByte" or "WriteWord" or "WriteDWord") {
                RawIoCalls++;
            }
            if (HasAttribute(method, typeof(PortWrapperAttribute))) {
                PortWrapperCalls++;
                return;
            }
            if (invocation.Instance is not IPropertyReferenceOperation receiver
                || !IsType(receiver.Property.ContainingType, typeof(CSharpOverrideHelper))) {
                return;
            }
            string receiverName = receiver.Property.Name;
            if (IsType(method.ContainingType, typeof(DosInt21Handler))
                && method.Name == nameof(DosInt21Handler.RecordCallerStack)) {
                BookkeepingCalls++;
            } else if (IsServiceImplementation(receiver.Property.Type, method)) {
                Increment(ServiceCallsByReceiver, receiverName);
                Increment(ServiceCallsByOperation, $"{receiverName}.{method.Name}");
                if (node.ArgumentList.DescendantNodes().OfType<LiteralExpressionSyntax>()
                    .Any(literal => literal.IsKind(SyntaxKind.StringLiteralExpression))) {
                    StringServiceCalls++;
                }
            } else if (IsDeviceOperation(receiverName, method)) {
                Increment(DeviceCallsByReceiver, receiverName);
                Increment(DeviceCallsByOperation, $"{receiverName}.{method.Name}");
            }
        }

        private bool IsDeviceOperation(string receiverName, IMethodSymbol method) {
            if (DeviceOperationRegistry.ReceiverType(receiverName) is null) {
                return false;
            }
            if (HasAttribute(method, typeof(PortSequenceStepAttribute))) {
                return true;
            }
            return method.Name switch {
                nameof(PitTimer.ProgramChannel) => IsType(method.ContainingType, typeof(PitTimer)),
                nameof(Opl3Fm.WriteRegister) => IsType(method.ContainingType, typeof(Opl3Fm)),
                _ => false
            };
        }

        private bool HasAttribute(ISymbol symbol, Type type) =>
            symbol.GetAttributes().Any(attribute => IsType(attribute.AttributeClass, type));

        private bool IsServiceImplementation(ITypeSymbol receiver, IMethodSymbol method) {
            for (INamedTypeSymbol? type = receiver as INamedTypeSymbol; type is not null; type = type.BaseType) {
                foreach (IMethodSymbol declaration in type.GetMembers().OfType<IMethodSymbol>()) {
                    if (declaration.GetAttributes().Any(attribute =>
                        IsType(attribute.AttributeClass, typeof(InterruptServiceAttribute))
                        && attribute.NamedArguments.Any(argument =>
                            argument.Key == nameof(InterruptServiceAttribute.Implementation)
                            && argument.Value.Value is string name && name == method.Name))) {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void Increment(Dictionary<string, int> counts, string key) =>
            counts[key] = counts.GetValueOrDefault(key) + 1;

        public override void VisitAssignmentExpression(AssignmentExpressionSyntax node) {
            if (node.Left is IdentifierNameSyntax flag && StatusFlagNames.Contains(flag.Identifier.ValueText)) {
                FlagAssignments++;
            }
            if (CompoundAssignmentKinds.Contains(node.Kind())) {
                CompoundAssignments++;
            }
            if (IsTupleSwap(node)) {
                TupleSwaps++;
            }
            if (_models[node.SyntaxTree].GetOperation(node) is ISimpleAssignmentOperation assignment
                && assignment.Target is IPropertyReferenceOperation property && IsRegister(property.Property)) {
                PlainRegisterAssignments++;
                if (IsLocalWriteBack(assignment.Value, property.Property.Type)) {
                    WriteBacks++;
                }
            }
            base.VisitAssignmentExpression(node);
        }

        /// <summary>Recognizes a local value or its upper half copied to a CPU register.
        /// Other shifts and arithmetic remain computations rather than write-backs.</summary>
        private static bool IsLocalWriteBack(IOperation value, ITypeSymbol targetType) {
            value = WithoutConversions(value, includeExplicit: true);
            if (value is ILocalReferenceOperation) {
                return true;
            }
            if (value is not IBinaryOperation {
                    OperatorKind: BinaryOperatorKind.RightShift, OperatorMethod: null } shift
                || WithoutConversions(shift.LeftOperand, includeExplicit: false)
                    is not ILocalReferenceOperation local
                || !shift.RightOperand.ConstantValue.HasValue
                || shift.RightOperand.ConstantValue.Value is not int count) {
                return false;
            }
            return (targetType.SpecialType, local.Local.Type.SpecialType, count) is
                (SpecialType.System_Byte, SpecialType.System_UInt16 or SpecialType.System_Int16,
                    (int)BitWidth.BYTE_8)
                or (SpecialType.System_UInt16, SpecialType.System_UInt32 or SpecialType.System_Int32,
                    (int)BitWidth.WORD_16)
                or (SpecialType.System_UInt32, SpecialType.System_UInt64 or SpecialType.System_Int64,
                    (int)BitWidth.DWORD_32);
        }

        private static IOperation WithoutConversions(IOperation value, bool includeExplicit) {
            while (true) {
                if (value is IConversionOperation conversion
                    && (includeExplicit || conversion.IsImplicit || conversion.Conversion.IsIdentity)) {
                    value = conversion.Operand;
                } else if (value is IParenthesizedOperation parentheses) {
                    value = parentheses.Operand;
                } else {
                    return value;
                }
            }
        }

        private bool IsTupleSwap(AssignmentExpressionSyntax node) {
            if (node.Left is not TupleExpressionSyntax { Arguments.Count: 2 } left
                || node.Right is not TupleExpressionSyntax { Arguments.Count: 2 } right) {
                return false;
            }
            SemanticModel model = _models[node.SyntaxTree];
            ISymbol? first = model.GetSymbolInfo(left.Arguments[0].Expression).Symbol;
            ISymbol? second = model.GetSymbolInfo(left.Arguments[1].Expression).Symbol;
            return first is not null && second is not null
                && SymbolEqualityComparer.Default.Equals(first, model.GetSymbolInfo(right.Arguments[1].Expression).Symbol)
                && SymbolEqualityComparer.Default.Equals(second, model.GetSymbolInfo(right.Arguments[0].Expression).Symbol);
        }

        public override void VisitElementAccessExpression(ElementAccessExpressionSyntax node) {
            if (node.Expression is IdentifierNameSyntax identifier
                && MemoryIndexerNames.Contains(identifier.Identifier.ValueText)) {
                MemoryAccesses++;
            }
            base.VisitElementAccessExpression(node);
        }

        public override void VisitMemberAccessExpression(MemberAccessExpressionSyntax node) {
            if (node.Expression is IdentifierNameSyntax identifier
                && node.Name is IdentifierNameSyntax) {
                string className = identifier.Identifier.ValueText;
                if (GlobalsClassNames.Contains(className) || LocationClassName.IsMatch(className)) {
                    MemoryAccesses++;
                    GlobalAccesses++;
                    if (LocationClassName.IsMatch(className)) {
                        LocationAccesses++;
                    }
                } else if (TableClassNames.Contains(className) || LocationTableClassName.IsMatch(className)) {
                    MemoryAccesses++;
                    TableAccesses++;
                    if (LocationTableClassName.IsMatch(className)) {
                        LocationAccesses++;
                    }
                } else if (className == "frame") {
                    MemoryAccesses++;
                    FrameAccesses++;
                }
            }
            base.VisitMemberAccessExpression(node);
        }

        public override void VisitLocalDeclarationStatement(LocalDeclarationStatementSyntax node) {
            if (node.Parent is BlockSyntax { Parent: MethodDeclarationSyntax }) {
                MethodVariables++;
                if (node.Declaration.Variables.Any(variable =>
                        IsNumberedRegisterLocal(variable.Identifier.ValueText))) {
                    RegisterLocals++;
                    if (node.Declaration.Variables.Any(variable =>
                            IsNumberedRegisterLocal(variable.Identifier.ValueText))) {
                        RegisterLocalsMulti++;
                    }
                    if (node.Declaration.Type is PredefinedTypeSyntax { Keyword.ValueText: "short" or "sbyte" or "int" }) {
                        SignedLocals++;
                    }
                }
                SavedPairs += node.Declaration.Variables.Count(variable =>
                    variable.Identifier.ValueText.StartsWith("saved", StringComparison.Ordinal));
            }
            base.VisitLocalDeclarationStatement(node);
        }

        public override void VisitIdentifierName(IdentifierNameSyntax node) {
            if (IsCountedFlagName(node) && !IsAssignmentTarget(node)) {
                StatusFlagReads++;
            }
            base.VisitIdentifierName(node);
        }

        /// <summary>Whether <paramref name="node"/> names a flag the IR actually reads: a status
        /// flag name or a typed flag parameter that is not a generated flag use. A parameter also
        /// must not be the entry assignment to its flag or a member name (<c>r.carryFlag</c> reads a
        /// service call result tuple, not the CPU flag). A generic <c>flagN</c> name counts only
        /// when <see cref="StatusFlagBoundParameters"/> has it: a promoted flag local of the same
        /// shape is a local, not a flag read.</summary>
        private bool IsCountedFlagName(IdentifierNameSyntax node) {
            string name = node.Identifier.ValueText;
            bool flagName = TypedFlagParameterNames.Contains(name)
                || (TypedFlagParameterName.IsMatch(name) && _statusFlagParameterNames.Contains(name));
            bool typedParameterRead = flagName
                && !IsFlagParameterEntryAssignment(node)
                && (node.Parent is not MemberAccessExpressionSyntax memberAccess
                    || memberAccess.Name != node);
            return (StatusFlagNames.Contains(name) || typedParameterRead) && !IsGeneratedFlagUse(node);
        }

        public override void VisitCheckedExpression(CheckedExpressionSyntax node) {
            if (node.Keyword.IsKind(SyntaxKind.UncheckedKeyword)) {
                UncheckedExpressions++;
            }
            base.VisitCheckedExpression(node);
        }

        public override void VisitCastExpression(CastExpressionSyntax node) {
            Casts++;
            base.VisitCastExpression(node);
        }

        public override void VisitTryStatement(TryStatementSyntax node) {
            TryStatements++;
            base.VisitTryStatement(node);
        }

        public override void VisitDoStatement(DoStatementSyntax node) {
            DoLoops++;
            base.VisitDoStatement(node);
        }

        public override void VisitForStatement(ForStatementSyntax node) {
            ForLoops++;
            base.VisitForStatement(node);
        }

        public override void VisitWhileStatement(WhileStatementSyntax node) {
            if (node.Condition.IsKind(SyntaxKind.TrueLiteralExpression)) {
                WhileTrueLoops++;
            }
            base.VisitWhileStatement(node);
        }

        public override void VisitIfStatement(IfStatementSyntax node) {
            IfStatements++;
            base.VisitIfStatement(node);
        }

        public override void VisitBreakStatement(BreakStatementSyntax node) {
            BreakStatements++;
            base.VisitBreakStatement(node);
        }

        public override void VisitContinueStatement(ContinueStatementSyntax node) {
            ContinueStatements++;
            base.VisitContinueStatement(node);
        }

        private static string? GetInvokedName(ExpressionSyntax expression) {
            if (expression is IdentifierNameSyntax identifier) {
                return identifier.Identifier.ValueText;
            }
            if (expression is MemberAccessExpressionSyntax memberAccess) {
                return memberAccess.Name.Identifier.ValueText;
            }
            return null;
        }

        /// <summary>Whether <paramref name="node"/> is a typed flag parameter in the entry
        /// assignment <c>Flag = parameter;</c> the signature surface prints before the body: a
        /// flag write, not a flag read the IR performs.</summary>
        private static bool IsFlagParameterEntryAssignment(IdentifierNameSyntax node) =>
            node.Parent is AssignmentExpressionSyntax assignment
            && assignment.Right == node
            && assignment.Left is IdentifierNameSyntax flag
            && StatusFlagNames.Contains(flag.Identifier.ValueText);

        /// <summary>Whether <paramref name="node"/> is a flag or flag parameter name the
        /// typed-signature surface prints without a matching IR flag read: a flag output in a
        /// <c>return</c>, a flag argument of a typed call's <c>() => f(...)</c> lambda, or a
        /// flag argument of a direct call of a generated method. An <c>_Asm</c> entry wrapper and a
        /// tail call to a void method print that call: <c>f(AX, CarryFlag);</c>.</summary>
        private bool IsGeneratedFlagUse(IdentifierNameSyntax node) =>
            node.Ancestors().Any(ancestor => ancestor switch {
                ReturnStatementSyntax or SimpleLambdaExpressionSyntax or ParenthesizedLambdaExpressionSyntax => true,
                InvocationExpressionSyntax { Expression: IdentifierNameSyntax } invocation =>
                    _models[invocation.SyntaxTree].GetSymbolInfo(invocation).Symbol
                        is IMethodSymbol { DeclaringSyntaxReferences.IsEmpty: false },
                _ => false
            });

        private static bool IsAssignmentTarget(IdentifierNameSyntax node) {
            SyntaxNode target = node;
            while (target.Parent is MemberAccessExpressionSyntax memberAccess && memberAccess.Name == target
                   || target.Parent is ArgumentSyntax
                   || target.Parent is TupleExpressionSyntax) {
                target = target.Parent;
            }
            return target.Parent is AssignmentExpressionSyntax assignment && assignment.Left == target;
        }
    }
}
