namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction.ControlFlow;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ast;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model.Plan;
using Spice86.Core.Emulator.ReverseEngineer.Contracts;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

/// <summary>
/// Finds the registers and flags that can differ from the original's when a call of a method has returned,
/// for the manifest. The passes drop a register write only when nothing reads it, and the effects of a return
/// say what is read after it. So the unreliable values of a return are those the lifted code of the method or
/// of anything it runs can write, minus those the return reads.
/// </summary>
internal sealed class IrExitReliability {
    private const CpuValues Flags = CpuValues.StatusFlags | CpuValues.Direction;

    private readonly CfgGeneratorContext _context;
    private readonly Dictionary<string, MethodState> _states;

    /// <summary>Solves the program. <paramref name="methods"/> are the final prepared methods with their
    /// control transfers.</summary>
    public IrExitReliability(CfgGeneratorContext context,
        IReadOnlyList<(PreparedMethod Method, IReadOnlyList<ControlTransferManifest> Transfers)> methods) {
        _context = context;
        _states = methods.ToDictionary(method => method.Method.Method.MethodName,
            method => new MethodState(method.Method, method.Transfers));
        List<MethodState> interruptHandlers = [.. context.Program.Partitions
            .Where(partition => partition.Entries.Any(entry =>
                entry.Kind == CfgCodePartitionEntryKind.ExecutionContextEntry
                && entry.Address != context.Program.Inputs.ProgramEntryPoint))
            .Select(partition => _states[context.GetMethodName(partition)])];
        foreach (MethodState state in _states.Values) {
            AddCallees(state, interruptHandlers);
        }
        Solve();
    }

    /// <summary>The exits of <paramref name="methodName"/> with their unreliable values, by address.</summary>
    public IReadOnlyList<MethodExitManifest> Of(string methodName) {
        MethodState state = _states[methodName];
        SortedDictionary<SegmentedAddress, CpuValues> exits = [];
        foreach ((SegmentedAddress address, CpuValues reads) in state.Returns) {
            exits[address] = exits.GetValueOrDefault(address) | (state.MayDiffer & ~reads);
        }
        foreach (ControlTransferManifest transfer in state.Continuations) {
            SegmentedAddress address = new(transfer.Segment, transfer.Offset);
            exits[address] = exits.GetValueOrDefault(address) | AfterTransfer(state, transfer);
        }
        return [.. exits.Select(exit => new MethodExitManifest(exit.Key.Segment, exit.Key.Offset,
            [.. CpuValueParameters.Decompose(exit.Value & IrCallingConventions.Reportable)
                .Select(parameter => parameter.Register)]))];
    }

    /// <summary>The values the statements of <paramref name="lifted"/> can write before any pass drops one.
    /// A call of a generated method is left out: <see cref="AddCallees"/> follows it.</summary>
    public static CpuValues WritesOf(IrMethod lifted) {
        CpuValues writes = CpuValues.None;
        foreach (IrBlock block in lifted.Blocks) {
            foreach (IrStatement statement in block.Statements) {
                if (statement.Node is CheckExternalEventsNode || !IsFollowedCall(statement.Origin)
                    || ServiceContractEffects.DescribesSite(statement.Node)) {
                    writes |= statement.Effects.MayWrite;
                }
            }
            if (block.HasTerminator && !IsFollowedCall(block.Terminator.Origin)) {
                writes |= block.Terminator.Effects.MayWrite;
            }
        }
        return writes;
    }

    private static bool IsFollowedCall(ICfgNode node) =>
        node is CfgInstruction { IsCall: true } call
            && HardwareInterruptEffectBuilder.TransferTargets(call).Any();

    private void AddCallees(MethodState state, List<MethodState> interruptHandlers) {
        foreach (CfgInstruction call in state.Method.Method.Nodes.OfType<CfgInstruction>()
                .Where(IsFollowedCall)) {
            foreach (ICfgNode target in HardwareInterruptEffectBuilder.TransferTargets(call)) {
                state.Callees.Add(_states[_context.GetMethodName(_context.GetPartition(target))]);
            }
        }
        if (state.Method.IrMethod.Blocks.SelectMany(block => block.Statements)
            .Any(statement => statement.Effects.DeliversInterrupts)) {
            state.Callees.UnionWith(interruptHandlers);
        }
    }

