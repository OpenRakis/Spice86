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
/// Checks <see cref="InterruptDeliveryHold.Deliver" />, the delivery point observer and the delivery observer on a
/// controller pair with no machine around it, for the cases the <c>tickwait</c> replay does not reach.
/// </summary>
public sealed class HardwareInterruptGateReplayTests {
    private const byte TimerVector = 0x08;
    private const byte KeyboardVector = 0x09;

    private readonly State _state;
    private readonly DualPic _pic;
    private readonly InterruptVectorTable _interruptVectorTable;
    private readonly HardwareInterruptGate _gate;
    private readonly List<HardwareInterruptDelivery> _delivered = new();

    public HardwareInterruptGateReplayTests() {
        ILogger logger = Substitute.For<ILogger>();
        _state = new State(CpuModel.INTEL_80286);
        IOPortDispatcher ioPortDispatcher = new(new AddressReadWriteBreakpoints(), _state, logger, false);
        _pic = new DualPic(ioPortDispatcher, _state, logger, false);
        _interruptVectorTable = new InterruptVectorTable(new ByteArrayReaderWriter(new byte[0x400]));
        _gate = new HardwareInterruptGate(_pic, _state, _interruptVectorTable);
        _gate.InterruptDelivered += _delivered.Add;
    }

    [Fact]
    public void DeliveryWithoutHoldIsReportedWithLineVectorCyclesAndAddress() {
        // Arrange
        _state.CS = 0x1234;
        _state.IP = 0x0056;
        _state.Cycles = 789;
        _pic.ActivateIrq(0);

        // Act
        byte? vector = _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert
        vector.Should().Be(TimerVector);
        _delivered.Select(delivery => delivery.Request).Should().Equal(
            new HardwareInterruptRequest(0, TimerVector,
                new InterruptDeliveryPoint(789, new SegmentedAddress(0x1234, 0x0056))));
    }

    [Fact]
    public void EverySubscriberIsToldAboutADeliveryWithItsHandler() {
        // Arrange
        List<HardwareInterruptDelivery> second = new();
        _gate.InterruptDelivered += second.Add;
        _interruptVectorTable[TimerVector] = new SegmentedAddress(0xF000, 0xFEA5);
        _state.Cycles = 789;
        _pic.ActivateIrq(0);

        // Act
        byte? vector = _gate.AcceptInterrupt(new SegmentedAddress(0x1234, 0x0056));

        // Assert
        vector.Should().Be(TimerVector);
        HardwareInterruptDelivery expected = new(
            new HardwareInterruptRequest(0, TimerVector, new InterruptDeliveryPoint(789, new SegmentedAddress(0x1234, 0x0056))),
            new SegmentedAddress(0xF000, 0xFEA5));
        _delivered.Should().Equal(expected);
        second.Should().Equal(expected);
    }

    [Fact]
    public void DeliverOutsideTheObserverIsTakenAtTheNextPoint() {
        // Arrange
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        hold.Deliver(0);

        // Act
        byte? vector = _gate.AcceptInterrupt(new SegmentedAddress(0x1000, 0x0020));

        // Assert: the address given by generated code is reported, and the line delivers once
        vector.Should().Be(TimerVector);
        _delivered.Select(delivery => delivery.Request).Should().Equal(
            new HardwareInterruptRequest(0, TimerVector,
                new InterruptDeliveryPoint(0, new SegmentedAddress(0x1000, 0x0020))));
        _pic.AcknowledgeInterrupt(0);
        _pic.ActivateIrq(0);
        _gate.AcceptInterrupt(_state.IpSegmentedAddress).Should().BeNull();
        hold.HeldDeliveries.Should().ContainSingle();
    }

    [Fact]
    public void MaskedLineLetThroughWaitsUntilUnmasked() {
        // Arrange
        _pic.SetIrqMask(0, true);
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        hold.Deliver(0);

        // Act
        byte? whileMasked = _gate.AcceptInterrupt(_state.IpSegmentedAddress);
        _pic.SetIrqMask(0, false);
        byte? afterUnmask = _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert
        whileMasked.Should().BeNull();
        afterUnmask.Should().Be(TimerVector);
    }

