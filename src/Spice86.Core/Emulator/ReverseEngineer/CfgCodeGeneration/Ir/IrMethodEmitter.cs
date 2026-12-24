namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Operations;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Value;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionRenderer;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.Registers;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ast;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Data;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir.Memory;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir.Passes;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir.Ssa;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model.Plan;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ssa;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Structuring;
using Spice86.Core.Emulator.ReverseEngineer.Contracts;
using Spice86.Core.Emulator.ReverseEngineer.ControlFlowGraph.Analysis;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Core.Emulator.ReverseEngineer.Graph;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

using static Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ast.CodeGenerationAst;

/// <summary>
/// Emits one generated C# method per CFG partition: the method is lifted to <see cref="IrMethod"/>,
/// run through the IR passes, lowered to <see cref="LoweredBlock{TBlock}"/>s, structured and printed.
/// </summary>
internal sealed class IrMethodEmitter(
    CfgGeneratorContext context,
    CpuFaultWrapper cpuFaultWrapper,
    InstructionLowerer lowerer,
    AstInstructionRenderer assemblyRenderer,
    HardwareInterruptEffectBuilder effectBuilder,
    bool collectCensuses,
    bool verify,
    bool serviceCallNotifications,
    bool printAsmComments,
    BranchProbeSites? branchProbes = null,
    bool deviceOperations = true,
    bool instructionProbes = false) {

    private readonly IrLifter _lifter = new(context, lowerer, assemblyRenderer);
    private readonly bool _printAsmComments = printAsmComments;

    /// <summary>Builds the AST of <paramref name="method"/> and times the lift, each IR pass and the
    /// lowering and structuring into <paramref name="timer"/>. Printing is deferred to
    /// <see cref="Print"/> so the generator can resolve global names over the accesses of the whole
    /// program before any method is printed.</summary>
    /// <returns>The prepared method to hand to <see cref="Print"/>.</returns>
    public PreparedMethod Prepare(MethodPlan method, GenerationStepTimer timer) =>
        Prepare(method, timer, IrLifter.NoEffects, IrLifter.NoEffects, IrLifter.NoFaultReads,
            NoEntryFacts, typedSignatures: null);

    /// <summary>No entry fact: the behaviour of a first-round prepare.</summary>
    private static readonly IReadOnlyDictionary<ICfgNode, IrSegmentEntryFact> NoEntryFacts =
        new Dictionary<ICfgNode, IrSegmentEntryFact>();

    /// <inheritdoc cref="Prepare(MethodPlan, GenerationStepTimer)" />
    /// <param name="exitEffects">Return-exit effects to apply at lift time, from the first
    /// <see cref="ProgramAnalysis"/> round of the calling conventions.</param>
    /// <param name="callEffects">Resolved-call summaries to apply at lift time, from the first
    /// <see cref="ProgramAnalysis"/> round of the calling conventions.</param>
    /// <param name="faultReads">Fault-path read sets to apply at lift time, from the first
    /// <see cref="ProgramAnalysis"/> round of the calling conventions.</param>
    /// <param name="entryFacts">The segment entry facts the previous analysis round proved at
    /// each of the method's entries: the SSA's entry versions resolve through them.</param>
    /// <param name="typedSignatures">The previous analysis round's typed signatures: a summarized
    /// call to a typed target takes the callee's parameters as operand arguments.</param>
    public PreparedMethod Prepare(MethodPlan method, GenerationStepTimer timer,
        IReadOnlyDictionary<ICfgNode, IrEffects> exitEffects,
        IReadOnlyDictionary<ICfgNode, IrEffects> callEffects,
        IReadOnlyDictionary<ICfgNode, CpuValues> faultReads,
        IReadOnlyDictionary<ICfgNode, IrSegmentEntryFact> entryFacts,
        TypedSignatures? typedSignatures) {
        IrMethod irMethod = timer.Measure("lift",
            () => _lifter.Lift(method, exitEffects, callEffects, faultReads, typedSignatures));
        CpuValues liftedWrites = IrExitReliability.WritesOf(irMethod);
        int liftedBlocks = irMethod.Blocks.Count;
        int liftedStatements = irMethod.Blocks.Sum(block => block.Statements.Count);
        if (branchProbes is not null) {
            IrBranchOrigins.StampConditionalValues(irMethod);
        }
        // The device operations pass only combines accesses of ports the map gives a device for, so an
        // empty map leaves every port access as its own statement.
        IReadOnlyDictionary<ushort, Type> deviceOperationPorts = deviceOperations
            ? context.Program.Inputs.IoPorts
            : new Dictionary<ushort, Type>();
        IrFullPipelineResult pipeline = IrPassPipeline.RunAll(irMethod, verify, collectCensuses,
            deviceOperationPorts, effectBuilder.HasOnlyBuiltInTargets,
            context.Program.Inputs.HardwareInterrupts.ProgramSetCurrentPsp,
            context.ExecChildEntries, context.Policy,
            timer);
        if (branchProbes is not null) {
            IrBranchOrigins.StampTerminators(irMethod);
        }
        ConstantMemoryAccessTable constantMemoryAccesses = IrConstantMemoryAccesses.Collect(irMethod);
        (BlockNode EntryDispatch, BlockNode Body, GotoCensus Census, GotoTargets Targets) structured =
            timer.Measure("lowering and structuring", () => {
                BlockGraph<IrBlock> graph = irMethod.ToStructuringGraph();
                DominatorTree<IrBlock> dominators = DominatorTreeBuilder.BuildFromEntries(graph);
                DepthFirstOrdering<IrBlock> traversal = new([.. graph.EntryBlocks, .. graph.Blocks],
                    graph.GetSuccessors);
                NaturalLoopForest<IrBlock> loops = NaturalLoopForest<IrBlock>.Build(graph,
                    traversal.RetreatingEdges, dominators);
                List<LoweredBlock<IrBlock>> loweredBlocks = [.. IrBlockLowering.Lower(irMethod,
                    irMethod.Blocks, graph, dominators, loops)];
                WrapFaultRuns(loweredBlocks, method);
                Dictionary<ICfgNode, IrBlock> startBlockByNode = irMethod.Blocks
                    .Where(block => block.StartsInstruction)
                    .ToDictionary(block => block.EntryOrigin);
                BlockNode dispatch = EntryDispatch.Build(context, method, lowerer.HardwareInterruptEffect, node => startBlockByNode[node]);
                HashSet<IGotoTarget> entryTargets = irMethod.Entries
                    .Select(entry => (IGotoTarget)entry.Block).ToHashSet();
                (BlockNode lowered, GotoCensus gotos, GotoTargets gotoTargets) = MethodBodyEmitter.Structure(
                    dispatch, loweredBlocks, loops, irMethod.Name, entryTargets, block => block.Origins,
                    allowLocalsDeclaredInBlock: true, localsDeclaredInDominatingBlocks: true,
                    instructionProbes);
                return (dispatch, lowered, gotos, gotoTargets);
            });
        FrameSlotPlan? framePlan = timer.Measure("frame slots", () => BuildFramePlan(irMethod, pipeline.Ssa, method));
        IrSegmentFacts entryFactSet = EntryFactsOf(irMethod, entryFacts);
        SaveRestorePairs.SavedPairPlan savedPairs =
            SaveRestorePairs.Plan(irMethod, pipeline.Ssa, entryFactSet, context.Policy);
        BlockNode body = structured.Body;
        if (savedPairs.Pairs.Count > 0) {
            body = SaveRestorePairs.Apply(body, savedPairs);
        }
        MethodEmission emission = BuildEmission(irMethod, pipeline, structured.Census,
            body, liftedBlocks, liftedStatements, constantMemoryAccesses, framePlan);
        IrStackSlots stackSlots =
            IrStackSlots.ComputeNeutral(irMethod, pipeline.Ssa, entryFactSet, context.Policy);
        return new PreparedMethod(method, irMethod, pipeline.Ssa, pipeline.DosCalls,
            structured.EntryDispatch, body,
            structured.Targets, emission, framePlan, savedPairs, entryFactSet, stackSlots,
            liftedWrites);
    }

    /// <summary>The entry facts of <paramref name="irMethod"/>'s own blocks: only entries the
    /// consumed set covers carry a fact; every other stays symbolic.</summary>
    private static IrSegmentFacts EntryFactsOf(IrMethod irMethod,
        IReadOnlyDictionary<ICfgNode, IrSegmentEntryFact> entryFacts) {
        IrSegmentFacts facts = new();
        foreach (IrEntry entry in irMethod.Entries
                .Where(entry => entryFacts.ContainsKey(entry.Node))) {
            facts.SetEntry(entry.Block, entryFacts[entry.Node]);
        }
        return facts;
    }

    /// <summary>The frame slot plan of <paramref name="irMethod"/> when it accesses SS through a
    /// register term and the policy combines instructions: the frame analysis runs only then (every
    /// other method has nothing to prove).
    /// </summary>
    private FrameSlotPlan? BuildFramePlan(IrMethod irMethod, IrSsa ssa, MethodPlan method) {
        if (!context.Policy.CombinesInstructions) {
            return null;
        }
        bool stackAccess = irMethod.Blocks.SelectMany(block => block.Statements).Any(statement =>
            IrAstChildren.Descendants(statement.Node).OfType<SegmentedPointerNode>()
                .Any(pointer => pointer.Segment is SegmentRegisterNode {
                    RegisterIndex: (int)SegmentRegisterIndex.SsIndex }));
        if (!stackAccess) {
            return null;
        }
        IrFrames frames = IrFrames.Compute(irMethod, ssa,
            IrStackSlots.Compute(irMethod, new IrMemoryAliasAnalysis(irMethod, ssa, context.Policy),
                _ => null),
            statement => {
                if (statement.Origin is CfgInstruction instruction) {
                    return effectBuilder.CallTargetWrites(instruction);
                }
                return CpuValues.Registers;
            });
        return FrameSlotPlan.Build(irMethod, frames, $"{method.MethodName}Frame");
    }

    /// <summary>Resolves the per-method print inputs of <paramref name="prepared"/> from
    /// <paramref name="analysis"/>: its typed signature, its register-local plan with the
    /// write-backs applied to the body (the plan is dropped and the original body kept when the
    /// write-backs cannot be applied) and its parameter reads. Timed into
    /// <paramref name="timer"/>.</summary>
    public AnalyzedMethod Analyze(PreparedMethod prepared, ProgramAnalysis analysis, GenerationStepTimer timer) {
        MethodPlan method = prepared.Method;
        return timer.Measure("register locals", () => {
            TypedSignature? signature = analysis.TypedSignatures.Of(method.MethodName);
            (BlockNode body, IReadOnlyList<(SegmentedAddress Address, int ArgumentBytes)> stackSpaceCallSites) =
                analysis.StackArguments.Apply(prepared.Body);
            IrSsa ssa = prepared.Ssa;
            IReadOnlyList<SaveRestorePairs.RemovedSave> removedSaves = [];
            if (signature is not null && prepared.SavedPairs.RemovedSaves.Count > 0) {
                // The pair is dropped before the register-local plan: its removal leaves the IR,
                // so the return merge sees the block the printer will emit. A write of the saved
                // register that survives into the printed body (the frame's bp = sp prints when BP
                // is still read) would leave it without its entry value, so the pair stays.
                (BlockNode withoutSaves, IReadOnlyList<SaveRestorePairs.RemovedSave> removed) =
                    SaveRestorePairs.ApplyRemoved(body, prepared.SavedPairs.RemovedSaves);
                if (removed.Count > 0 && !WritesSavedRegister(withoutSaves, removed)) {
                    body = withoutSaves;
                    removedSaves = removed;
                    ssa = RemoveSavedStatements(prepared.IrMethod, ssa, removed, timer);
                }
            }
            RegisterLocalPlan? registerLocals = RegisterLocalPromotion.Plan(prepared.IrMethod, ssa,
                ReservedLocalNames(prepared.IrMethod, signature, prepared.FramePlan,
                    analysis.StackArguments.PlanOf(method.MethodName)),
                UnprintedNodes(prepared.FramePlan), signature, analysis.TypedSignatures,
                (statement, mask) => CallPreserves(analysis.CallingConventions, method.MethodName,
                    statement, mask),
                new RoleNames.RoleNameContext(analysis.TypedSignatures, prepared.FramePlan),
                context.Policy);
            if (registerLocals.WriteBacks.Count > 0 || registerLocals.Dropped.Count > 0
                || registerLocals.Replacements.Count > 0) {
                if (RegisterLocalPromotion.ApplyToBody(body, registerLocals)
                        is { } rewrittenBody) {
                    body = rewrittenBody;
                } else {
                    registerLocals = null;
                }
            }
            IReadOnlyDictionary<IVisitableAstNode, string>? parameterReads = null;
            if (signature is not null) {
                parameterReads = analysis.TypedSignatures.BuildParameterReads(prepared.IrMethod,
                    ssa, signature);
            }
            if (context.Policy.CombinesInstructions) {
                body = StackRuns.Apply(body);
            }
            return new AnalyzedMethod(prepared, signature, parameterReads, registerLocals, body,
                removedSaves, stackSpaceCallSites, ssa);
        });
    }

    /// <summary>Whether <paramref name="body"/> still writes a register a removed save pair was
    /// going to restore: dropping the pair is right only while the register holds its entry value
    /// where the pop stood, so a surviving write - like the frame's <c>bp = sp</c> printing when BP
    /// is still read - keeps the pair.</summary>
    private static bool WritesSavedRegister(BlockNode body,
        IReadOnlyList<SaveRestorePairs.RemovedSave> saves) {
        HashSet<int> registers = [];
        foreach (SaveRestorePairs.RemovedSave save in saves
                .Where(save => save.Push.Arguments is [RegisterNode])) {
            registers.Add(((RegisterNode)save.Push.Arguments[0]).RegisterIndex);
        }
        return IrAstChildren.Descendants(body).Any(node =>
            node is BinaryOperationNode { BinaryOperation: BinaryOperation.ASSIGN,
                Left: RegisterNode target }
                && registers.Contains(target.RegisterIndex));
    }

    /// <summary>Removes the push and pop statements of every applied <paramref name="removed"/>
    /// pair from <paramref name="method"/> and returns the rebound SSA.</summary>
    private static IrSsa RemoveSavedStatements(IrMethod method, IrSsa ssa,
        IReadOnlyList<SaveRestorePairs.RemovedSave> removed, GenerationStepTimer timer) {
        IrEditor editor = new(ssa, timer);
        HashSet<IVisitableAstNode> nodes = new(ReferenceEqualityComparer.Instance);
        foreach (SaveRestorePairs.RemovedSave save in removed) {
            nodes.Add(save.Push);
            nodes.Add(save.Pop);
            if (save.SetBp is { } setBp) {
                nodes.Add(setBp);
            }
        }
        foreach (IrBlock block in method.Blocks) {
            for (int index = block.Statements.Count - 1; index >= 0; index--) {
                if (nodes.Remove(block.Statements[index].Node)) {
                    editor.Remove(block, index);
                }
            }
        }
        return editor.Rebind(method, "removed save pair");
    }

    /// <summary>The node instances the frame plan replaces when it prints: every descendant of its
    /// pointer nodes, which print as frame slots instead of memory accesses.</summary>
    private static IReadOnlySet<IVisitableAstNode> UnprintedNodes(FrameSlotPlan? framePlan) {
        HashSet<IVisitableAstNode> unprinted = new(ReferenceEqualityComparer.Instance);
        if (framePlan is null) {
            return unprinted;
        }
        foreach (SegmentedPointerNode pointer in framePlan.Pointers) {
            unprinted.Add(pointer);
            unprinted.UnionWith(IrAstChildren.Descendants(pointer));
        }
        return unprinted;
    }

    /// <summary>Prints an analyzed method as one C# method to <paramref name="writer"/>, timed into
    /// <paramref name="timer"/>.</summary>
    public List<MethodInstructionLine> Print(CSharpSourceWriter writer, AnalyzedMethod method, ProgramAnalysis analysis,
        GenerationStepTimer timer) {
        List<MethodInstructionLine>? instructionLines = null;
        timer.Measure("printing", () => {
            PrintHeader(writer, method.Prepared.Method, analysis);
            writer.OpenBlock(SignatureText(method.Prepared.Method, method.Signature,
                analysis.StackArguments.PlanOf(method.Prepared.Method.MethodName)));
            instructionLines = PrintBody(writer, method, analysis);
            PrintTail(writer, method.Prepared.Method, method.Signature, method.Prepared.FramePlan,
                analysis.StackArguments.PlanOf(method.Prepared.Method.MethodName));
        });
        return instructionLines ?? [];
    }

    /// <summary>The <c>public virtual</c> line that opens the method: typed signature, entry
    /// dispatch, or parameterless.</summary>
    private static string SignatureText(MethodPlan method, TypedSignature? signature,
        StackArguments.StackArgumentPlan? stackPlan) {
        if (signature is not null) {
            string parameterList = signature.ParameterList;
            if (stackPlan is { } plan) {
                string stackList = string.Join(", ", plan.Parameters
                    .Select(parameter => $"{parameter.Type} {parameter.Name}"));
                parameterList = parameterList.Length == 0
                    ? stackList : $"{parameterList}, {stackList}";
            }
            return $"public virtual {signature.ReturnType} {method.MethodName}({parameterList})";
        }
        if (method.NeedsEntryDispatch) {
            return $"public virtual Action {method.MethodName}(int loadOffset)";
        }
        return $"public virtual Action {method.MethodName}()";
    }

    /// <summary>The doc comments printed above the signature: conventions and segment values at
    /// each entry.</summary>
    private void PrintHeader(CSharpSourceWriter writer, MethodPlan method, ProgramAnalysis analysis) {
        PrintConventionSummary(writer, method, analysis.CallingConventions);
        foreach (string comment in EntryValueComments(method, analysis.SegmentSummaries)) {
            writer.Line(comment);
        }
    }

    /// <summary>The parameter-to-register assignments, declarations, entry dispatch and structured
    /// body inside the method's block, followed by the closing brace.</summary>
    private List<MethodInstructionLine> PrintBody(CSharpSourceWriter writer, AnalyzedMethod analyzed,
        ProgramAnalysis analysis) {
        PreparedMethod prepared = analyzed.Prepared;
        MethodPlan method = prepared.Method;
        IrMethod irMethod = prepared.IrMethod;
        Dictionary<IrBlock, string> labels = BuildLabels(irMethod, method);
        string LabelOf(IGotoTarget target) {
            if (target is IrBlock block) {
                return labels[block];
            }
            throw new InvalidOperationException(
                $"Method {method.MethodName}: goto target {target} is not an IR block.");
        }
        (CSharpStatementPrinter Printer, CSharpExpressionPrinter Expressions) Printers(
            CSharpSourceWriter target) {
            CSharpExpressionPrinter expressions = new(context.SegmentVariables,
                context.Program.Inputs.IoPorts, analyzed, analysis);
            return (new CSharpStatementPrinter(target, expressions, LabelOf, _printAsmComments,
                serviceCallNotifications, instructionProbes), expressions);
        }
        void PrintAfterCopyIns(CSharpSourceWriter target, CSharpStatementPrinter printer,
            CSharpExpressionPrinter expressions, bool printFrame) {
            if (analyzed.RegisterLocals is { } promoted) {
                foreach (LocalDeclarationNode declaration in promoted.Declarations) {
                    printer.Print(declaration);
                }
            }
            foreach (LocalDeclarationNode declaration in SaveRestorePairs.Declarations(prepared.SavedPairs)) {
                printer.Print(declaration);
            }
            foreach (VariableDeclarationNode variable in irMethod.MethodVariables) {
                printer.Print(variable);
            }
            if (prepared.Targets.EntryDispatcher) {
                printer.Print(new EntryDispatcherLabelNode());
            }
            if (printFrame && prepared.FramePlan is { } framePlan) {
                // The frame is declared after the entry dispatcher label, so a cyclic jump to an
                // entry re-creates it with that entry's SP.
                target.Line($"{framePlan.ClassName} {framePlan.VariableName} = new(Memory, "
                    + "State.SegmentRegisters, SP);");
            }
            printer.Print(prepared.EntryDispatch);
            if (!IsEmpty(prepared.EntryDispatch)) {
                target.Line();
            }
            if (branchProbes is not null) {
                // Only the body is probed: the entry dispatch above selects an entry, which is no
                // branch of the program.
                branchProbes.Method = method.MethodName;
                expressions.BranchProbes = branchProbes;
            }
            printer.Print(analyzed.Body);
            expressions.BranchProbes = null;
        }
        bool printFrame = false;
        if (analyzed.Signature is not null || prepared.FramePlan is not null) {
            // A copy-in line is needed only while something can still read the register's entry
            // value: a dry print on a scratch writer finds which reads the method makes. The
            // assignment sits before the entrydispatcher label so a cyclic jump to an entry does
            // not reassign stale arguments. The same dry print tells whether the body reads a
            // frame property at all: the frame variable is not declared when nothing reads it.
            CSharpSourceWriter scratch = new();
            (CSharpStatementPrinter dryPrinter, CSharpExpressionPrinter dryExpressions) = Printers(scratch);
            PrintAfterCopyIns(scratch, dryPrinter, dryExpressions, true);
            printFrame = dryExpressions.PrintedFrameUse;
            if (analyzed.Signature is { } signature) {
                foreach (TypedParameter parameter in TypedSignatures.CopyInParameters(irMethod,
                        analyzed.Ssa, signature, dryExpressions.PrintedParameterReads,
                        dryExpressions.PrintedMachineRegisters, prepared.FramePlan is not null,
                        analyzed.RegisterLocals?.EntryParameters
                            ?? (IReadOnlySet<TypedParameter>)new HashSet<TypedParameter>())) {
                    writer.Line($"{parameter.Register} = {parameter.Name};");
                }
            }
        }
        (CSharpStatementPrinter printer, CSharpExpressionPrinter expressions) = Printers(writer);
        PrintAfterCopyIns(writer, printer, expressions, printFrame);
        printer.FinishInstructions();
        writer.CloseBlock();
        return printer.InstructionLines;
    }

    /// <summary>What follows the method's closing brace: the <c>_Asm</c> wrapper of a typed method,
    /// the frame class, and the trailing blank line.</summary>
    private static void PrintTail(CSharpSourceWriter writer, MethodPlan method,
        TypedSignature? signature, FrameSlotPlan? framePlan,
        StackArguments.StackArgumentPlan? stackPlan) {
        if (signature is not null) {
            PrintAsmWrapper(writer, method, signature, stackPlan);
        }
        if (framePlan is not null) {
            writer.Line();
            PrintFrameClass(writer, framePlan);
        }
        writer.Line();
    }

    /// <summary>Whether <paramref name="statement"/> is a call that provably returns without
    /// changing a byte of <paramref name="mask"/>: a resolved call site with no redirected-return
    /// continuation whose every target returns keeping the bytes.</summary>
    private bool CallPreserves(IrCallingConventions conventions, string methodName,
        IrStatement statement, CpuValues mask) {
        if (statement.Origin is not CfgInstruction { IsCall: true } instruction
            || context.ResolveCallContinuation(instruction).RedirectedContinuationEdges.Count != 0) {
            return false;
        }
        return conventions.CallPreserves(methodName, statement, mask);
    }

    /// <summary>Every local name a register local may not take in <paramref name="irMethod"/>: the
    /// typed signature's parameters, the stack-argument plan's parameters, the frame variable, the
    /// method variables and every temporary or declared name appearing in the method.</summary>
    internal static HashSet<string> ReservedLocalNames(IrMethod irMethod, TypedSignature? signature,
        FrameSlotPlan? framePlan, StackArguments.StackArgumentPlan? stackPlan) {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (VariableDeclarationNode variable in irMethod.MethodVariables) {
            names.Add(variable.VariableName);
        }
        foreach (IrBlock block in irMethod.Blocks) {
            foreach (IVisitableAstNode node in block.Statements
                    .SelectMany(statement => IrAstChildren.Descendants(statement.Node))
                    .Concat(IrAstChildren.TerminatorNodes(block.Terminator))) {
                switch (node) {
                    case VariableDeclarationNode declaration:
                        names.Add(declaration.VariableName);
                        break;
                    case VariableReferenceNode reference:
                        names.Add(reference.VariableName);
                        break;
                    case LocalDeclarationNode local:
                        names.Add(local.VariableName);
                        break;
                }
            }
        }
        if (signature is not null) {
            foreach (TypedParameter parameter in signature.Parameters) {
                names.Add(parameter.Name);
                names.Add(parameter.Register.ToLowerInvariant());
            }
        }
        if (stackPlan is not null) {
            foreach (StackArguments.StackParameter parameter in stackPlan.Parameters) {
                names.Add(parameter.Name);
            }
        }
        if (framePlan is not null) {
            names.Add(framePlan.VariableName);
        }
        return names;
    }

    /// <summary>One doc comment line per partition entry of <paramref name="method"/> whose
    /// segment summary proves a value or an equality at it, like
    /// <c>/// Segment values at entry, from every call site: DS = 0x2000, ES = DS.</c>.</summary>
    private IEnumerable<string> EntryValueComments(MethodPlan method,
        IrSegmentSummaries summaries) {
        foreach (CfgCodePartitionEntry entry in context.GetEntries(method.Partition)) {
            List<string> parts = [];
            HashSet<IrSsaValue> knownRegisters = [];
            foreach (IrSsaValue register in IrSegmentSummaries.SegmentRegisters
                    .Where(register => summaries.EntryValue(entry, register)
                        is SegmentValue.Known)) {
                SegmentValue.Known known =
                    (SegmentValue.Known)summaries.EntryValue(entry, register);
                parts.Add($"{RegisterName(register)} = 0x{known.Value:X4}");
                knownRegisters.Add(register);
            }
            foreach (IReadOnlySet<IrSsaValue> equality in summaries.EqualityClasses(entry)) {
                IrSsaValue first = IrSegmentSummaries.SegmentRegisters.First(equality.Contains);
                foreach (IrSsaValue member in IrSegmentSummaries.SegmentRegisters
                             .Where(equality.Contains).Skip(1)
                             .Where(member => !knownRegisters.Contains(member))) {
                    parts.Add($"{RegisterName(member)} = {RegisterName(first)}");
                }
            }
            if (parts.Count > 0) {
                yield return $"/// Segment values at entry, from every call site: {string.Join(", ", parts)}.";
            }
            if (summaries.EntryValue(entry, IrSsaValue.Direction) is SegmentValue.Known direction) {
                yield return $"/// Direction flag at entry, from every call site: {(direction.Value != 0 ? "set" : "clear")}.";
            }
        }
    }

    private static string RegisterName(IrSsaValue value) => value.ToString().ToUpperInvariant();

    /// <summary>Writes the <c>Action</c> entry wrapper of a typed method right after it: it calls
    /// the typed method with the register arguments, stores the outputs back and returns
    /// <c>Returned</c>. Every delegate reference and partition return uses this name.</summary>
    private static void PrintAsmWrapper(CSharpSourceWriter writer, MethodPlan method,
        TypedSignature signature, StackArguments.StackArgumentPlan? stackPlan) {
        writer.Line();
        writer.OpenBlock($"public virtual Action {method.MethodName}_Asm()");
        string argumentList = signature.ArgumentList;
        if (stackPlan is { } plan) {
            string stackList = string.Join(", ", plan.Parameters
                .Select(parameter => parameter.WrapperRead));
            argumentList = argumentList.Length == 0
                ? stackList : $"{argumentList}, {stackList}";
        }
        string invocation = $"{method.MethodName}({argumentList});";
        writer.Line(signature.Outputs.Count switch {
            0 => invocation,
            1 => $"{signature.Outputs[0].Register} = {invocation}",
            _ => $"({string.Join(", ", signature.Outputs.Select(output => output.Register))}) = {invocation}"
        });
        writer.Line("return Returned;");
        writer.CloseBlock();
    }

    /// <summary>Writes the frame struct of <paramref name="plan"/> after its method: one property
    /// per slot, forwarding to the <see cref="GeneratedStackFrame"/> accessors at its entry offset.
    /// A struct so a generated method allocates nothing for its frame.</summary>
    private static void PrintFrameClass(CSharpSourceWriter writer, FrameSlotPlan plan) {
        writer.OpenBlock($"public readonly struct {plan.ClassName}(IMemory memory, "
            + "SegmentRegisters segmentRegisters, ushort entrySp)");
        writer.Line("private readonly GeneratedStackFrame _slots = new(memory, segmentRegisters, entrySp);");
        foreach (FrameSlotPlan.Property property in plan.Properties) {
            (string accessor, string type, string widthName) = property.Width switch {
                1 => ("Byte", "byte", "Byte"),
                4 => ("Dword", "uint", "Double word"),
                _ => ("Word", "ushort", "Word")
            };
            string offset = OffsetLiteral(property.EntryOffset);
            writer.Line();
            writer.Line(PropertyDoc(property.EntryOffset, widthName));
            writer.Line($"public {type} {property.Name} {{ get => _slots.Get{accessor}({offset}); "
                + $"set => _slots.Set{accessor}({offset}, value); }}");
        }
        writer.CloseBlock();
    }

    private static string PropertyDoc(int entryOffset, string widthName) {
        if (entryOffset < 0) {
            return $"/// <summary>{widthName} at SS:[entry SP - 0x{-entryOffset:X4}].</summary>";
        }
        return $"/// <summary>{widthName} at SS:[entry SP + 0x{entryOffset:X4}].</summary>";
    }

    private static string OffsetLiteral(int entryOffset) =>
        entryOffset < 0 ? $"-0x{-entryOffset:X4}" : $"0x{entryOffset:X4}";

    /// <summary>The doc comment carrying the entry's register inputs, outputs and changes: one
    /// <c>&lt;summary&gt;</c> line for a single-entry method, one line per entry for a multi-entry
    /// method.</summary>
    private void PrintConventionSummary(CSharpSourceWriter writer, MethodPlan method,
        IrCallingConventions conventions) {
        if (method.Entries.Count == 1) {
            writer.Line(ConventionSummary(conventions, method.Entries[0]));
            return;
        }
        writer.Line("/// <summary>");
        foreach (CfgCodePartitionEntry entry in method.Entries) {
            writer.Line(EntryConventionSummary(conventions, entry));
        }
        writer.Line("/// </summary>");
    }

    private static string ConventionSummary(IrCallingConventions conventions,
        CfgCodePartitionEntry entry) {
        string inputs = IrCallingConventions.Describe(conventions.EffectOf(entry).Reads);
        if (!conventions.Returns(entry)) {
            return $"/// <summary>Inputs: {inputs}. Does not return.</summary>";
        }
        return $"/// <summary>Inputs: {inputs}. "
            + $"Outputs: {IrCallingConventions.Describe(conventions.OutputsOf(entry))}. "
            + $"Changes: {IrCallingConventions.Describe(conventions.EffectOf(entry).Writes)}.</summary>";
    }

    private static string EntryConventionSummary(IrCallingConventions conventions,
        CfgCodePartitionEntry entry) {
        string inputs = IrCallingConventions.Describe(conventions.EffectOf(entry).Reads);
        if (!conventions.Returns(entry)) {
            return $"/// Entry {entry.Address}: inputs {inputs}; does not return.";
        }
        return $"/// Entry {entry.Address}: inputs {inputs}; outputs "
            + $"{IrCallingConventions.Describe(conventions.OutputsOf(entry))}; changes "
            + $"{IrCallingConventions.Describe(conventions.EffectOf(entry).Writes)}.";
    }

    private MethodEmission BuildEmission(IrMethod irMethod, IrFullPipelineResult pipeline,
        GotoCensus gotos, BlockNode body, int liftedBlocks, int liftedStatements,
        ConstantMemoryAccessTable constantMemoryAccesses, FrameSlotPlan? framePlan) {
        if (!collectCensuses) {
            return new MethodEmission(new MethodCensus(gotos,
                new WebCensus(), liftedBlocks, liftedStatements), constantMemoryAccesses);
        }
        IrSsa ssa = pipeline.Ssa;
        HashSet<ICfgNode> midBlockEntryNodes = irMethod.Entries
            .Where(entry => !entry.Node.Equals(entry.Block.EntryOrigin))
            .Select(entry => entry.Node).ToHashSet();
        WebCensus webCensus = IrWebCensusClassifier.Classify(ssa, pipeline.Webs!, midBlockEntryNodes);
        return new MethodEmission(new MethodCensus(gotos, webCensus,
            liftedBlocks, liftedStatements), constantMemoryAccesses);
    }

    /// <summary>
    /// Wraps the maximal run of consecutive fault-capable statements of each lowered boundary in a
    /// <see cref="CpuFaultTryCatchNode"/>, like <see cref="CpuFaultWrapper"/> does per instruction. A run
    /// never spans two lowered blocks. A fault-capable declaration is split: a bare
    /// <see cref="LocalDeclarationNode"/> prints before the run's <c>try</c> and the assignment stays
    /// inside, so a variable declared in one block stays in scope for a sibling block that reads it.
    /// </summary>
    private void WrapFaultRuns(List<LoweredBlock<IrBlock>> loweredBlocks, MethodPlan method) {
        for (int i = 0; i < loweredBlocks.Count; i++) {
            List<IVisitableAstNode> statements = [];
            foreach (IVisitableAstNode node in loweredBlocks[i].Body.Statements) {
                if (node is InstructionBoundaryNode boundary) {
                    statements.Add(boundary with { Body = WrapBoundary(boundary, method) });
                } else {
                    statements.Add(node);
                }
            }
            loweredBlocks[i] = loweredBlocks[i] with { Body = Sequence(statements) };
        }
    }

    private BlockNode WrapBoundary(InstructionBoundaryNode boundary, MethodPlan method) {
        List<IVisitableAstNode> statements = [];
        List<IVisitableAstNode> run = [];
        void FlushRun() {
            if (run.Count == 0) {
                return;
            }
            statements.Add(cpuFaultWrapper.Wrap((CfgInstruction)boundary.Node, Sequence(run), method));
            run = [];
        }
        foreach (IVisitableAstNode statement in boundary.Body.Statements) {
            if (!IrStatement.MayFault(statement, boundary.Node)) {
                FlushRun();
                statements.Add(statement);
                continue;
            }
            if (statement is VariableDeclarationNode declaration) {
                statements.Add(new LocalDeclarationNode(declaration.DataType,
                    declaration.VariableName, null));
                run.Add(new BinaryOperationNode(declaration.DataType,
                    new VariableReferenceNode(declaration.DataType, declaration.VariableName),
                    BinaryOperation.ASSIGN, declaration.Initializer));
            } else {
                run.Add(statement);
            }
        }
        FlushRun();
        return Sequence(statements);
    }

    /// <summary>
    /// The label of every block: the method-plan label of its entry node when the block starts an
    /// instruction at a CFG block entry or method entry, otherwise <c>L_&lt;offset&gt;_&lt;n&gt;</c> with
    /// <c>n</c> the block's position among the blocks of its instruction.
    /// </summary>
    private static Dictionary<IrBlock, string> BuildLabels(IrMethod irMethod, MethodPlan method) {
        HashSet<ICfgNode> planLabelled = method.Blocks.Select(block => block.Entry)
            .Concat(method.Entries.Select(entry => entry.Node)).ToHashSet();
        HashSet<string> taken = planLabelled.Select(method.GetLabel).ToHashSet();
        Dictionary<ICfgNode, int> positionByOrigin = [];
        Dictionary<IrBlock, string> labels = [];
        foreach (IrBlock block in irMethod.Blocks) {
            ICfgNode origin = block.EntryOrigin;
            positionByOrigin.TryGetValue(origin, out int position);
            positionByOrigin[origin] = position + 1;
            if (block.StartsInstruction && planLabelled.Contains(origin)) {
                labels[block] = method.GetLabel(origin);
                continue;
            }
            labels[block] = UniqueLabel($"L_{origin.Address.Offset:X4}_{position}", taken);
        }
        return labels;
    }

    /// <summary>
    /// The first free variant of <paramref name="label"/>: itself when free, else
    /// <c>label_ir</c>, <c>label_ir2</c>, <c>label_ir3</c> and so on. The result is added to
    /// <paramref name="taken"/>.
    /// </summary>
    internal static string UniqueLabel(string label, HashSet<string> taken) {
        if (taken.Add(label)) {
            return label;
        }
        string candidate = $"{label}_ir";
        for (int suffix = 2; !taken.Add(candidate); suffix++) {
            candidate = $"{label}_ir{suffix}";
        }
        return candidate;
    }
}
