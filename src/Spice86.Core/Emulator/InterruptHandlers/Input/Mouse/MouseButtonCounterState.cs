namespace Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;

/// <summary>
///     Press or release counter of one mouse button, as INT 33h functions 05h and 06h report it and as the
///     driver state buffer lays it out: Count, LastX and LastY, each a 16-bit field.
/// </summary>
/// <param name="Count">Number of presses or releases since the counter was last read.</param>
/// <param name="LastX">Horizontal position of the last press or release.</param>
/// <param name="LastY">Vertical position of the last press or release.</param>
public readonly record struct MouseButtonCounterState(ushort Count, ushort LastX, ushort LastY) {
    /// <summary>
    ///     Offset of the Count field within the buffer entry.
    /// </summary>
    internal const uint CountOffset = 0;

    /// <summary>
    ///     Offset of the LastX field within the buffer entry.
    /// </summary>
    internal const uint LastXOffset = 2;

    /// <summary>
    ///     Offset of the LastY field within the buffer entry.
    /// </summary>
    internal const uint LastYOffset = 4;
}
