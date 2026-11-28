namespace Spice86.Core.Emulator.CPU.InterruptDelivery;

using Spice86.Shared.Emulator.Memory;

/// <summary>
///     A hardware interrupt the CPU takes. <see cref="Handler" /> is the IVT entry of the vector when the CPU takes it.
/// </summary>
/// <param name="Request">Request the CPU takes.</param>
/// <param name="Handler">Handler address read from the interrupt vector table.</param>
public readonly record struct HardwareInterruptDelivery(HardwareInterruptRequest Request, SegmentedAddress Handler);
