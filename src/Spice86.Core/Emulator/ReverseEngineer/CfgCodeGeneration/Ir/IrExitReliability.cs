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
using Spice86.Core.Emulator.ReverseEngineer.Graph;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

/// <summary>
/// Finds the registers and flags that can differ from the original's when a call of a method has returned,
/// for the manifest. The passes drop a register write only when nothing reads it, and the effects of a return
/// say what is read after it. So the unreliable values of a return are those the lifted code of the method or
/// of anything it runs can write, minus those the return reads.
/// <para>A value that a typed method or a typed service call returns stays unreliable for the caller: it is
/// handed over as a C# value, and the caller may never store it in the register.</para>
/// </summary>
internal sealed class IrExitReliability {
    private const CpuValues Flags = CpuValues.StatusFlags | CpuValues.Direction;

    private readonly CfgGeneratorContext _context;
    private readonly Dictionary<string, MethodState> _states;
    private readonly List<MethodState> _interruptHandlers;

    /// <summary>Solves the program. <paramref name="methods"/> are the final prepared methods with their
    /// control transfers, printed with <paramref name="signatures"/>.</summary>
    public IrExitReliability(CfgGeneratorContext context,
        IReadOnlyList<(PreparedMethod Method, IReadOnlyList<ControlTransferManifest> Transfers)> methods,
        TypedSignatures signatures) {
        _context = context;
        // Without conventions every call, return and fault reads every value, so no write is dropped.
        _states = methods.ToDictionary(method => method.Method.Method.MethodName,
            method => new MethodState(method.Method, method.Transfers,
                signatures.Of(method.Method.Method.MethodName),
                // The passes find most typed service calls, so the final statements count too.
                context.Policy.UsesConventions
                    ? method.Method.LiftedWrites | WritesOf(method.Method.IrMethod)
                    : CpuValues.None));
        _interruptHandlers = [.. context.Program.Partitions
            .Where(partition => partition.Entries.Any(entry =>
                entry.Kind == CfgCodePartitionEntryKind.ExecutionContextEntry
                && entry.Address != context.Program.Inputs.ProgramEntryPoint))
            .Select(StateOf)];
        foreach (MethodState state in _states.Values) {
            Link(state);
        }
        foreach (MethodState state in _states.Values) {
            state.Activation = [.. DepthFirstSearch.Enumerate(state, method => method.Successors)];
        }
        HashSet<MethodState> returningPastCallers = MethodsReturningPastCallers();
        foreach (MethodState state in _states.Values) {
            state.AbandoningCalls = [.. state.Calls
                .Where(call => returningPastCallers.Contains(call.Callee))
                .Select(call => call.Address)
                .Distinct()];
        }
        Solve();
    }

    /// <summary>The exits of <paramref name="methodName"/> with their unreliable values, by address.</summary>
    public IReadOnlyList<MethodExitManifest> Of(string methodName) {
        MethodState state = _states[methodName];
        // A transfer can come back to the method, which then ends by another exit.
        CpuValues mayDiffer = state.Successors.Any(next => next.Activation.Contains(state))
            ? AnywhereIn(state.Activation)
            : state.MayDiffer;
        Dictionary<SegmentedAddress, CpuValues> exits = [];
        foreach ((SegmentedAddress address, CpuValues reads) in state.Returns) {
            exits[address] = exits.GetValueOrDefault(address) | (mayDiffer & ~reads);
        }
        foreach (ControlTransferManifest transfer in state.Transfers) {
            SegmentedAddress address = new(transfer.Segment, transfer.Offset);
            exits[address] = exits.GetValueOrDefault(address) | AfterTransfer(mayDiffer, transfer);
        }
        foreach (SegmentedAddress address in state.AbandoningCalls) {
            exits[address] = exits.GetValueOrDefault(address) | mayDiffer;
        }
        // Not by SegmentedAddress, which does not order two addresses of the same byte.
        return [.. exits
            .OrderBy(exit => exit.Key.Segment)
            .ThenBy(exit => exit.Key.Offset)
            .Select(exit => new MethodExitManifest(exit.Key.Segment, exit.Key.Offset,
                [.. CpuValueParameters.Decompose(exit.Value & IrCallingConventions.Reportable)
                    .Select(parameter => parameter.Register)]))];
    }

