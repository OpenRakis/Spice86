namespace Spice86.Core.Emulator.CPU.InterruptDelivery;

/// <summary>
///     A hardware interrupt request at a delivery point, held or delivered.
/// </summary>
/// <param name="Irq">IRQ line in the range 0 to 15. Lines 8 to 15 belong to the secondary controller.</param>
/// <param name="VectorNumber">Interrupt vector the request is delivered through.</param>
/// <param name="Point">Where and when the CPU asked for the request.</param>
public readonly record struct HardwareInterruptRequest(byte Irq, byte VectorNumber, InterruptDeliveryPoint Point);
