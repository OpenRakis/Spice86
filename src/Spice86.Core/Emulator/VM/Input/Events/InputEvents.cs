namespace Spice86.Core.Emulator.VM.Input.Events;

using Spice86.Shared.Interfaces;

/// <summary>A request to release all currently held keys.</summary>
public sealed record ReleaseAllKeysInput : IInputEvent;

/// <summary>A request to change the emulated clock time multiplier.</summary>
public sealed record TimeMultiplierInput(double Multiplier) : IInputEvent;
