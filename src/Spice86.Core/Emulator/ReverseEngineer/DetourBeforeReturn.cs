namespace Spice86.Core.Emulator.ReverseEngineer;

using Spice86.Shared.Emulator.Memory;

/// <summary>
/// A detour before return: the call has not returned yet, and may never return, but its work goes on in
/// another generated entry, which runs as part of the call. For example a handler that reaches its
/// <c>iret</c> through <c>push epilogue; ret</c>, or DOS terminating a batch program and resuming the
/// next one at its entry.
/// </summary>
/// <param name="Address">The address control was observed to reach while the call's frame was open.</param>
/// <param name="Entry">The generated entry that runs when control reaches <see cref="Address"/>.</param>
public readonly record struct DetourBeforeReturn(SegmentedAddress Address, Func<int, Action> Entry);
