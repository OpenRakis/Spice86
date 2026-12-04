namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.ReverseEngineer;
using Spice86.Core.Emulator.VM;
using Spice86.Shared.Emulator.Memory;

/// <summary>
/// The generated side of the lockstep: at each instruction probe, compares the machine with the next
/// snapshot of the interpreted <see cref="InstructionTrace"/>, and RAM with its hash at the same
/// index. The first difference is kept in <see cref="Failure"/>; comparing stops there, and at the
/// first hardware interrupt delivery of either run.
/// </summary>
internal sealed class InstructionLockstepObserver : IInstructionProbeObserver {
    private readonly InstructionTrace _trace;
    private readonly IReadOnlyList<(uint Address, int Length, string Reason)> _uncomparedRam;
    private Machine? _machine;
    private int _index;
    private bool _stopped;
    private bool _deliveredInterrupt;

    /// <summary>Creates an observer comparing against <paramref name="trace"/>.</summary>
    /// <param name="trace">The interpreted trace of the same scenario variant.</param>
    /// <param name="uncomparedRam">RAM ranges the scenario leaves out of every comparison.</param>
    public InstructionLockstepObserver(InstructionTrace trace,
        IReadOnlyList<(uint Address, int Length, string Reason)> uncomparedRam) {
        _trace = trace;
        _uncomparedRam = uncomparedRam;
    }

    /// <summary>The first difference, with the instruction index and address, or null.</summary>
    public string? Failure { get; private set; }

    /// <summary>How many probes were compared.</summary>
    public int Compared => _index;

    /// <summary>How far the comparison reached, set by <see cref="Finish"/>.</summary>
    public LockstepCoverage Coverage { get; private set; }

    /// <summary>Starts observing the generated code of <paramref name="machine"/>.</summary>
    public void Install(Machine machine) {
        _machine = machine;
        machine.InstructionProbeObserver = this;
        machine.CfgCpu.InterruptGate.InterruptDelivered += OnDelivered;
    }

    /// <summary>Stops observing, and records a failure when the generated run compared fewer
    /// instructions than the interpreted run recorded, unless both runs stopped at a hardware
    /// interrupt (the two take it at different points). An interrupt only one run took does not
    /// excuse the shorter run: the generated run must reach every instruction the interpreter
    /// recorded before its own interrupt, and an interrupt the generated run alone took leaves the
    /// rest of the interpreted trace uncompared.</summary>
    public void Finish() {
        if (_machine is { } machine) {
            machine.InstructionProbeObserver = null;
            machine.CfgCpu.InterruptGate.InterruptDelivered -= OnDelivered;
            _machine = null;
        }
        int recorded = _trace.Snapshots.Count;
        bool bothInterrupted = _deliveredInterrupt && _trace.EndedByHardwareInterrupt;
        if (_index == 0 && (recorded == 0 || bothInterrupted)) {
            Coverage = LockstepCoverage.NoObservation;
        } else {
            Coverage = bothInterrupted ? LockstepCoverage.InterruptTruncated : LockstepCoverage.Full;
        }
        if (Failure is not null || _index == recorded || bothInterrupted) {
            return;
        }
        Failure = _deliveredInterrupt
            ? $"the generated run took a hardware interrupt after {_index} instructions, the interpreted run started {recorded} without one"
            : _trace.EndedByHardwareInterrupt
                ? $"the generated run started {_index} instructions, the interpreted run {recorded} before its first hardware interrupt"
                : $"the generated run started {_index} instructions, the interpreted run {recorded}";
    }

    /// <inheritdoc />
    public void OnInstructionStart(SegmentedAddress address) {
        if (_stopped || _machine is not { } machine) {
            return;
        }
        if (_index >= _trace.Snapshots.Count) {
            _stopped = true;
            if (!_trace.EndedByHardwareInterrupt) {
                Failure = $"instruction {_index} at {address}: the interpreted run ended after {_trace.Snapshots.Count} instructions";
            }
            return;
        }
        InstructionSnapshot recorded = _trace.Snapshots[_index];
        List<string> differences = [];
        if (!recorded.Address.Equals(address)) {
            differences.Add($"address i={recorded.Address} g={address}");
        }
        differences.AddRange(recorded.RegisterDifferencesFrom(InstructionSnapshot.Capture(machine.CpuState, address)));
        if (_trace.RamHashes.TryGetValue(_index, out ulong ramHash)
            && InstructionTrace.HashRam(machine, _uncomparedRam) != ramHash) {
            differences.Add("RAM");
        }
        if (differences.Count > 0) {
            Failure = $"before instruction {_index} at {recorded.Address}: {string.Join(", ", differences)}";
            _stopped = true;
            return;
        }
        _index++;
    }

    private void OnDelivered(HardwareInterruptDelivery delivery) {
        _stopped = true;
        _deliveredInterrupt = true;
    }
}
