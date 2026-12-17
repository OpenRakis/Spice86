namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.Mmu;
using Spice86.Core.Emulator.VM.Breakpoint;

using Xunit;

/// <summary>Focused tests of <see cref="MultiByteWriteBreakpoint"/>: completion needs every byte
/// written, the span carries the latest value of each position, a rewrite of the same values
/// completes again, and removal (one-shot or explicit) leaves neither registration nor partial
/// state behind.</summary>
public class MultiByteWriteBreakpointTest {
    private const uint Cell = 0x5000;

    private static (Memory Memory, AddressReadWriteBreakpoints Breakpoints) CreateMemory() {
        AddressReadWriteBreakpoints breakpoints = new();
        Memory memory = new(breakpoints, new Ram(0x100000), new A20Gate(), new RealModeMmu386(), false);
        return (memory, breakpoints);
    }

    [Fact]
    public void CompletesWithLatestValuesOnceEveryByteIsWritten() {
        (Memory memory, AddressReadWriteBreakpoints breakpoints) = CreateMemory();
        List<byte[]> completed = [];
        MultiByteWriteBreakpoint tracker = new(memory, Cell, 65, bytes => completed.Add(bytes.ToArray()));
        breakpoints.ToggleBreakPoint(tracker, AddressOperation.WRITE, true);

        // Every byte but the first, descending; index 1 rewritten with a changed value.
        for (int i = 64; i >= 1; i--) {
            memory.UInt8[Cell + (uint)i] = (byte)i;
        }
        memory.UInt8[Cell + 1] = 0xFF;
        completed.Should().BeEmpty("index 0 was never written");

        memory.UInt8[Cell] = 0xAA;
        completed.Should().HaveCount(1, "the write of the last missing byte completes the region");
        byte[] first = completed[0];
        first[0].Should().Be(0xAA);
        first[1].Should().Be(0xFF, "the rewrite supersedes the first value of index 1");
        for (int i = 2; i < 65; i++) {
            first[i].Should().Be((byte)i);
        }

        // Second round, same values byte for byte: completes exactly once more.
        memory.UInt8[Cell] = 0xAA;
        for (int i = 64; i >= 1; i--) {
            memory.UInt8[Cell + (uint)i] = i == 1 ? (byte)0xFF : (byte)i;
        }
        completed.Should().HaveCount(2, "a same-value rewrite of every byte completes again");
        completed[1].Should().Equal(first);
    }

    [Fact]
    public void ResetDropsThePartialMask() {
        (Memory memory, AddressReadWriteBreakpoints breakpoints) = CreateMemory();
        List<byte[]> completed = [];
        MultiByteWriteBreakpoint tracker = new(memory, Cell, 2, bytes => completed.Add(bytes.ToArray()));
        breakpoints.ToggleBreakPoint(tracker, AddressOperation.WRITE, true);

        memory.UInt8[Cell] = 0x34;
        tracker.Reset();
        memory.UInt8[Cell + 1] = 0x12;
        completed.Should().BeEmpty("the reset dropped the low byte write: the word is half-written again");
    }

    [Fact]
    public void SizeOneCompletesOnEveryWriteEvenTheSameValue() {
        (Memory memory, AddressReadWriteBreakpoints breakpoints) = CreateMemory();
        List<byte[]> completed = [];
        MultiByteWriteBreakpoint tracker = new(memory, Cell, 1, bytes => completed.Add(bytes.ToArray()));
        breakpoints.ToggleBreakPoint(tracker, AddressOperation.WRITE, true);

        memory.UInt8[Cell] = 0x77;
        memory.UInt8[Cell] = 0x77;
        completed.Should().HaveCount(2, "every write of the single byte completes, same value or not");
        completed[0].Should().Equal([0x77]);
        completed[1].Should().Equal([0x77]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void InvalidSizeThrows(int size) {
        (Memory memory, _) = CreateMemory();
        Action create = () => new MultiByteWriteBreakpoint(memory, Cell, size, _ => { });
        create.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void StartOverflowThrows() {
        (Memory memory, _) = CreateMemory();
        Action create = () => new MultiByteWriteBreakpoint(memory, uint.MaxValue, 2, _ => { });
        create.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemovalStopsTrackingCleanly(bool oneShot) {
        (Memory memory, _) = CreateMemory();
        BreakPointHolder holder = new();
        int callbacks = 0;
        bool emptyInsideCallback = false;
        MultiByteWriteBreakpoint tracker = new(memory, Cell, 8, _ => {
            callbacks++;
            emptyInsideCallback = holder.IsEmpty;
        }, isRemovedOnTrigger: oneShot);
        holder.ToggleBreakPoint(tracker, true);

        // Seven of the eight positions: no completion, no trigger.
        for (int i = 0; i < 7; i++) {
            holder.TriggerMatchingBreakPoints(Cell + i).Should().BeFalse();
        }

        if (oneShot) {
            holder.TriggerMatchingBreakPoints(Cell + 7).Should().BeTrue("the last byte completes the region");
            callbacks.Should().Be(1);
            emptyInsideCallback.Should().BeTrue("a one-shot breakpoint is already removed when its action runs");
        } else {
            // Explicit removal before the final byte: the completion never happens.
            holder.ToggleBreakPoint(tracker, false);
            holder.TriggerMatchingBreakPoints(Cell + 7).Should().BeFalse();
            callbacks.Should().Be(0);
        }
        holder.IsEmpty.Should().BeTrue();
        holder.HasActiveBreakpoints.Should().BeFalse();

        // Writes to every position trigger nothing further.
        for (int i = 0; i < 8; i++) {
            holder.TriggerMatchingBreakPoints(Cell + i).Should().BeFalse();
        }
        callbacks.Should().Be(oneShot ? 1 : 0);

        if (!oneShot) {
            // Re-registering starts empty: the positions written before the removal do not count.
            holder.ToggleBreakPoint(tracker, true);
            holder.TriggerMatchingBreakPoints(Cell + 7).Should().BeFalse();
            callbacks.Should().Be(0, "the positions written before the removal were reset with it");
        }
    }
}
