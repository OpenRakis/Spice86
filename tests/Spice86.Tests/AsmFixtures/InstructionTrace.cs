namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.VM.Breakpoint;

using System.Runtime.InteropServices;

/// <summary>
/// The interpreted side of the lockstep: a snapshot before every instruction the generated program
/// prints, in execution order, and a hash of RAM before every <see cref="RamHashStride"/>-th one. An
/// execution breakpoint sees every node the interpreter runs; a selector node is skipped (the chosen
/// instruction follows at the same address) and a <c>rep</c> string instruction runs all its
/// iterations in one node, so it is recorded once per entry. Recording stops at the first hardware
/// interrupt: generated code takes it at an event check, so the traces cannot be aligned after it.
/// </summary>
internal sealed class InstructionTrace {
    /// <summary>The stride doubles when more hashes than this are kept, so one run keeps between
    /// this many and twice as many.</summary>
    private const int MaxRamHashes = 128;

    private readonly HashSet<string> _printedAddresses;
    private readonly IReadOnlyList<(uint Address, int Length, string Reason)> _uncomparedRam;
    private readonly List<InstructionSnapshot> _snapshots = [];
    private readonly SortedDictionary<int, ulong> _ramHashes = [];
    private Machine? _machine;
    private UnconditionalBreakPoint? _breakPoint;

    /// <summary>Creates a trace of the instructions at <paramref name="printedAddresses"/>.</summary>
    /// <param name="printedAddresses">The instruction addresses of the generated program's address map.</param>
    /// <param name="uncomparedRam">RAM ranges the scenario leaves out of every comparison.</param>
    public InstructionTrace(IEnumerable<string> printedAddresses,
        IReadOnlyList<(uint Address, int Length, string Reason)> uncomparedRam) {
        _printedAddresses = [.. printedAddresses];
        _uncomparedRam = uncomparedRam;
    }

    /// <summary>The recorded snapshots, in execution order.</summary>
    public IReadOnlyList<InstructionSnapshot> Snapshots => _snapshots;

    /// <summary>The RAM hash before each snapshot index that is a multiple of <see cref="RamHashStride"/>.</summary>
    public IReadOnlyDictionary<int, ulong> RamHashes => _ramHashes;

    /// <summary>The distance between two hashed snapshot indices.</summary>
    public int RamHashStride { get; private set; } = 1;

    /// <summary>Whether recording stopped at a hardware interrupt delivery.</summary>
    public bool EndedByHardwareInterrupt { get; private set; }

    /// <summary>Starts recording the interpreter of <paramref name="machine"/>.</summary>
    public void Install(Machine machine) {
        _machine = machine;
        _breakPoint = new UnconditionalBreakPoint(BreakPointType.CPU_EXECUTION_ADDRESS, OnNode, false);
        machine.EmulatorBreakpointsManager.ToggleBreakPoint(_breakPoint, true);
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
        machine.CfgCpu.InterruptGate.InterruptDelivered -= OnDelivered;
        _machine = null;
        _breakPoint = null;
    }

    /// <summary>A hash of the base RAM of <paramref name="machine"/> with
    /// <paramref name="uncomparedRam"/> cleared; equal contents give equal hashes.</summary>
    public static ulong HashRam(Machine machine, IReadOnlyList<(uint Address, int Length, string Reason)> uncomparedRam) {
        if (machine.Memory.Ram is not Ram ram) {
            throw new InvalidOperationException("The lockstep hashes the base RAM device, which is not a Ram.");
        }
        byte[] bytes = ram.CopyContent();
        foreach ((uint address, int length, _) in uncomparedRam) {
            if (address < bytes.Length) {
                bytes.AsSpan((int)address, Math.Min(length, bytes.Length - (int)address)).Clear();
            }
        }
        ReadOnlySpan<byte> content = bytes.AsSpan(0, bytes.AsSpan().LastIndexOfAnyExcept((byte)0) + 1);
        const ulong prime = 1099511628211UL;
        ulong hash = 14695981039346656037UL ^ (ulong)content.Length;
        ReadOnlySpan<ulong> words = MemoryMarshal.Cast<byte, ulong>(content);
        foreach (ulong word in words) {
            hash = (hash ^ word) * prime;
        }
        foreach (byte tail in content[(words.Length * sizeof(ulong))..]) {
            hash = (hash ^ tail) * prime;
        }
        return hash;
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
        int index = _snapshots.Count;
        _snapshots.Add(InstructionSnapshot.Capture(machine.CpuState, instruction.Address));
        if (index % RamHashStride != 0) {
            return;
        }
        _ramHashes[index] = HashRam(machine, _uncomparedRam);
        if (_ramHashes.Count > 2 * MaxRamHashes) {
            RamHashStride *= 2;
            foreach (int hashed in _ramHashes.Keys.Where(key => key % RamHashStride != 0).ToList()) {
                _ramHashes.Remove(hashed);
            }
        }
    }
}
