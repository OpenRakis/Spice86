namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Linker;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Errors;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.VM.Breakpoint;

/// <summary>The machine at the entry of a method the interpreter called.</summary>
/// <param name="Entry">The registers and flags before the first instruction.</param>
/// <param name="Memory">The memory before the first instruction.</param>
internal sealed record RecordedCall(InstructionSnapshot Entry, byte[] Memory);

/// <summary>
/// Records the first calls of each of a set of methods in an interpreted run, and repeats one from the same
/// registers and memory, in the interpreter and with the generated method. The devices are not those of the
/// recorded run, so a repeated call is compared with the other repeated one, on a machine set up the same way,
/// and never with the recording. Hardware interrupts are held while a call repeats, and a recorded call that
/// took one is left out.
/// </summary>
internal sealed class MethodReplay(IEnumerable<SegmentedAddress> entries) {
    private const int CallsPerEntry = 4;
    private const int MaxMethods = 100;
    private const int MaxSteps = 1_000_000;

    private readonly Dictionary<SegmentedAddress, int> _callsByEntry = entries.ToDictionary(entry => entry, _ => 0);
    private readonly List<RecordedCall> _active = [];
    private readonly List<RecordedCall> _calls = [];
    private CfgInstruction? _previous;

    /// <summary>The recorded calls, in the order they returned.</summary>
    public IReadOnlyList<RecordedCall> Calls => _calls;

    /// <summary>Starts recording the interpreter of <paramref name="machine"/>.</summary>
    public void Install(Machine machine) {
        machine.EmulatorBreakpointsManager.ToggleBreakPoint(new UnconditionalBreakPoint(
            BreakPointType.CPU_EXECUTION_ADDRESS, (_, _) => OnNode(machine), false), true);
        machine.CfgCpu.InterruptGate.InterruptDelivered += _ => _active.Clear();
    }

    private void OnNode(Machine machine) {
        if (machine.CfgCpu.ExecutionContextManager.ExecutingNode is not CfgInstruction instruction) {
            return;
        }
        InstructionSnapshot state = InstructionSnapshot.Capture(machine.CpuState, instruction.Address);
        // SP is above its value at the entry once the return address is popped.
        List<RecordedCall> ended = [.. _active.Where(call => IsAbove(state["ESP"], call))];
        _active.RemoveAll(ended.Contains);
        if (_previous is { IsReturn: true }) {
            _calls.AddRange(ended);
        }
        if (_previous is { IsCall: true }
            && _callsByEntry.TryGetValue(instruction.Address, out int calls) && calls < CallsPerEntry) {
            _callsByEntry[instruction.Address] = calls + 1;
            _active.Add(new RecordedCall(state, machine.Memory.ReadRam()));
        }
        _previous = instruction;
    }