    /// <summary>The values the statements of <paramref name="method"/> can write.
    /// A call of a generated method is left out: <see cref="Link"/> follows it.</summary>
    public static CpuValues WritesOf(IrMethod method) {
        CpuValues writes = CpuValues.None;
        foreach (IrBlock block in method.Blocks) {
            foreach (IrStatement statement in block.Statements.Where(statement =>
                    statement.Node is CheckExternalEventsNode || !IsFollowedCall(statement.Origin)
                    || ServiceContractEffects.DescribesSite(statement.Node))) {
                writes |= statement.Effects.MayWrite;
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

    private MethodState StateOf(CfgCodePartition partition) => _states[_context.GetMethodName(partition)];

    private void Link(MethodState state) {
        foreach (CfgInstruction call in state.Method.Method.Nodes.OfType<CfgInstruction>().Where(IsFollowedCall)) {
            state.Calls.UnionWith(HardwareInterruptEffectBuilder.TransferTargets(call)
                .Select(target => (call.Address, StateOf(_context.GetPartition(target)))));
        }
        foreach (ControlTransferManifest transfer in state.Transfers) {
            state.Successors.UnionWith(TargetsOf(transfer));
        }
    }

    /// <summary>The methods that run after <paramref name="transfer"/>: its target and, after a CPU fault, the
    /// methods the handler was seen to resume.</summary>
    private IEnumerable<MethodState> TargetsOf(ControlTransferManifest transfer) {
        if (transfer.TargetMethod is not { } target) {
            return [];
        }
        MethodState next = _states[target];
        return transfer.Kind == ControlTransferKind.CpuFault
            ? _context.ResolveFaultResumeTargets(next.Method.Method.Partition).Entries
                .Select(resumed => StateOf(resumed.Partition))
                .Prepend(next)
            : [next];
    }

    /// <summary>The methods that run a return which lands where no call expects it, themselves or in anything
    /// they call or transfer to. Such a return can drop the return address of a call that is still open, and
    /// the method that made the call then never goes on.</summary>
    private HashSet<MethodState> MethodsReturningPastCallers() {
        ILookup<MethodState, MethodState> runners = _states.Values
            .SelectMany(state => state.Successors.Concat(state.Calls.Select(call => call.Callee))
                .Distinct()
                .Select(run => (Run: run, Runner: state)))
            .ToLookup(pair => pair.Run, pair => pair.Runner);
        return [.. DepthFirstSearch.Enumerate(
            _states.Values.Where(state => state.Transfers.Any(transfer =>
                transfer.Kind == ControlTransferKind.ReturnElsewhere)),
            state => runners[state])];
    }

    /// <summary>Grows every <see cref="MethodState.MayDiffer"/> until it holds what the methods it calls leave
    /// different. A method that never returns leaves nothing different for its caller.</summary>
    private void Solve() {
        bool changed;
        do {
            changed = false;
            CpuValues afterInterrupts = _interruptHandlers.Aggregate(CpuValues.None,
                (values, handler) => values | AfterCall(handler));
            foreach (MethodState state in _states.Values) {
                CpuValues mayDiffer = state.Calls.Aggregate(state.MayDiffer,
                    (values, call) => values | AfterCall(call.Callee));
                if (state.TakesInterrupts) {
                    mayDiffer |= afterInterrupts;
                }
                changed |= mayDiffer != state.MayDiffer;
                state.MayDiffer = mayDiffer;
            }
        } while (changed);
    }

    /// <summary>What a call of <paramref name="callee"/> can leave different: everything but the values its
    /// returns read and leave in the registers.</summary>
    private static CpuValues AfterCall(MethodState callee) {
        if (!CanEnd(callee.Activation)) {
            return CpuValues.None;
        }
        CpuValues returned = callee.Activation.Aggregate(CpuValues.None, (values, method) => values | method.Returned);
        return AnywhereIn(callee.Activation) & ~(ReadAtEveryEndOf(callee.Activation) & ~returned);
    }

    /// <summary>What can differ somewhere in an activation that runs through
    /// <paramref name="activation"/>.</summary>
    private static CpuValues AnywhereIn(IReadOnlyCollection<MethodState> activation) =>
        activation.Aggregate(CpuValues.None, (values, method) => values | method.MayDiffer);

    /// <summary>Whether a recorded run went back to the caller of an activation that runs through
    /// <paramref name="activation"/>.</summary>
    private static bool CanEnd(IReadOnlyCollection<MethodState> activation) =>
        activation.Any(method => method.Returns.Count != 0 || method.AbandoningCalls.Count != 0);

    /// <summary>What every return in <paramref name="activation"/> reads. Nothing when a call can end
    /// it.</summary>
    private static CpuValues ReadAtEveryEndOf(IReadOnlyCollection<MethodState> activation) =>
        activation.Any(method => method.AbandoningCalls.Count != 0)
            ? CpuValues.None
            : activation.SelectMany(method => method.Returns)
                .Aggregate(CpuValues.All, (common, exit) => common & exit.Reads);

    /// <summary>What can differ when the call that left a method by <paramref name="transfer"/> returns:
    /// <paramref name="mayDiffer"/> and anything the methods it runs through can leave different, minus what
    /// every return it can end with reads.</summary>
    private CpuValues AfterTransfer(CpuValues mayDiffer, ControlTransferManifest transfer) {
        HashSet<MethodState> activation = [.. TargetsOf(transfer).SelectMany(target => target.Activation)];
        return activation.Count == 0
            ? CpuValues.None
            : (mayDiffer | AnywhereIn(activation)) & ~ReadAtEveryEndOf(activation);
    }

    private sealed class MethodState {
        public MethodState(PreparedMethod method, IReadOnlyList<ControlTransferManifest> transfers,
            TypedSignature? signature, CpuValues writes) {
            Method = method;
            Transfers = transfers;
            Returned = (signature?.Outputs ?? [])
                .Aggregate(CpuValues.None, (values, output) => values | output.Mask);
            Returns = [.. method.IrMethod.Blocks
                .Select(block => block.Terminator)
                .OfType<IrExit>()
                .Where(exit => exit.Transfer is InterruptReturnNode
                    or ReturnNode { Value: ProcedureReturnHelperNode })
                .Select(exit => (exit.Origin.Address, exit.Transfer is InterruptReturnNode
                    // An iret loads the flags from the stack, whatever they were.
                    ? exit.Effects.Reads | Flags
                    : exit.Effects.Reads))];
            TakesInterrupts = method.IrMethod.Blocks.SelectMany(block => block.Statements)
                .Any(statement => statement.Effects.DeliversInterrupts);
            MayDiffer = writes;
        }

        public PreparedMethod Method { get; }

        public IReadOnlyList<ControlTransferManifest> Transfers { get; }

        /// <summary>The returns of the method and the values read after each.</summary>
        public IReadOnlyList<(SegmentedAddress Address, CpuValues Reads)> Returns { get; }

        /// <summary>The values a typed method returns as C# values.</summary>
        public CpuValues Returned { get; }

        public bool TakesInterrupts { get; }

        /// <summary>The methods it calls, with the address of the call.</summary>
        public HashSet<(SegmentedAddress Address, MethodState Callee)> Calls { get; } = [];

        /// <summary>The calls that can end the method, because what they run can return past it.</summary>
        public IReadOnlyList<SegmentedAddress> AbandoningCalls { get; set; } = [];

        /// <summary>The methods its transfers go to.</summary>
        public HashSet<MethodState> Successors { get; } = [];

        /// <summary>The method and every method that can run after it before its call returns.</summary>
        public HashSet<MethodState> Activation { get; set; } = [];

        /// <summary>The values that can differ from the original's somewhere in the method.</summary>
        public CpuValues MayDiffer { get; set; }
    }
}