    /// <summary>Grows every <see cref="MethodState.MayDiffer"/> until it holds what its callees leave
    /// different.</summary>
    private void Solve() {
        bool changed;
        do {
            changed = false;
            foreach (MethodState state in _states.Values) {
                CpuValues mayDiffer = state.Callees.Aggregate(state.MayDiffer,
                    (values, callee) => values | AfterCall(callee));
                changed |= mayDiffer != state.MayDiffer;
                state.MayDiffer = mayDiffer;
            }
        } while (changed);
    }

    /// <summary>What a call of <paramref name="callee"/> can leave different.</summary>
    private CpuValues AfterCall(MethodState callee) {
        IReadOnlyList<MethodState> reached = callee.ReachedByTransfers ??=
            Reachable(callee, method => method.Transfers);
        if (reached.Any(method => method.ReturnsElsewhere)) {
            // The code at the address it returns to runs before the caller goes on.
            return reached.Aggregate(CpuValues.None, (values, method) => values | method.MayDiffer);
        }
        return callee.Returns.Aggregate(CpuValues.None,
                (values, exit) => values | (callee.MayDiffer & ~exit.Reads))
            | callee.Continuations.Aggregate(CpuValues.None,
                (values, transfer) => values | AfterTransfer(callee, transfer));
    }

    /// <summary>What can differ when the activation that left <paramref name="state"/> by
    /// <paramref name="transfer"/> returns: anything the methods it runs through can leave different, minus
    /// what every return it can end with reads.</summary>
    private CpuValues AfterTransfer(MethodState state, ControlTransferManifest transfer) {
        if (transfer.TargetMethod is not { } target) {
            return CpuValues.None;
        }
        MethodState next = _states[target];
        IReadOnlyList<MethodState> reached = next.ReachedByContinuations ??=
            Reachable(next, method => method.Continuations);
        CpuValues mayDiffer = reached.Aggregate(state.MayDiffer, (values, method) => values | method.MayDiffer);
        List<CpuValues> reads = [.. reached.SelectMany(method => method.Returns).Select(exit => exit.Reads)];
        return reads.Count == 0
            ? mayDiffer
            : mayDiffer & ~reads.Aggregate(CpuValues.All, (common, values) => common & values);
    }

    private List<MethodState> Reachable(MethodState start,
        Func<MethodState, IEnumerable<ControlTransferManifest>> transfersOf) {
        List<MethodState> reached = [start];
        HashSet<MethodState> seen = [start];
        for (int i = 0; i < reached.Count; i++) {
            foreach (string target in transfersOf(reached[i]).Select(transfer => transfer.TargetMethod)
                    .OfType<string>()) {
                if (seen.Add(_states[target])) {
                    reached.Add(_states[target]);
                }
            }
        }
        return reached;
    }

    private sealed class MethodState {
        public MethodState(PreparedMethod method, IReadOnlyList<ControlTransferManifest> transfers) {
            Method = method;
            Transfers = transfers;
            Continuations = [.. transfers.Where(transfer => transfer.Kind != ControlTransferKind.ReturnElsewhere)];
            Returns = [.. method.IrMethod.Blocks
                .Select(block => block.Terminator)
                .OfType<IrExit>()
                .Where(exit => exit.Transfer is InterruptReturnNode
                    or ReturnNode { Value: ProcedureReturnHelperNode })
                .Select(exit => (exit.Origin.Address, exit.Transfer is InterruptReturnNode
                    // An iret loads the flags from the stack, whatever they were.
                    ? exit.Effects.Reads | Flags
                    : exit.Effects.Reads))];
            MayDiffer = method.LiftedWrites;
        }

        public PreparedMethod Method { get; }

        public IReadOnlyList<ControlTransferManifest> Transfers { get; }

        /// <summary>The transfers after which another method runs in the same activation.</summary>
        public IReadOnlyList<ControlTransferManifest> Continuations { get; }

        /// <summary>The returns of the method and the values read after each.</summary>
        public IReadOnlyList<(SegmentedAddress Address, CpuValues Reads)> Returns { get; }

        public bool ReturnsElsewhere => Transfers.Count != Continuations.Count;

        public HashSet<MethodState> Callees { get; } = [];

        /// <summary>The method and every method its transfers lead to, once computed.</summary>
        public IReadOnlyList<MethodState>? ReachedByTransfers { get; set; }

        /// <summary>The same over <see cref="Continuations"/> only.</summary>
        public IReadOnlyList<MethodState>? ReachedByContinuations { get; set; }

        /// <summary>The values that can differ from the original's somewhere in the method.</summary>
        public CpuValues MayDiffer { get; set; }
    }
}
