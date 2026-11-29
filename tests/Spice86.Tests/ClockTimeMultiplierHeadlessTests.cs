namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.Emulator.VM;

using Xunit;

/// <summary>
/// A headless run must apply <c>Configuration.TimeMultiplier</c> to the emulated clock: with a
/// multiplier of 2, emulated time advances twice as fast per CPU cycle, so the PIT channel 0
/// interrupt fires in half the cycles. The machine is stepped by hand, one millisecond per CPU
/// cycle at multiplier 1, so the measurement is exact.
/// </summary>
public sealed class ClockTimeMultiplierHeadlessTests {
    private const ushort PitChannel0DataPort = 0x40;
    private const ushort PitControlPort = 0x43;
    private const ushort PicMasterMaskPort = 0x21;
    private const byte Channel0Mode0LoHi = 0x30;
    private const byte UnmaskIrq0 = 0xFE;
    private const int MaxSteps = 200;

    [Fact]
    public void PitIrq0FiresInHalfTheCyclesWithTimeMultiplier2() {
        long cyclesAtMultiplier1 = MeasureCyclesToFirstIrq0(1);
        long cyclesAtMultiplier2 = MeasureCyclesToFirstIrq0(2);

        cyclesAtMultiplier1.Should().BePositive("the PIT IRQ must fire in the reference run");
        ((double)cyclesAtMultiplier1 / cyclesAtMultiplier2).Should().BeApproximately(2.0, 0.05,
            "emulated time must advance twice as fast per cycle at multiplier 2");
    }

    private static long MeasureCyclesToFirstIrq0(double timeMultiplier) {
        using Spice86Creator creator = new("externalint", instructionTimeScale: 1000, timeMultiplier: timeMultiplier);
        using Spice86DependencyInjection di = creator.Create();
        Machine machine = di.Machine;

        // Channel 0 in mode 0 (interrupt on terminal count) with the full divisor: one interrupt
        // at about 54.9 emulated milliseconds.
        machine.IoPortDispatcher.WriteByte(PitControlPort, Channel0Mode0LoHi);
        machine.IoPortDispatcher.WriteByte(PitChannel0DataPort, 0xFF);
        machine.IoPortDispatcher.WriteByte(PitChannel0DataPort, 0xFF);
        machine.IoPortDispatcher.WriteByte(PicMasterMaskPort, UnmaskIrq0);

        for (int step = 0; step < MaxSteps; step++) {
            machine.CpuState.Cycles++;
            machine.EmulationLoopScheduler.ProcessEvents();
            (byte Irq, byte VectorNumber)? next = machine.DualPic.PeekNextRequest();
            if (next is { Irq: 0 }) {
                return machine.CpuState.Cycles;
            }
        }
        return 0;
    }
}
