namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Visitor;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model.Plan;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Naming;
using Spice86.Core.Emulator.ReverseEngineer.ControlFlowGraph.Analysis;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Core.Emulator.ReverseEngineer.Graph;

using System.Diagnostics.CodeAnalysis;
using System.Linq;

using SelectorNode = Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction.SelfModifying.SelectorNode;

/// <summary>
/// Converts the analyzed CFG into the ordered list of "what to write": which segment fields to declare,
/// which signature fields to declare, which overrides to register, and which methods to emit (with their
/// node order and labels). The plan is pure data — emitters read it top to bottom without re-analyzing the
/// graph.
/// </summary>
internal static class GenerationPlanBuilder {
    public static GenerationPlan Build(CfgGeneratorContext context) {
        List<MethodPlan> methods = context.Program.Partitions
            .OrderBy(partition => partition.Id)
            .Select(partition => BuildMethodPlan(context, partition))
            .ToList();
        return new GenerationPlan {
            SegmentFields = BuildSegmentFields(context),
            SignatureFields = context.SignatureFields,
            OverrideRegistrations = BuildOverrideRegistrations(context, methods),
            Methods = methods
        };
    }

    private static List<SegmentFieldPlan> BuildSegmentFields(CfgGeneratorContext context) {
        List<SegmentFieldPlan> fields = SegmentFieldPlan
            .BuildAll(context.SegmentVariables.Keys, context.Program.Inputs.ProgramImages)
            .ToList();
        // GeneratorAnalysis guarantees one variable per distinct segment; fail if two distinct segments ever
        // collide on the same generated field name.
        Dictionary<string, ushort> segmentByFieldName = new();
        foreach (SegmentFieldPlan field in fields) {
            if (segmentByFieldName.TryGetValue(field.FieldName, out ushort existingSegment) && existingSegment != field.Segment) {
                throw new NotSupportedException(
                    $"Generated segment variable {field.FieldName} maps to conflicting observed segments 0x{existingSegment:X4} and 0x{field.Segment:X4}.");
            }
            segmentByFieldName[field.FieldName] = field.Segment;
        }
        return fields;
    }

    private static List<OverrideRegistration> BuildOverrideRegistrations(CfgGeneratorContext context, IReadOnlyList<MethodPlan> methods) {
        List<OverrideRegistration> registrations = [];
        foreach (MethodPlan method in methods) {
            foreach (CfgCodePartitionEntry entry in method.Entries) {
                int loadOffset = context.GetEntryLoadOffset(method.Partition, entry.Node);
                registrations.Add(new OverrideRegistration(
                    entry.Address,
                    context.GetSegmentVariable(entry.Address.Segment),
                    entry.Address.Offset,
                    method.MethodName,
                    loadOffset,
                    context.GetPartitionBaseName(method.Partition),
                    method.Entries.Count == 1));
            }
        }
        return DeduplicateByAddress(methods, registrations);
    }

    /// <summary>
    /// Collapses override registrations that resolve to the same <c>DefineFunctionWithoutInterpreterFallback</c> address. The override
    /// catalogue is keyed by segmented address, so only one override can be installed per address; emitting a
    /// second <c>DefineFunctionWithoutInterpreterFallback</c> at the same address throws at runtime.
    /// <para>
    /// Self-modifying code is the source of these collisions: a selector node and its instruction variants
    /// live at one address but become distinct partitions, and several can carry a primary (loadOffset 0)
    /// entry at that address. The surviving registration is the one whose partition entry is the selector
    /// node, because when emulated code calls that address the selector inspects the current memory signature
    /// and dispatches to the correct variant (failing as untested on an unobserved signature). The variant
    /// partitions remain reachable through the generated call/jump method references, so they do not need
    /// their own address registration. When no selector entry exists, the lowest partition id wins so output
    /// stays deterministic.
    /// </para>
    /// </summary>
    private static List<OverrideRegistration> DeduplicateByAddress(IReadOnlyList<MethodPlan> methods, List<OverrideRegistration> registrations) {
        Dictionary<string, int> partitionIdByMethodName = methods.ToDictionary(
            method => method.MethodName,
            method => method.Partition.Id);
        HashSet<string> selectorMethodNames = methods
            .Where(method => method.PrimaryEntry.Node is SelectorNode)
            .Select(method => method.MethodName)
            .ToHashSet();

        return registrations
            .GroupBy(registration => (registration.SegmentVariable, registration.Offset))
            .Select(group => group
                .OrderByDescending(registration => selectorMethodNames.Contains(registration.MethodName))
                .ThenBy(registration => partitionIdByMethodName[registration.MethodName])
                .First())
            .ToList();
    }

