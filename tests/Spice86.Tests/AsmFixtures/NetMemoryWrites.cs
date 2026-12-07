namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.VM.Breakpoint;

/// <summary>
/// The net effect of the memory writes a machine made since the last <see cref="Take"/>: the last
/// byte written at each address, outside the ranges the scenario leaves uncompared. An internal
/// unconditional write breakpoint sees every write through the memory indexers, which generated code
/// and the interpreter both use. Writes that skip the breakpoint (device writes straight into RAM) are
/// not seen; the final-state comparison covers them.
/// </summary>
internal sealed class NetMemoryWrites {
    private readonly IReadOnlyList<(uint Address, int Length, string Reason)> _uncomparedRam;
    private readonly Dictionary<uint, byte> _lastWritten = [];
    private Machine? _machine;
    private UnconditionalBreakPoint? _breakPoint;

    /// <summary>Creates the recorder.</summary>
    /// <param name="uncomparedRam">Address ranges whose writes are not recorded.</param>
    public NetMemoryWrites(IReadOnlyList<(uint Address, int Length, string Reason)> uncomparedRam) {
        _uncomparedRam = uncomparedRam;
    }

    /// <summary>Starts recording the writes of <paramref name="machine"/>.</summary>
    public void Install(Machine machine) {
        _machine = machine;
        _breakPoint = new UnconditionalBreakPoint(BreakPointType.MEMORY_WRITE, OnWrite, false);
        machine.EmulatorBreakpointsManager.ToggleBreakPoint(_breakPoint, true);
    }

    /// <summary>Stops recording.</summary>
    public void Uninstall() {
        if (_machine is { } machine && _breakPoint is not null) {
            machine.EmulatorBreakpointsManager.ToggleBreakPoint(_breakPoint, false);
        }
        _machine = null;
        _breakPoint = null;
    }

    /// <summary>The recorded writes sorted by address, then clears them.</summary>
    public (uint Address, byte Value)[] Take() {
        if (_lastWritten.Count == 0) {
            return [];
        }
        (uint Address, byte Value)[] writes = [.. _lastWritten
            .Select(write => (write.Key, write.Value))
            .OrderBy(write => write.Key)];
        _lastWritten.Clear();
        return writes;
    }

    /// <summary>The addresses where <paramref name="interpreted"/> and <paramref name="generated"/>
    /// differ, at most <paramref name="limit"/> of them, as <c>0xADDRESS i=0xVV g=0xVV</c> with
    /// <c>-</c> for a byte one run did not write; empty when they are equal.</summary>
    public static string Differences((uint Address, byte Value)[] interpreted,
        (uint Address, byte Value)[] generated, int limit = 8) {
        Dictionary<uint, byte> interpretedByAddress = interpreted.ToDictionary(write => write.Address, write => write.Value);
        Dictionary<uint, byte> generatedByAddress = generated.ToDictionary(write => write.Address, write => write.Value);
        List<string> differences = [.. interpretedByAddress.Keys.Union(generatedByAddress.Keys)
            .Order()
            .Where(address => !interpretedByAddress.TryGetValue(address, out byte i)
                || !generatedByAddress.TryGetValue(address, out byte g) || i != g)
            .Select(address => $"0x{address:X5} i={Show(interpretedByAddress, address)} g={Show(generatedByAddress, address)}")];
        if (differences.Count > limit) {
            return $"{string.Join(", ", differences.Take(limit))} and {differences.Count - limit} more";
        }
        return string.Join(", ", differences);
    }

    private static string Show(Dictionary<uint, byte> writes, uint address) =>
        writes.TryGetValue(address, out byte value) ? $"0x{value:X2}" : "-";

    private void OnWrite(BreakPoint breakPoint, long address) {
        if (_machine is not { } machine || IsUncompared((uint)address)) {
            return;
        }
        _lastWritten[(uint)address] = machine.Memory.CurrentlyWritingByte;
    }

    private bool IsUncompared(uint address) =>
        _uncomparedRam.Any(range => address >= range.Address && address - range.Address < (uint)range.Length);
}
