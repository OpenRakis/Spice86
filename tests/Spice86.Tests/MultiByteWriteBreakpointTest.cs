namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.Mmu;
using Spice86.Core.Emulator.VM.Breakpoint;

using Xunit;

/// <summary>Focused tests of <see cref="MultiByteWriteBreakpoint"/> on a plain (non-IVT) word cell:
/// completion needs every byte written, same-value stores count, duplicate byte positions do not,
/// and disposal unregisters the watch.</summary>
public class MultiByteWriteBreakpointTest {
    private const uint Cell = 0x5000;

    private static (Memory Memory, AddressReadWriteBreakpoints Breakpoints) CreateMemory() {
        AddressReadWriteBreakpoints breakpoints = new();
        Memory memory = new(breakpoints, new Ram(0x100000), new A20Gate(), new RealModeMmu386(), false);
        return (memory, breakpoints);
    }

    [Fact]
    public void WordCompletesOnceBothBytesAreWritten() {
        (Memory memory, AddressReadWriteBreakpoints breakpoints) = CreateMemory();
        List<uint> completed = new();
        using MultiByteWriteBreakpoint tracker = new(memory, breakpoints, Cell, 2, completed.Add);

        memory.UInt8[Cell] = 0x34;
        completed.Should().BeEmpty("only one of the two bytes was written");
        memory.UInt8[Cell + 1] = 0x12;
        completed.Should().Equal([0x1234u], "the value completes little-endian on the second byte");
    }

    [Fact]
    public void SameValueStoresStillCountAsWritten() {
        (Memory memory, AddressReadWriteBreakpoints breakpoints) = CreateMemory();
        memory.UInt16[Cell] = 0x1234;
        List<uint> completed = new();
        using MultiByteWriteBreakpoint tracker = new(memory, breakpoints, Cell, 2, completed.Add);

        // The cell already holds the value being stored: the writes must still complete.
        memory.UInt16[Cell] = 0x1234;
        completed.Should().Equal([0x1234u], "a store of the same value still marks the bytes written");
    }

    [Fact]
    public void DuplicateWriteOfOneBytePositionNeverCompletes() {
        (Memory memory, AddressReadWriteBreakpoints breakpoints) = CreateMemory();
        List<uint> completed = new();
        using MultiByteWriteBreakpoint tracker = new(memory, breakpoints, Cell, 2, completed.Add);

        memory.UInt8[Cell] = 0x34;
        memory.UInt8[Cell] = 0x35;
        completed.Should().BeEmpty("the high byte was never written, whatever the low byte does");
    }

    [Fact]
    public void ResetDropsThePartialMask() {
        (Memory memory, AddressReadWriteBreakpoints breakpoints) = CreateMemory();
        List<uint> completed = new();
        using MultiByteWriteBreakpoint tracker = new(memory, breakpoints, Cell, 2, completed.Add);

        memory.UInt8[Cell] = 0x34;
        tracker.Reset();
        memory.UInt8[Cell + 1] = 0x12;
        completed.Should().BeEmpty("the reset dropped the low byte write: the word is half-written again");
    }

    [Fact]
    public void DisposeUnregistersTheWatch() {
        (Memory memory, AddressReadWriteBreakpoints breakpoints) = CreateMemory();
        List<uint> completed = new();
        MultiByteWriteBreakpoint tracker = new(memory, breakpoints, Cell, 2, completed.Add);
        tracker.Dispose();

        memory.UInt16[Cell] = 0x1234;
        completed.Should().BeEmpty("a disposed tracker never fires");
    }
}
