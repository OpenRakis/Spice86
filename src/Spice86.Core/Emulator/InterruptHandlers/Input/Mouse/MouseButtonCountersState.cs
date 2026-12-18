namespace Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;

using Spice86.Core.Emulator.Memory.Indexable;

/// <summary>
///     Press or release counters of the three mouse buttons, as the driver state buffer lays them out:
///     Left at +0x00, Right at +0x06 and Middle at +0x0C, each a six-byte entry.
/// </summary>
/// <param name="Left">Counter of the left button.</param>
/// <param name="Right">Counter of the right button.</param>
/// <param name="Middle">Counter of the middle button.</param>
public readonly record struct MouseButtonCountersState(
    MouseButtonCounterState Left,
    MouseButtonCounterState Right,
    MouseButtonCounterState Middle) {
    /// <summary>
    ///     Offset of the left button entry within the buffer region.
    /// </summary>
    internal const uint LeftOffset = 0x00;

    /// <summary>
    ///     Offset of the right button entry within the buffer region.
    /// </summary>
    internal const uint RightOffset = 0x06;

    /// <summary>
    ///     Offset of the middle button entry within the buffer region.
    /// </summary>
    internal const uint MiddleOffset = 0x0C;

    /// <summary>
    ///     Reads the three counters from the buffer at the given address.
    /// </summary>
    /// <param name="memory">The memory the buffer lives in.</param>
    /// <param name="address">Address of the first counter entry.</param>
    /// <returns>The counters stored at the address.</returns>
    internal static MouseButtonCountersState ReadFrom(IIndexable memory, uint address) => new(
        ReadCounter(memory, address + LeftOffset),
        ReadCounter(memory, address + RightOffset),
        ReadCounter(memory, address + MiddleOffset));

    /// <summary>
    ///     Writes the three counters to the buffer at the given address.
    /// </summary>
    /// <param name="memory">The memory the buffer lives in.</param>
    /// <param name="address">Address of the first counter entry.</param>
    internal void WriteTo(IIndexable memory, uint address) {
        WriteCounter(memory, address + LeftOffset, Left);
        WriteCounter(memory, address + RightOffset, Right);
        WriteCounter(memory, address + MiddleOffset, Middle);
    }

    private static MouseButtonCounterState ReadCounter(IIndexable memory, uint address) => new(
        memory.UInt16[address + MouseButtonCounterState.CountOffset],
        memory.UInt16[address + MouseButtonCounterState.LastXOffset],
        memory.UInt16[address + MouseButtonCounterState.LastYOffset]);

    private static void WriteCounter(IIndexable memory, uint address, MouseButtonCounterState counter) {
        memory.UInt16[address + MouseButtonCounterState.CountOffset] = counter.Count;
        memory.UInt16[address + MouseButtonCounterState.LastXOffset] = counter.LastX;
        memory.UInt16[address + MouseButtonCounterState.LastYOffset] = counter.LastY;
    }
}