    [Fact]
    public void HeldHigherPriorityRequestComesBeforeALowerLineLetThrough() {
        // Arrange: IRQ 0 is latched and held, IRQ 1 is let through
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        _pic.ActivateIrq(0);
        hold.Deliver(1);

        // Act
        byte? blocked = _gate.AcceptInterrupt(_state.IpSegmentedAddress);
        hold.Deliver(0);
        byte? first = _gate.AcceptInterrupt(_state.IpSegmentedAddress);
        _pic.AcknowledgeInterrupt(0);
        byte? second = _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert: the held IRQ 0 is listed and blocks IRQ 1 until it is let through and served
        blocked.Should().BeNull();
        hold.HeldDeliveries.Select(delivery => delivery.Irq).Should().Equal((byte)0);
        first.Should().Be(TimerVector);
        second.Should().Be(KeyboardVector);
    }

    [Fact]
    public void SecondaryLineLetThroughIsReportedWithItsOwnLine() {
        // Arrange
        _pic.SetIrqMask(10, false);
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        hold.Deliver(10);

        // Act
        byte? vector = _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert
        vector.Should().Be(0x72);
        HardwareInterruptDelivery delivery = _delivered.Should().ContainSingle().Which;
        delivery.Request.Irq.Should().Be(10);
        delivery.Request.VectorNumber.Should().Be(0x72);
    }

    [Fact]
    public void PointObserverIsAskedWithNothingLatchedUntilItsHoldEnds() {
        // Arrange
        IInterruptDeliveryPointObserver pointObserver = Substitute.For<IInterruptDeliveryPointObserver>();

        // Act
        InterruptDeliveryHold releasedHold;
        byte? whileHeld;
        using (InterruptDeliveryHold hold = _gate.HoldDelivery(pointObserver)) {
            releasedHold = hold;
            whileHeld = _gate.AcceptInterrupt(new SegmentedAddress(0x1000, 0x0020));
        }
        byte? afterRelease = _gate.AcceptInterrupt(new SegmentedAddress(0x1000, 0x0020));

        // Assert
        whileHeld.Should().BeNull();
        afterRelease.Should().BeNull();
        pointObserver.Received(1).OnDeliveryPoint(releasedHold,
            new InterruptDeliveryPoint(0, new SegmentedAddress(0x1000, 0x0020)));
    }

    [Fact]
    public void LineLetThroughAndNotDeliveredIsForgottenWhenTheLastHoldEnds() {
        // Arrange: IRQ 1 is let through while masked, and the hold ends before it is unmasked
        _pic.SetIrqMask(1, true);
        using (InterruptDeliveryHold hold = _gate.HoldDelivery()) {
            hold.Deliver(1);
        }
        using InterruptDeliveryHold nextHold = _gate.HoldDelivery();
        _pic.SetIrqMask(1, false);

        // Act
        byte? vector = _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert: the next hold holds the request IRQ 1 still has latched
        vector.Should().BeNull();
        nextHold.HeldDeliveries.Should().ContainSingle();
    }

    [Fact]
    public void RestoreStateForgetsLinesLetThrough() {
        // Arrange: IRQ 1 is let through while masked, then the controllers go back to a state captured before
        _pic.SetIrqMask(1, true);
        DualPicState beforeDeliver = _pic.CaptureState();
        using InterruptDeliveryHold hold = _gate.HoldDelivery();
        hold.Deliver(1);
        _pic.RestoreState(beforeDeliver);
        _pic.ActivateIrq(1);
        _pic.SetIrqMask(1, false);

        // Act
        byte? vector = _gate.AcceptInterrupt(_state.IpSegmentedAddress);

        // Assert: the new request on IRQ 1 is held like any other
        vector.Should().BeNull();
        hold.HeldDeliveries.Select(delivery => delivery.Irq).Should().Equal((byte)1);
    }

    [Fact]
    public void DeliverOnAReleasedHoldThrows() {
        // Arrange
        InterruptDeliveryHold hold = _gate.HoldDelivery();
        hold.Dispose();

        // Act
        Action deliver = () => hold.Deliver(0);

        // Assert
        deliver.Should().Throw<ObjectDisposedException>();
    }
}
