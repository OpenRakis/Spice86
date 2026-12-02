namespace Spice86.Core.Emulator.VM.Input.Events;

using Spice86.Shared.Emulator.Keyboard;
using Spice86.Shared.Emulator.Mouse;

/// <summary>Base record for host input actions queued through <see cref="InputEventHub"/>.</summary>
public abstract record InputEvent;

/// <summary>A host keyboard press or release event.</summary>
public sealed record KeyboardInput(KeyboardEventArgs Args) : InputEvent;

/// <summary>A host mouse move event.</summary>
public sealed record MouseMoveInput(MouseMoveEventArgs Args) : InputEvent;

/// <summary>A host mouse button press or release event.</summary>
public sealed record MouseButtonInput(MouseButtonEventArgs Args) : InputEvent;

/// <summary>A request to release all currently held keys.</summary>
public sealed record ReleaseAllKeysInput : InputEvent;

/// <summary>A request to change the emulated clock time multiplier.</summary>
public sealed record TimeMultiplierInput(double Multiplier) : InputEvent;
