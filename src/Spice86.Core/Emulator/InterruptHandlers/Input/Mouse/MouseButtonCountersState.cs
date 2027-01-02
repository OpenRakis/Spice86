namespace Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;

using Spice86.Core.Emulator.Memory.Indexable;

using Spice86.Shared.Emulator.Memory;

/// <summary>
///     Press or release counters of the three mouse buttons, as the CuteMouse driver lays them out in
///     its save area: Left at +0x00, Right at +0x06 and Middle at +0x0C within the region, each a
///     six-byte BUTTLASTSTATE entry. The view reads and writes the store directly; there is no separate
///     in-memory representation.
/// </summary>
public readonly struct MouseButtonCountersState {
    private readonly MouseButtonCounterState _left;
    private readonly MouseButtonCounterState _right;
    private readonly MouseButtonCounterState _middle;

    /// <summary>
    ///     Offset of the left button entry within the region.
    /// </summary>
    internal const uint LeftOffset = 0x00;

    /// <summary>
    ///     Offset of the right button entry within the region.
    /// </summary>
    internal const uint RightOffset = 0x06;

    /// <summary>
    ///     Offset of the middle button entry within the region.
    /// </summary>
    internal const uint MiddleOffset = 0x0C;

    /// <summary>
    ///     Creates a view of the three counters stored at the given address.
    /// </summary>
    /// <param name="memory">The memory the counters live in.</param>
    /// <param name="baseAddress">Segmented address of the first counter entry.</param>
    internal MouseButtonCountersState(IIndexable memory, SegmentedAddress baseAddress) {
        _left = new MouseButtonCounterState(memory, new(baseAddress.Segment, (ushort)(baseAddress.Offset + LeftOffset)));
        _right = new MouseButtonCounterState(memory, new(baseAddress.Segment, (ushort)(baseAddress.Offset + RightOffset)));
        _middle = new MouseButtonCounterState(memory, new(baseAddress.Segment, (ushort)(baseAddress.Offset + MiddleOffset)));
    }

    /// <summary>
    ///     Counter of the left button.
    /// </summary>
    public MouseButtonCounterState Left => _left;

    /// <summary>
    ///     Counter of the right button.
    /// </summary>
    public MouseButtonCounterState Right => _right;

    /// <summary>
    ///     Counter of the middle button.
    /// </summary>
    public MouseButtonCounterState Middle => _middle;

    /// <summary>
    ///     Zeroes the counter, last position and next position of the three entries.
    /// </summary>
    internal void Clear() {
        foreach (MouseButtonCounterState counter in new[] { _left, _right, _middle }) {
            counter.Count = 0;
            counter.LastY = 0;
            counter.LastX = 0;
        }
    }

    /// <summary>
    ///     Two views of the three counters are equal when the three entries they read are equal,
    ///     whatever memory holds them.
    /// </summary>
    public bool Equals(MouseButtonCountersState other) =>
        Left.Equals(other.Left) && Right.Equals(other.Right) && Middle.Equals(other.Middle);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is MouseButtonCountersState other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Left, Right, Middle);
}
