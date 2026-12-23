namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.VM.Breakpoint;

/// <summary>One call the interpreter made: the machine at the entry of the called method and the registers
/// once its last return ran.</summary>
/// <param name="Entry">The registers and flags before the first instruction.</param>
/// <param name="Memory">The memory before the first instruction.</param>
/// <param name="LastInstruction">The address of the return that ended the call.</param>
/// <param name="Return">The registers and flags after it.</param>
internal sealed record RecordedCall(InstructionSnapshot Entry, byte[] Memory, SegmentedAddress LastInstruction,
    InstructionSnapshot Return);

/// <summary>
/// Records the first calls of each of a set of methods in an interpreted run, and repeats one with the
/// generated method on another machine that starts with the same registers and memory. Calls that take a
/// hardware interrupt are left out of both sides: the two machines do not take it at the same instruction.
/// </summary>
internal sealed class MethodReplay(IEnumerable<SegmentedAddress> entries) {
    private const int CallsPerEntry = 4;
    private const int MaxMethods = 100;

    private readonly Dictionary<SegmentedAddress, int> _callsByEntry = entries.ToDictionary(entry => entry, _ => 0);
    private readonly List<(InstructionSnapshot Entry, byte[] Memory)> _active = [];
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
        foreach ((InstructionSnapshot entry, byte[] memory) in _active
                .Where(call => (short)(StackPointerOf(state) - StackPointerOf(call.Entry)) > 0).ToList()) {
            _active.RemoveAll(call => ReferenceEquals(call.Entry, entry));
            if (_previous is { IsReturn: true } last) {
                _calls.Add(new RecordedCall(entry, memory, last.Address, state));
            }
        }
        if (_previous is { IsCall: true }
            && _callsByEntry.TryGetValue(instruction.Address, out int calls) && calls < CallsPerEntry) {
            _callsByEntry[instruction.Address] = calls + 1;
            _active.Add((state, machine.Memory.ReadRam()));
        }
        _previous = instruction;
    }

    /// <summary>Runs the generated method of <paramref name="call"/> on <paramref name="machine"/>. When it
    /// returns to another method instead of its caller, as a <c>push</c> and <c>ret</c> does, runs that one
    /// too, until the call has returned where the interpreter's did.</summary>
    /// <returns>The registers after the return and the entries of the methods run, or <c>null</c> when the
    /// machine took a hardware interrupt.</returns>
    public static (InstructionSnapshot After, IReadOnlyList<SegmentedAddress> Entries)? Run(RecordedCall call,
        Machine machine, IDictionary<SegmentedAddress, FunctionInformation> functions) {
        bool interrupted = false;
        Action<HardwareInterruptDelivery> onDelivered = _ => interrupted = true;
        State state = machine.CpuState;
        machine.Memory.WriteRam(call.Memory);
        call.Entry.Restore(state);
        List<SegmentedAddress> entries = [];
        machine.CfgCpu.InterruptGate.InterruptDelivered += onDelivered;
        try {
            do {
                SegmentedAddress entry = state.IpSegmentedAddress;
                Func<int, Action> method = functions[entry].FunctionOverride
                    ?? throw new InvalidOperationException($"No generated method at {entry}.");
                entries.Add(entry);
                Action returnAction = method(0);
                returnAction();
            } while (!interrupted && state.IpSegmentedAddress != call.Return.Address
                && entries.Count < MaxMethods);
        } finally {
            machine.CfgCpu.InterruptGate.InterruptDelivered -= onDelivered;
        }
        return interrupted ? null : (InstructionSnapshot.Capture(state, state.IpSegmentedAddress), entries);
    }

    private static ushort StackPointerOf(InstructionSnapshot snapshot) => (ushort)snapshot["ESP"];
}
