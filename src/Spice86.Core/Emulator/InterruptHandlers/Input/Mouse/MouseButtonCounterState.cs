namespace Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;

using Spice86.Core.Emulator.Memory.Indexable;

using Spice86.Shared.Emulator.Memory;

/// <summary>
///     Press or release counter of one mouse button, as the CuteMouse driver lays it out in its save
///     area: Count, LastY (lastrow) and LastX (lastcol), each a 16-bit field. The view reads and
///     writes the store directly; there is no separate in-memory representation. Field offsets wrap
///     within the base segment, like the 16-bit register arithmetic of CuteMouse.
/// </summary>
public readonly struct MouseButtonCounterState {
    private readonly IIndexable _memory;
    private readonly SegmentedAddress _baseAddress;

    /// <summary>
    ///     Offset of the Count field within the buffer entry.
    /// </summary>
    internal const uint CountOffset = 0;

    /// <summary>
    ///     Offset of the LastY field within the buffer entry: CuteMouse calls it lastrow.
    /// </summary>
    internal const uint LastYOffset = 2;

    /// <summary>
    ///     Offset of the LastX field within the buffer entry: CuteMouse calls it lastcol.
    /// </summary>
    internal const uint LastXOffset = 4;

    /// <summary>
    ///     Creates a view of the counter stored at the given address.
    /// </summary>
    /// <param name="memory">The memory the counter lives in.</param>
    /// <param name="baseAddress">Segmented address of the Count field.</param>
    internal MouseButtonCounterState(IIndexable memory, SegmentedAddress baseAddress) {
        _memory = memory;
        _baseAddress = baseAddress;
    }

    /// <summary>
    ///     Number of presses or releases since the counter was last read.
    /// </summary>
    public ushort Count {
        get => _memory.UInt16[_baseAddress.Segment, (ushort)(_baseAddress.Offset + CountOffset)];
        set => _memory.UInt16[_baseAddress.Segment, (ushort)(_baseAddress.Offset + CountOffset)] = value;
    }

    /// <summary>
    ///     Vertical position of the last press or release.
    /// </summary>
    public ushort LastY {
        get => _memory.UInt16[_baseAddress.Segment, (ushort)(_baseAddress.Offset + LastYOffset)];
        set => _memory.UInt16[_baseAddress.Segment, (ushort)(_baseAddress.Offset + LastYOffset)] = value;
    }

    /// <summary>
    ///     Horizontal position of the last press or release.
    /// </summary>
    public ushort LastX {
        get => _memory.UInt16[_baseAddress.Segment, (ushort)(_baseAddress.Offset + LastXOffset)];
        set => _memory.UInt16[_baseAddress.Segment, (ushort)(_baseAddress.Offset + LastXOffset)] = value;
    }

    /// <summary>
    ///     Two views of a counter are equal when the three fields they read are equal, whatever
    ///     memory holds them.
    /// </summary>
    public bool Equals(MouseButtonCounterState other) =>
        Count == other.Count && LastY == other.LastY && LastX == other.LastX;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is MouseButtonCounterState other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Count, LastY, LastX);
}