    private static MethodPlan BuildMethodPlan(CfgGeneratorContext context, CfgCodePartition partition) {
        BlockGraph<CfgBlock> blockGraph = CfgBlockGraphs.FromPartition(partition, context.GetEntries(partition)[0].Node);
        // Entry blocks first: a block reached only from a secondary entry is laid out after that entry.
        DepthFirstOrdering<CfgBlock> traversal = new(
            [.. blockGraph.EntryBlocks, .. blockGraph.Blocks],
            block => LayoutSuccessors(block, blockGraph));

        if (traversal.PostOrder.Count != blockGraph.Blocks.Count) {
            throw new InvalidOperationException(
                $"Block traversal of {context.GetMethodName(partition)} visited {traversal.PostOrder.Count} of {blockGraph.Blocks.Count} blocks.");
        }

        // Blocks that emit CheckExternalEvents at their entry: method entry blocks and loop back-edge targets.
        HashSet<CfgBlock> checkedBlocks = blockGraph.EntryBlocks.ToHashSet();
        checkedBlocks.UnionWith(traversal.RetreatingEdges.Select(edge => edge.Target));

        List<CfgBlock> blocks = traversal.ReversePostOrder.ToList();
        List<ICfgNode> nodes = blocks.SelectMany(block => block.Instructions).ToList();

        // A partition entry can sit in the middle of a block (no edge leads to it, so the block is never
        // split): it still needs a label for the entry dispatch goto.
        HashSet<ICfgNode> entryNodes = context.GetEntries(partition).Select(entry => entry.Node).ToHashSet();
        foreach (ICfgNode entryNode in entryNodes) {
            if (!nodes.Contains(entryNode)) {
                throw new InvalidOperationException(
                    $"Entry {entryNode.Address} (id {entryNode.Id}) of {context.GetMethodName(partition)} is not a node of the method.");
            }
        }

        Dictionary<ICfgNode, string> labelByNode = DisambiguatedNames.Build(
            blocks.Select(block => block.Entry).Concat(entryNodes).Distinct(),
            node => $"L_{node.Address.Offset:X4}",
            node => node.Id.ToString());

        Dictionary<CfgInstruction, string> localSuffixByInstruction = DisambiguatedNames.Build(
            nodes.OfType<CfgInstruction>(),
            instruction => $"{instruction.Address.Offset:X4}",
            instruction => instruction.Id.ToString());

        // sti, mov ss, pop ss and lss start the interrupt shadow: interrupts are recognized only after the next
        // instruction. A check that would run right after a shadow-starting instruction moves after the
        // next instruction that starts no shadow and runs to completion. Two checks can be pending there:
        // the after-check of an sti, and the entry check of a checked block the instruction falls through
        // to. A check whose next instruction is a transfer, or a block entry check whose first instruction
        // is a hlt or starts a shadow, stays in place: the remaining timing difference.
        HashSet<CfgBlock> shadowMovedBlocks = [];
        HashSet<ICfgNode> shadowDeferredEnablers = [];
        HashSet<ICfgNode> shadowCheckTargets = [];
        foreach (CfgBlock block in blocks) {
            CfgBlock? fallthrough = blockGraph.GetFallthroughSuccessor(block);
            if (fallthrough is not null && checkedBlocks.Contains(fallthrough) && StartsShadow(block.Terminator)
                && fallthrough.Instructions.Count > 0
                && IsOrdinaryInstruction(fallthrough.Entry) && !StartsShadow(fallthrough.Entry)) {
                shadowMovedBlocks.Add(fallthrough);
                shadowCheckTargets.Add(fallthrough.Entry);
            }
            foreach (ICfgNode node in block.Instructions) {
                if (node is not CfgInstruction instruction
                    || !InterruptEnableDetectorVisitor.EnablesInterrupts(instruction.ExecutionAst)
                    || !StartsShadow(node)
                    || FallthroughBlockChecks(node, block, blockGraph, checkedBlocks)
                    || !ShadowCheckMoves(node, block, blockGraph, checkedBlocks, out ICfgNode? target)) {
                    continue;
                }
                shadowDeferredEnablers.Add(node);
                if (target is not null) {
                    shadowCheckTargets.Add(target);
                }
            }
        }

        List<NodeEmissionPlan> nodeEmissionPlans = [];
        foreach (CfgBlock block in blocks) {
            // First instruction of each block is the entry: it gets the label.
            bool isBlockEntry = true;
            foreach (ICfgNode node in block.Instructions) {
                bool emitsExternalEventCheck = isBlockEntry && checkedBlocks.Contains(block)
                    && !shadowMovedBlocks.Contains(block);
                bool emitsExternalEventCheckAfter =
                    (node is CfgInstruction instruction
                        && InterruptEnableDetectorVisitor.EnablesInterrupts(instruction.ExecutionAst)
                        && !FallthroughBlockChecks(node, block, blockGraph, checkedBlocks)
                        && !shadowDeferredEnablers.Contains(node))
                    || shadowCheckTargets.Contains(node);
                nodeEmissionPlans.Add(new NodeEmissionPlan(node, block, isBlockEntry, emitsExternalEventCheck, emitsExternalEventCheckAfter));
                isBlockEntry = false;
            }
        }

        return new MethodPlan(partition, context.GetMethodName(partition), context.GetEntries(partition), blocks,
            nodes, nodeEmissionPlans, traversal, labelByNode, localSuffixByInstruction);
    }

