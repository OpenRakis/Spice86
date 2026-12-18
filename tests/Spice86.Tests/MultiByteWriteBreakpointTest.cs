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

    private readonly AddressReadWriteBreakpoints _breakpoints = new();
    private readonly Memory _memory;
    private readonly List<byte[]> _completed = [];
    private readonly BreakPointHolder _holder = new();

    public MultiByteWriteBreakpointTest() {
        _memory = new Memory(_breakpoints, new Ram(0x100000), new A20Gate(), new RealModeMmu386(), false);
    }

    private MultiByteWriteBreakpoint Watch(int size) {
        MultiByteWriteBreakpoint tracker = new(_memory, Cell, size, bytes => _completed.Add(bytes.ToArray()));
        _breakpoints.ToggleBreakPoint(tracker, AddressOperation.WRITE, true);
        return tracker;
    }

    private MultiByteWriteBreakpoint ArmPartialRegion(bool oneShot) {
        MultiByteWriteBreakpoint tracker = new(_memory, Cell, 8, bytes => {
            _holder.IsEmpty.Should().BeTrue();
            _completed.Add(bytes.ToArray());
        }, isRemovedOnTrigger: oneShot);
        _holder.ToggleBreakPoint(tracker, true);
        for (int i = 0; i < 7; i++) {
            _holder.TriggerMatchingBreakPoints(Cell + i).Should().BeFalse();
        }
        return tracker;
    }

    private void AssertRemoved() {
        _holder.IsEmpty.Should().BeTrue();
        _holder.HasActiveBreakpoints.Should().BeFalse();
        for (int i = 0; i < 8; i++) {
            _holder.TriggerMatchingBreakPoints(Cell + i).Should().BeFalse();
        }
    }

    [Fact]
    public void CompletesWithLatestValuesOnceEveryByteIsWritten() {
        Watch(65);

        // Every byte but the first, descending; index 1 rewritten with a changed value.
        for (int i = 64; i >= 1; i--) {
            _memory.UInt8[Cell + (uint)i] = (byte)i;
        }
        _memory.UInt8[Cell + 1] = 0xFF;
        _completed.Should().BeEmpty("index 0 was never written");

        _memory.UInt8[Cell] = 0xAA;
        _completed.Should().HaveCount(1, "the write of the last missing byte completes the region");
        byte[] first = _completed[0];
        first[0].Should().Be(0xAA);
        first[1].Should().Be(0xFF, "the rewrite supersedes the first value of index 1");
        for (int i = 2; i < 65; i++) {
            first[i].Should().Be((byte)i);
        }

        // Second round, same values byte for byte: completes exactly once more.
        _memory.UInt8[Cell] = first[0];
        for (int i = 64; i >= 1; i--) {
            _memory.UInt8[Cell + (uint)i] = first[i];
        }
        _completed.Should().HaveCount(2, "a same-value rewrite of every byte completes again");
        _completed[1].Should().Equal(first);
    }

    [Fact]
    public void ResetDropsThePartialMask() {
        MultiByteWriteBreakpoint tracker = Watch(2);

        _memory.UInt8[Cell] = 0x34;
        tracker.Reset();
        _memory.UInt8[Cell + 1] = 0x12;
        _completed.Should().BeEmpty("the reset dropped the low byte write: the word is half-written again");
    }

    [Fact]
    public void SizeOneCompletesOnEveryWriteEvenTheSameValue() {
        Watch(1);

        _memory.UInt8[Cell] = 0x77;
        _memory.UInt8[Cell] = 0x77;
        _completed.Should().HaveCount(2, "every write of the single byte completes, same value or not");
        _completed[0].Should().Equal([0x77]);
        _completed[1].Should().Equal([0x77]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void InvalidSizeThrows(int size) {
        Action create = () => new MultiByteWriteBreakpoint(_memory, Cell, size, _ => { });
        create.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void StartOverflowThrows() {
        Action create = () => new MultiByteWriteBreakpoint(_memory, uint.MaxValue, 2, _ => { });
        create.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void OneShotRemovesEveryAddressBeforeCallback() {
        ArmPartialRegion(oneShot: true);

        _holder.TriggerMatchingBreakPoints(Cell + 7).Should().BeTrue("the last byte completes the region");
        AssertRemoved();
        _completed.Should().ContainSingle("the region completed exactly once");
    }

    [Fact]
    public void ExplicitRemovalDiscardsPartialWrites() {
        MultiByteWriteBreakpoint tracker = ArmPartialRegion(oneShot: false);

        _holder.ToggleBreakPoint(tracker, false);
        AssertRemoved();
        _completed.Should().BeEmpty("the completion never happened");

        // Rearmed, the positions written before the removal do not count: the final byte alone is partial.
        _holder.ToggleBreakPoint(tracker, true);
        _holder.TriggerMatchingBreakPoints(Cell + 7).Should().BeFalse();
        _completed.Should().BeEmpty();
    }
}
