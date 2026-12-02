namespace Spice86.Core.Emulator.VM;

using Spice86.Shared.Interfaces;

/// <summary>
/// Keyboard events delivered to emulated keyboard devices, including reconciliation of all held keys.
/// </summary>
public interface IKeyboardInputEvents : IGuiKeyboardEvents {
    /// <summary>Raised when all held keys must be released.</summary>
    event EventHandler? AllKeysReleased;
}
