namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Memory;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Utils;

using System.Buffers.Binary;

using Xunit.Sdk;

/// <summary>The expected content of a memory region. Every byte without an expectation is zero by contract.</summary>
internal sealed class MemoryExpectations(int length, ushort segment = 0) {
    /// <summary>The reserved FLAGS bit that is always set in a PUSHF image.</summary>
    internal const ushort ReservedBit = 1 << 1;

    private static readonly uint NamedFlagsMask = Flags.Named.Aggregate(0u, (mask, flag) => mask | flag.Mask);
    private readonly List<Entry> _entries = [];
    private int _pushCount;
    private readonly record struct Entry(int Offset, int Size, uint Value, string Operation, bool IsFlags);

    /// <summary>The number of bytes in the region.</summary>
    internal int Length { get; } = length;

    /// <summary>The physical address where the region starts.</summary>
    internal uint Address { get; } = MemoryUtils.ToPhysicalAddress(segment, 0);

    /// <summary>Expects one byte written by <paramref name="operation"/>.</summary>
    internal void Byte(int offset, byte value, string operation) => Add(offset, 1, value, operation);

    /// <summary>Expects one little-endian word written by <paramref name="operation"/>.</summary>
    internal void Word(int offset, ushort value, string operation) => Add(offset, 2, value, operation);

    /// <summary>Expects one little-endian dword written by <paramref name="operation"/>.</summary>
    internal void Dword(int offset, uint value, string operation) => Add(offset, 4, value, operation);

    /// <summary>Expects one saved FLAGS image written by <paramref name="operation"/>.</summary>
    internal void SavedFlags(int offset, ushort value, string operation) => Add(offset, 2, value, operation, isFlags: true);

    /// <summary>Expects the next descending PUSHF image written by <paramref name="operation"/>.</summary>
    internal void PushFlags(string operation, ushort flags) {
        int pushCount = _pushCount + 1;
        SavedFlags(Length - 2 * pushCount, (ushort)(ReservedBit | flags), operation);
        _pushCount = pushCount;
    }

    /// <summary>Expects one segmented pointer written by <paramref name="operation"/>.</summary>
    internal void Pointer(int offset, SegmentedAddress value, string operation) {
        Word(offset, value.Offset, operation + " offset");
        Word(offset + 2, value.Segment, operation + " segment");
    }

    /// <summary>Compares the whole region with <paramref name="actual"/> and reports every difference together.</summary>
    internal void AssertMatches(string scenario, ReadOnlySpan<byte> actual) {
        if (actual.Length != Length) {
            throw Diff(scenario, [$"  length expected={Length} actual={actual.Length}"]);
        }
        List<string> differences = [];
        int gapStart = 0;
        foreach (Entry entry in _entries) {
            AddUnlistedDifferences(actual, gapStart, entry.Offset, differences);
            AddEntryDifference(entry, actual, differences);
            gapStart = entry.Offset + entry.Size;
        }
        AddUnlistedDifferences(actual, gapStart, Length, differences);
        if (differences.Count > 0) {
            throw Diff(scenario, differences);
        }
    }

    /// <summary>Reads this region from <paramref name="memory"/> and compares it with every expectation.</summary>
    internal void AssertMemory(string scenario, IMemory memory) =>
        AssertMatches(scenario, memory.ReadRam((uint)Length, Address));

    /// <summary>Compares one byte range with the same failure format, for memory that must remain unchanged.</summary>
    internal static void AssertBytes(string scenario, uint address, ReadOnlySpan<byte> expected,
        ReadOnlySpan<byte> actual, string operation) {
        if (expected.Length != actual.Length) {
            throw Diff(scenario, [$"  {operation}: length expected={expected.Length} actual={actual.Length}"]);
        }
        List<string> differences = [];
        for (int i = 0; i < expected.Length; i++) {
            if (expected[i] != actual[i]) {
                differences.Add(ValueLine(operation, "byte", $"0x{address + (uint)i:X5}", expected[i], actual[i], 1));
            }
        }
        if (differences.Count > 0) {
            throw Diff(scenario, differences);
        }
    }

    private void Add(int offset, int size, uint value, string operation, bool isFlags = false) {
        if (offset < 0 || Length < size || offset > Length - size) {
            throw new ArgumentOutOfRangeException(nameof(offset), offset,
                $"the {size}-byte expectation must fit in the {Length}-byte region");
        }
        Entry entry = new(offset, size, value, operation, isFlags);
        int index = _entries.Count;
        while (index > 0 && _entries[index - 1].Offset > offset) {
            index--;
        }
        if (index > 0) {
            RejectOverlap(_entries[index - 1], entry);
        }
        if (index < _entries.Count) {
            RejectOverlap(entry, _entries[index]);
        }
        _entries.Insert(index, entry);
    }

    private static void RejectOverlap(Entry first, Entry second) {
        if (first.Offset + first.Size > second.Offset) {
            throw new InvalidOperationException(
                $"memory expectations overlap: '{first.Operation}' at +0x{first.Offset:X} ({first.Size} bytes) and '{second.Operation}' at +0x{second.Offset:X} ({second.Size} bytes)");
        }
    }

    private void AddEntryDifference(Entry entry, ReadOnlySpan<byte> actual, List<string> differences) {
        uint actualValue = entry.Size switch {
            1 => actual[entry.Offset],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(actual.Slice(entry.Offset, entry.Size)),
            4 => BinaryPrimitives.ReadUInt32LittleEndian(actual.Slice(entry.Offset, entry.Size)),
            _ => throw new InvalidOperationException($"unsupported expectation size {entry.Size}")
        };
        if (actualValue == entry.Value) {
            return;
        }
        string address = $"{segment:X4}:{entry.Offset:X4}";
        if (entry.IsFlags) {
            differences.Add(FlagsLine(entry.Operation, address, entry.Value, actualValue));
        } else {
            differences.Add(ValueLine(entry.Operation, SizeName(entry.Size), address, entry.Value, actualValue, entry.Size));
        }
    }

    private void AddUnlistedDifferences(ReadOnlySpan<byte> actual, int start, int end, List<string> differences) {
        for (int offset = start; offset < end; offset++) {
            if (actual[offset] != 0) {
                differences.Add($"  unlisted byte at {segment:X4}:{offset:X4} expected=0x00 actual=0x{actual[offset]:X2}");
            }
        }
    }

    private static string SizeName(int size) => size switch {
        1 => "byte",
        2 => "word",
        4 => "dword",
        _ => throw new InvalidOperationException($"unsupported expectation size {size}")
    };

    private static string ValueLine(string operation, string kind, string address, uint expected, uint actual, int size) =>
        $"  {operation}: {kind} at {address} expected=0x{Hex(expected, size)} actual=0x{Hex(actual, size)}";

    private static string FlagsLine(string operation, string address, uint expected, uint actual) {
        string line = ValueLine(operation, "flags", address, expected, actual, 2);
        uint xor = expected ^ actual;
        string names = string.Join(",", Flags.Named.Where(flag => (xor & flag.Mask) != 0).Select(flag => flag.Name));
        if (names.Length == 0) {
            names = "none";
        }
        uint unnamed = xor & ~NamedFlagsMask & 0xFFFF;
        return $"{line} differing={names} unnamed=0x{unnamed:X4}";
    }

    private static string Hex(uint value, int size) => value.ToString($"X{size * 2}");

    private static XunitException Diff(string scenario, List<string> lines) =>
        new($"Memory diff for {scenario}:\n{string.Join("\n", lines)}");
}