    /// <summary>Runs <paramref name="call"/> in the interpreter of <paramref name="machine"/>.</summary>
    /// <param name="call">The call to repeat.</param>
    /// <param name="code">The addresses of the instructions of the called method.</param>
    /// <param name="exits">The addresses the manifest lists as exits of the called method.</param>
    /// <param name="machine">The machine to run on.</param>
    /// <returns>The registers after the return and the last of <paramref name="exits"/> that ran outside the calls
    /// made since the entry, which can be recursive, or <see langword="null"/> when none did or when the method
    /// itself returned at an address that is not listed.</returns>
    /// <exception cref="InvalidOperationException">The call stops the machine or does not return within
    /// <see cref="MaxSteps"/> instructions.</exception>
    public static (InstructionSnapshot After, SegmentedAddress? Exit) Interpret(RecordedCall call,
        IReadOnlySet<SegmentedAddress> code, IReadOnlySet<SegmentedAddress> exits, Machine machine) {
        using InterruptDeliveryHold hold = machine.CfgCpu.InterruptGate.HoldDelivery();
        // A plain write tells the CPU to drop the instructions it parsed there. WriteRam does not.
        byte[] ram = machine.Memory.ReadRam();
        for (uint address = 0; address < ram.Length; address++) {
            if (ram[address] != call.Memory[address]) {
                machine.Memory.UInt8[address] = call.Memory[address];
            }
        }
        State state = Restore(call, machine);
        ExecutionContext context = machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext;
        context.LastExecuted = null;
        context.NodeToExecuteNextAccordingToGraph = null;
        SegmentedAddress? exit = null;
        // SP at the entry of each open call made since the entry of this one.
        Stack<ushort> openCalls = new();
        for (int step = 0; step < MaxSteps && state is { IsRunning: true, IsHalted: false }; step++) {
            machine.CfgCpu.ExecuteNext();
            CfgInstruction? last =
                machine.CfgCpu.ExecutionContextManager.CurrentExecutionContext.LastExecuted as CfgInstruction;
            if (last is not null && openCalls.Count == 0) {
                if (exits.Contains(last.Address)) {
                    exit = last.Address;
                } else if (last.IsReturn && code.Contains(last.Address)) {
                    exit = null;
                }
            }
            if (last is { IsCall: true } && !IsSkippedInto(last, state)) {
                openCalls.Push(state.SP);
            }
            while (openCalls.TryPeek(out ushort entryStack) && (short)(state.SP - entryStack) > 0) {
                openCalls.Pop();
            }
            if (IsAbove(state.SP, call) && last is { IsReturn: true }) {
                return (InstructionSnapshot.Capture(state, state.IpSegmentedAddress), exit);
            }
        }
        throw new InvalidOperationException($"The interpreted call of {call.Entry.Address} did not return.");
    }

    /// <summary>Runs the generated method of <paramref name="call"/> on <paramref name="machine"/>. When it
    /// returns to another method instead of its caller, as a <c>push</c> and <c>ret</c> does, runs that one
    /// too, until the call has returned to <paramref name="returnAddress"/>.</summary>
    /// <returns>The registers after the return.</returns>
    /// <exception cref="InvalidOperationException">The call does not return within <see cref="MaxMethods"/>
    /// methods.</exception>
    public static InstructionSnapshot Run(RecordedCall call, SegmentedAddress returnAddress, Machine machine,
        IDictionary<SegmentedAddress, FunctionInformation> functions) {
        using InterruptDeliveryHold hold = machine.CfgCpu.InterruptGate.HoldDelivery();
        State state = Restore(call, machine);
        int methods = 0;
        do {
            SegmentedAddress entry = state.IpSegmentedAddress;
            Func<int, Action> method = functions[entry].FunctionOverride
                ?? throw new InvalidOperationException($"No generated method at {entry}.");
            methods++;
            try {
                Action returnAction = method(0);
                returnAction();
            } catch (CallStackUnwindException) when (state.IpSegmentedAddress == returnAddress) {
                // A callee returned past this method, to the call that is not on the C# stack here.
            }
        } while (state.IpSegmentedAddress != returnAddress && methods < MaxMethods);
        if (state.IpSegmentedAddress != returnAddress) {
            throw new InvalidOperationException($"The generated call of {call.Entry.Address} did not return.");
        }
        return InstructionSnapshot.Capture(state, state.IpSegmentedAddress);
    }

    /// <summary>Whether <paramref name="call"/> is an <c>into</c> that just ran without an interrupt. The interrupt
    /// does not change the overflow flag it depends on.</summary>
    private static bool IsSkippedInto(CfgInstruction call, State state) =>
        call.DisplayAst.Operation == InstructionOperation.INTO && !state.OverflowFlag;

    private static State Restore(RecordedCall call, Machine machine) {
        machine.Memory.WriteRam(call.Memory);
        call.Entry.Restore(machine.CpuState);
        machine.CpuState.IsHalted = false;
        return machine.CpuState;
    }

    private static bool IsAbove(uint stackPointer, RecordedCall call) =>
        (short)(stackPointer - call.Entry["ESP"]) > 0;
}
