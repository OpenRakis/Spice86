namespace Spice86.Core.Emulator.VM.Breakpoint;

using Spice86.Core.Emulator.Memory;
using Spice86.Shared.Emulator.VM.Breakpoint;

/// <summary>
/// Tracks the writes of one little-endian value of 1 to 4 bytes and reports the value once every
/// byte has been written at least once since the last completion. The completion event fires
/// inside the write of the last missing byte, before that byte lands in memory: the callback must
/// not read or decode memory, only record the value.
/// </summary>
internal sealed class MultiByteWriteBreakpoint : IDisposable {
    private readonly IMemory _memory;
    private readonly AddressReadWriteBreakpoints _breakpoints;
    private readonly uint _start;
    private readonly int _size;
    private readonly Action<uint> _onWritten;
    private readonly MultiAddressBreakPoint _armed;
    private uint _value;
    private int _written;

    /// <summary>Creates the tracker and registers a write breakpoint on every byte of
    /// [<paramref name="start"/>, <paramref name="start"/> + <paramref name="size"/>).</summary>
    /// <exception cref="ArgumentOutOfRangeException">The size is not between 1 and 4, or the range overflows.</exception>
    internal MultiByteWriteBreakpoint(IMemory memory, AddressReadWriteBreakpoints breakpoints,
        uint start, int size, Action<uint> onWritten) {
        if (size < 1 || size > 4) {
            throw new ArgumentOutOfRangeException(nameof(size), size, "A tracked value is 1 to 4 bytes.");
        }
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, uint.MaxValue - (uint)size + 1);
        _memory = memory;
        _breakpoints = breakpoints;
        _start = start;
        _size = size;
        _onWritten = onWritten;
        _armed = new MultiAddressBreakPoint(BreakPointType.MEMORY_WRITE, OnByteWrite);
        for (int i = 0; i < size; i++) {
            _breakpoints.ToggleBreakPointAt(_armed, AddressOperation.WRITE, start + (uint)i, true);
        }
    }

    private void OnByteWrite(BreakPoint breakPoint, long address) {
        int shift = (int)(address - _start) * 8;
        _value = (_value & ~(0xFFu << shift)) | ((uint)_memory.CurrentlyWritingByte << shift);
        _written |= 1 << (shift / 8);
        if (_written == (1 << _size) - 1) {
            _written = 0;
            _onWritten(_value);
        }
    }

    /// <summary>Drops the partially accumulated write mask and value, so a completion in progress
    /// never evaluates: the next completion needs every byte written again.</summary>
    internal void Reset() {
        _written = 0;
        _value = 0;
    }

    /// <summary>Unregisters the write breakpoint from every tracked byte.</summary>
    public void Dispose() {
        for (int i = 0; i < _size; i++) {
            _breakpoints.ToggleBreakPointAt(_armed, AddressOperation.WRITE, _start + (uint)i, false);
        }
    }
}
