namespace Spice86.Core.Emulator.VM.Breakpoint;

using Spice86.Core.Emulator.Memory;
using Spice86.Shared.Emulator.VM.Breakpoint;

/// <summary>Reports the latest incoming bytes in address order once every position has been written.
/// The callback receives a borrowed span before the final write reaches memory and must consume it synchronously.</summary>
internal sealed class MultiByteWriteBreakpoint : MultiAddressBreakPoint {
    private readonly IMemory _memory;
    private readonly byte[] _bytes;
    private readonly bool[] _written;
    private int _count;

    internal MultiByteWriteBreakpoint(IMemory memory, uint start, int size, Action<ReadOnlySpan<byte>> onWritten, bool isRemovedOnTrigger = false)
        : base(BreakPointType.MEMORY_WRITE, (bp, _) => onWritten(((MultiByteWriteBreakpoint)bp)._bytes), isRemovedOnTrigger) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, uint.MaxValue - (uint)size + 1);
        _memory = memory;
        Start = start;
        _bytes = new byte[size];
        _written = new bool[size];
    }

    internal uint Start { get; }
    internal int Size => _bytes.Length;

    /// <inheritdoc />
    public override bool Matches(long address) {
        long index = address - Start;
        if (!base.Matches(address) || (ulong)index >= (ulong)Size) {
            return false;
        }
        _bytes[index] = _memory.CurrentlyWritingByte;
        if (_written[index]) {
            return false;
        }
        _written[index] = true;
        if (++_count != Size) {
            return false;
        }
        Reset();
        return true;
    }

    internal void Reset() {
        Array.Clear(_written);
        _count = 0;
    }
}
