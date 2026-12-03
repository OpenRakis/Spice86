namespace Spice86.Core.Emulator.VM.Input.Recording;

using Spice86.Shared.Interfaces;

/// <summary>One recorded host input event with the cycle count and emulated time at which it was applied.</summary>
public sealed record RecordedInputEvent(long Cycle, double TimeMs, IInputEvent Event);
