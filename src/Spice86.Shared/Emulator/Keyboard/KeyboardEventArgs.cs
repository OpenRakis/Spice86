namespace Spice86.Shared.Emulator.Keyboard;

using Spice86.Shared.Interfaces;

/// <summary>
/// EventArgs for when a keyboard key is down or up.
/// </summary>
/// <param name="Key">The Key pressed or released. Enum taken from Avalonia.</param>
/// <param name="IsPressed">Whether the key is up or down.</param>
public readonly record struct KeyboardEventArgs(PhysicalKey Key, bool IsPressed) : IInputEvent {
    /// <summary>
    /// Static property representing an empty KeyboardEventArgs instance.
    /// </summary>
    public static KeyboardEventArgs None { get; } = new(PhysicalKey.None, false);
}