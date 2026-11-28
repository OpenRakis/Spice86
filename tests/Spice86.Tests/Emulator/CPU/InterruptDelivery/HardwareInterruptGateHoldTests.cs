namespace Spice86.Tests.Emulator.CPU.InterruptDelivery;

using FluentAssertions;

using NSubstitute;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.InterruptDelivery;
using Spice86.Core.Emulator.Devices.ExternalInput;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.Memory.ReaderWriter;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Memory;

using Xunit;

/// <summary>
/// Checks <see cref="HardwareInterruptGate.HoldDelivery" /> on a controller pair with no machine around it.
/// </summary>
public sealed class HardwareInterruptGateHoldTests {
    private const byte TimerVector = 0x08;
    private const byte KeyboardVector = 0x09;

    private readonly State _state;
    private readonly DualPic _pic;
    private readonly InterruptVectorTable _interruptVectorTable;
    private readonly HardwareInterruptGate _gate;

    public HardwareInterruptGateHoldTests() {
        ILogger logger = Substitute.For<ILogger>();
        _state = new State(CpuModel.INTEL_80286);
        IOPortDispatcher ioPortDispatcher = new(new AddressReadWriteBreakpoints(), _state, logger, false);
        _pic = new DualPic(ioPortDispatcher, _state, logger, false);
        _interruptVectorTable = new InterruptVectorTable(new ByteArrayReaderWriter(new byte[0x400]));
        _gate = new HardwareInterruptGate(_pic, _state, _interruptVectorTable);
    }

    [Fact]
    public void DeliveryIsNotHeldByDefault() {
        // Act
        _pic.ActivateIrq(0);
        byte? vector = _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert
        _gate.IsDeliveryHeld.Should().BeFalse();
        vector.Should().Be(TimerVector);
    }

    [Fact]
    public void PicAcknowledgeIgnoresAGateHold() {
        // Arrange
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        _pic.ActivateIrq(0);

        // Act
        (byte Irq, byte VectorNumber)? acknowledged = _pic.ComputeVectorNumber();

        // Assert: holding is the CPU side's job; the PIC acknowledges as the hardware does
        acknowledged.Should().Be(((byte)0, TimerVector));
        hold.HeldDeliveries.Should().BeEmpty();
    }

    [Fact]
    public void HeldRequestIsNotDeliveredAndStaysLatched() {
        // Arrange
        PicSnapshot before = _pic.GetPicSnapshot(DualPic.PicController.Primary);
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        _pic.ActivateIrq(0);

        // Act
        byte? vector = _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert: nothing was delivered, the request is still latched and nothing went in service
        vector.Should().BeNull();
        hold.IsReleased.Should().BeFalse();
        _gate.IsDeliveryHeld.Should().BeTrue();
        _pic.IrqCheck.Should().BeTrue();
        PicSnapshot after = _pic.GetPicSnapshot(DualPic.PicController.Primary);
        after.Should().Be(before with { InterruptRequestRegister = 0x01 });
    }

    [Fact]
    public void HeldRequestIsListedWithLineVectorCyclesAndAddress() {
        // Arrange
        _state.CS = 0x1234;
        _state.IP = 0x0056;
        _state.Cycles = 789;
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        _pic.ActivateIrq(0);

        // Act
        _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert
        hold.HeldDeliveries.Should().Equal(
            new HardwareInterruptRequest(0, TimerVector,
                new InterruptDeliveryPoint(789, new SegmentedAddress(0x1234, 0x0056))));
    }

    [Fact]
    public void RequestIsListedOnceWhileItStaysLatched() {
        // Arrange
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        _pic.ActivateIrq(0);

        // Act: the CPU asks once per instruction
        for (int i = 0; i < 5; i++) {
            _state.Cycles++;
            _gate.AcceptInterrupt(_state.IpSegmentedAddress);
        }

        // Assert: one entry, from the first time the CPU asked
        hold.HeldDeliveries.Should().ContainSingle();
        hold.HeldDeliveries[0].Point.Cycles.Should().Be(1);
    }

    [Fact]
    public void LineLoweredAndRaisedAgainIsListedAgain() {
        // Arrange
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        _pic.ActivateIrq(0);
        _gate.AcceptInterrupt(_state.IpSegmentedAddress);
        _pic.DeactivateIrq(0);
        _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Act
        _pic.ActivateIrq(0);
        _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert
        hold.HeldDeliveries.Should().HaveCount(2);
    }