    /// <summary>
    /// Returns successors for layout: non-fallthrough successors in descending address order, then the fallthrough successor last.
    /// </summary>
    private static IEnumerable<CfgBlock> LayoutSuccessors(CfgBlock block, BlockGraph<CfgBlock> graph) {
        CfgBlock? fallthrough = graph.GetFallthroughSuccessor(block);
        foreach (CfgBlock successor in graph.GetSuccessors(block)
            .Where(successor => successor != fallthrough)
            .OrderByDescending(successor => successor.Entry.Address.Linear)
            .ThenByDescending(successor => successor.Id)) {
            yield return successor;
        }
        if (fallthrough != null) {
            yield return fallthrough;
        }
    }

    /// <summary>
    /// Whether an <c>sti</c> gives up its own event check because of its interrupt shadow. The walk goes
    /// through the next instructions while they start a shadow of their own (mov ss, pop ss, lss): the check lands
    /// after the first one that does not (<paramref name="target"/>), or drops (null target) when the walk
    /// reaches a checked block, whose own check covers it, or a hlt whose wait loop checks events. False
    /// when the walk meets an instruction that does not run to completion, or has no next instruction.
    /// </summary>
    private static bool ShadowCheckMoves(ICfgNode sti, CfgBlock block, BlockGraph<CfgBlock> graph,
        HashSet<CfgBlock> checkedBlocks, out ICfgNode? target) {
        target = null;
        ICfgNode current = sti;
        CfgBlock currentBlock = block;
        while (TryGetNextInstruction(current, currentBlock, graph, out ICfgNode? next, out CfgBlock? nextBlock)) {
            if (nextBlock != currentBlock && checkedBlocks.Contains(nextBlock)) {
                return true;
            }
            if (IsHaltInstruction(next)) {
                return true;
            }
            if (!IsOrdinaryInstruction(next)) {
                return false;
            }
            if (!StartsShadow(next)) {
                target = next;
                return true;
            }
            current = next;
            currentBlock = nextBlock;
        }
        return false;
    }

    private static bool StartsShadow(ICfgNode node) =>
        node is CfgInstruction instruction && InterruptShadowDetectorVisitor.StartsInterruptShadow(instruction.ExecutionAst);

    /// <summary>
    /// The instruction that runs after <paramref name="node"/> when it falls through: the next one in its
    /// block, or the first one of the block's fallthrough block.
    /// </summary>
    private static bool TryGetNextInstruction(ICfgNode node, CfgBlock block, BlockGraph<CfgBlock> graph,
        [NotNullWhen(true)] out ICfgNode? next, [NotNullWhen(true)] out CfgBlock? nextBlock) {
        for (int index = 0; index < block.Instructions.Count; index++) {
            if (!block.Instructions[index].Equals(node)) {
                continue;
            }
            if (index + 1 < block.Instructions.Count) {
                next = block.Instructions[index + 1];
                nextBlock = block;
                return true;
            }
            CfgBlock? fallthrough = graph.GetFallthroughSuccessor(block);
            if (fallthrough is not null && fallthrough.Instructions.Count > 0) {
                next = fallthrough.Instructions[0];
                nextBlock = fallthrough;
                return true;
            }
            break;
        }
        next = null;
        nextBlock = null;
        return false;
    }

    /// <summary>
    /// Whether the node is an instruction that runs to completion: no call, no return, no jump
    /// (<see cref="InstructionKind.None"/>) and no halt or transfer inside its execution AST.
    /// </summary>
    private static bool IsOrdinaryInstruction(ICfgNode node) {
        return node is CfgInstruction { Kind: InstructionKind.None } instruction
            && !CallReturnHaltDetectorVisitor.ContainsCallReturnOrHalt(instruction.ExecutionAst);
    }

    /// <summary>
    /// Whether the node is a <c>hlt</c>: an ordinary-kind instruction whose execution AST halts.
    /// </summary>
    private static bool IsHaltInstruction(ICfgNode node) {
        return node is CfgInstruction { Kind: InstructionKind.None } instruction
            && CallReturnHaltDetectorVisitor.ContainsHlt(instruction.ExecutionAst);
    }

    private static bool FallthroughBlockChecks(ICfgNode node, CfgBlock block, BlockGraph<CfgBlock> graph, HashSet<CfgBlock> checkedBlocks) {
        if (!node.Equals(block.Terminator)) {
            return false;
        }
        CfgBlock? fallthrough = graph.GetFallthroughSuccessor(block);
        return fallthrough != null && checkedBlocks.Contains(fallthrough);
    }
}
