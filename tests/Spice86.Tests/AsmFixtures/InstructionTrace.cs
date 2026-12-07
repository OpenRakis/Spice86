namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.VM.Breakpoint;

/// <summary>
/// The interpreted side of the per-instruction check: a snapshot before every instruction the generated program
/// prints, in execution order, with the net memory writes made since the previous one. An
/// execution breakpoint sees every node the interpreter runs; a selector node is skipped (the chosen
/// instruction follows at the same address) and a <c>rep</c> string instruction runs all its
/// iterations in one node, so it is recorded once per entry. Recording stops at the first hardware
/// interrupt: generated code takes it at an event check, so the traces cannot be aligned after it.
/// </summary>
internal sealed class InstructionTrace {
    private readonly HashSet<string> _printedAddresses;
    private readonly NetMemoryWrites _netWrites;
    private readonly List<InstructionSnapshot> _snapshots = [];
    private readonly List<(uint Address, byte Value)[]> _writes = [];
    private Machine? _machine;
    private UnconditionalBreakPoint? _breakPoint;

    /// <summary>Creates a trace of the instructions at <paramref name="printedAddresses"/>.</summary>
    /// <param name="printedAddresses">The instruction addresses of the generated program's address map.</param>
    /// <param name="uncomparedRam">RAM ranges the scenario leaves out of every comparison.</param>
    public InstructionTrace(IEnumerable<string> printedAddresses,
        IReadOnlyList<(uint Address, int Length, string Reason)> uncomparedRam) {
        _printedAddresses = [.. printedAddresses];
        _netWrites = new NetMemoryWrites(uncomparedRam);
    }

    /// <summary>The recorded snapshots, in execution order.</summary>
    public IReadOnlyList<InstructionSnapshot> Snapshots => _snapshots;

    /// <summary>For each snapshot, the net memory writes made since the previous one (since the
    /// start for the first), sorted by address.</summary>
    public IReadOnlyList<(uint Address, byte Value)[]> Writes => _writes;

    /// <summary>Whether recording stopped at a hardware interrupt delivery.</summary>
    public bool EndedByHardwareInterrupt { get; private set; }

    /// <summary>Starts recording the interpreter of <paramref name="machine"/>.</summary>
    public void Install(Machine machine) {
        _machine = machine;
        _breakPoint = new UnconditionalBreakPoint(BreakPointType.CPU_EXECUTION_ADDRESS, OnNode, false);
        machine.EmulatorBreakpointsManager.ToggleBreakPoint(_breakPoint, true);
        _netWrites.Install(machine);
        machine.CfgCpu.InterruptGate.InterruptDelivered += OnDelivered;
    }

    /// <summary>Stops recording.</summary>
    public void Uninstall() {
        if (_machine is not { } machine) {
            return;
        }
        if (_breakPoint is not null) {
            machine.EmulatorBreakpointsManager.ToggleBreakPoint(_breakPoint, false);
        }
        _netWrites.Uninstall();
        machine.CfgCpu.InterruptGate.InterruptDelivered -= OnDelivered;
        _machine = null;
        _breakPoint = null;
    }

    private void OnDelivered(HardwareInterruptDelivery delivery) {
        EndedByHardwareInterrupt = true;
    }

    private void OnNode(BreakPoint breakPoint, long value) {
        if (EndedByHardwareInterrupt || _machine is not { } machine
            || machine.CfgCpu.ExecutionContextManager.ExecutingNode is not CfgInstruction instruction
            || !_printedAddresses.Contains(instruction.Address.ToString())) {
            return;
        }
        _snapshots.Add(InstructionSnapshot.Capture(machine.CpuState, instruction.Address));
        _writes.Add(_netWrites.Take());
    }
}