    [Fact]
    public void NothingIsListedWhenNoRequestIsPending() {
        // Arrange
        using InterruptDeliveryHold hold = _gate.HoldDelivery();

        // Act
        byte? vector = _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert
        vector.Should().BeNull();
        hold.HeldDeliveries.Should().BeEmpty();
    }

    [Fact]
    public void MaskedRequestIsNotListed() {
        // Arrange
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        _pic.SetIrqMask(0, true);
        _pic.ActivateIrq(0);

        // Act
        _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert
        hold.HeldDeliveries.Should().BeEmpty();
    }

    [Fact]
    public void SecondaryControllerRequestIsListedWithItsOwnLine() {
        // Arrange
        _pic.SetIrqMask(10, false);
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        _pic.ActivateIrq(10);

        // Act
        _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert
        hold.HeldDeliveries.Should().ContainSingle();
        hold.HeldDeliveries[0].Irq.Should().Be(10);
        hold.HeldDeliveries[0].VectorNumber.Should().Be(0x72);
    }

    [Fact]
    public void HigherPriorityRequestRaisedLaterIsListedAfterTheFirst() {
        // Arrange
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        _pic.ActivateIrq(1);
        _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Act
        _pic.ActivateIrq(0);
        _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert
        hold.HeldDeliveries.Select(delivery => delivery.VectorNumber).Should().Equal(KeyboardVector, TimerVector);
    }

    [Fact]
    public void HeldRequestIsDeliveredAfterRelease() {
        // Arrange
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        _pic.ActivateIrq(0);
        _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Act
        hold.Dispose();
        byte? vector = _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert
        hold.IsReleased.Should().BeTrue();
        _gate.IsDeliveryHeld.Should().BeFalse();
        vector.Should().Be(TimerVector);
        hold.HeldDeliveries.Should().ContainSingle();
    }

    [Fact]
    public void DeliveryStaysHeldUntilTheLastHoldIsReleased() {
        // Arrange
        using InterruptDeliveryHold outer = _gate.HoldDelivery();
        using InterruptDeliveryHold inner = _gate.HoldDelivery();
        _pic.ActivateIrq(0);

        // Act
        inner.Dispose();
        inner.Dispose();
        byte? heldVector = _gate.AcceptInterrupt(_state.IpSegmentedAddress);
        outer.Dispose();
        byte? deliveredVector = _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert: releasing the inner hold twice did not release the outer one
        heldVector.Should().BeNull();
        deliveredVector.Should().Be(TimerVector);
        outer.HeldDeliveries.Should().ContainSingle();
        inner.HeldDeliveries.Should().BeEmpty();
    }

    [Fact]
    public void HoldCreatedWhileAnOuterHoldListedTheRequestListsItToo() {
        // Arrange: the outer hold has listed a request that stays latched
        using InterruptDeliveryHold outer = _gate.HoldDelivery();
        _pic.ActivateIrq(0);
        _state.Cycles = 10;
        _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Act
        using InterruptDeliveryHold inner = _gate.HoldDelivery();
        _state.Cycles = 20;
        _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert: each hold lists the request once, from the first time the CPU asked under it
        outer.HeldDeliveries.Should().ContainSingle().Which.Point.Cycles.Should().Be(10);
        inner.HeldDeliveries.Should().ContainSingle().Which.Point.Cycles.Should().Be(20);
    }

    [Fact]
    public void EntriesPastTheLimitAreCounted() {
        // Arrange
        using InterruptDeliveryHold hold = _gate.HoldDelivery();

        // Act: each round lowers the line, lets the controller see it, and raises it again
        for (int i = 0; i < InterruptDeliveryHold.MaxRecordedDeliveries + 3; i++) {
            _pic.ActivateIrq(0);
            _gate.AcceptInterrupt(_state.IpSegmentedAddress);
            _pic.DeactivateIrq(0);
            _gate.AcceptInterrupt(_state.IpSegmentedAddress);
        }

        // Assert
        hold.HeldDeliveries.Should().HaveCount(InterruptDeliveryHold.MaxRecordedDeliveries);
        hold.DroppedDeliveryCount.Should().Be(3);
    }
}
