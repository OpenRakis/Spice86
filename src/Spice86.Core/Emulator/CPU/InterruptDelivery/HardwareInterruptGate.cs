namespace Spice86.Core.Emulator.CPU.InterruptDelivery;

using Spice86.Core.Emulator.Devices.ExternalInput;
using Spice86.Shared.Emulator.Memory;

using System.Runtime.CompilerServices;

/// <summary>
///     CPU-side gate that accepts hardware interrupts chosen by the interrupt controllers and owns delivery holds.
/// </summary>
public sealed class HardwareInterruptGate {
    private const byte MaxIrq = 15;

    private readonly DualPic _dualPic;
    private readonly State _state;
    private readonly InterruptVectorTable _interruptVectorTable;
    private readonly List<InterruptDeliveryHold> _holds = new();
    private int _holdsWithPointObserver;

    // One bit per IRQ line (0 to 15) that InterruptDeliveryHold.Deliver let through the active holds.
    private ushort _linesLetThrough;

    /// <summary>
    ///     Initializes a gate over the given controllers, CPU state and interrupt vector table.
    /// </summary>
    /// <param name="dualPic">Controllers that choose the next request.</param>
    /// <param name="state">CPU state providing the cycle counter.</param>
    /// <param name="interruptVectorTable">Interrupt vector table providing handler addresses.</param>
    public HardwareInterruptGate(DualPic dualPic, State state, InterruptVectorTable interruptVectorTable) {
        _dualPic = dualPic;
        _state = state;
        _interruptVectorTable = interruptVectorTable;
        dualPic.IrqDeactivated += ForgetListedLine;
        dualPic.StateRestored += ForgetLinesLetThrough;
    }

    /// <summary>
    ///     Gets a value indicating whether at least one hold created by <see cref="HoldDelivery" /> is active.
    /// </summary>
    public bool IsDeliveryHeld => _holds.Count != 0;

    /// <summary>
    ///     Gets a value indicating whether the CPU must ask for a hardware interrupt at its next delivery point.
    /// </summary>
    public bool MustAsk {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _dualPic.IrqCheck || _holdsWithPointObserver != 0;
    }

    /// <summary>
    ///     Raised once per interrupt the CPU takes, held or not, before the CPU pushes the frame.
    /// </summary>
    public event Action<HardwareInterruptDelivery>? InterruptDelivered;

    /// <summary>
    ///     Accepts the next interrupt request if one can be delivered at <paramref name="resumeAddress" />.
    /// </summary>
    /// <param name="resumeAddress">CS:IP the code resumes at when no interrupt is delivered.</param>
    /// <returns>The vector number, or <see langword="null" /> if none is pending or delivery is held.</returns>
    public byte? AcceptInterrupt(SegmentedAddress resumeAddress) {
        if (_holds.Count == 0) {
            return Acknowledge(resumeAddress);
        }

        InterruptDeliveryPoint point = new(_state.Cycles, resumeAddress);
        NotifyDeliveryPoint(point);
        if (!_dualPic.IrqCheck) {
            return null;
        }

        if (_dualPic.PeekNextRequest() is { } next && (_linesLetThrough & (1 << next.Irq)) != 0) {
            return Acknowledge(resumeAddress);
        }

        RecordHeldDelivery(point);
        return null;
    }

    private byte? Acknowledge(SegmentedAddress resumeAddress) {
        if (_dualPic.ComputeVectorNumber() is not { } acknowledged) {
            return null;
        }

        _linesLetThrough &= (ushort)~(1 << acknowledged.Irq);
        HardwareInterruptRequest request = new(acknowledged.Irq, acknowledged.VectorNumber,
            new InterruptDeliveryPoint(_state.Cycles, resumeAddress));
        InterruptDelivered?.Invoke(new HardwareInterruptDelivery(request,
            _interruptVectorTable[acknowledged.VectorNumber]));
        return acknowledged.VectorNumber;
    }

    private void ForgetListedLine(byte irq) {
        ushort otherLines = (ushort)~(1 << irq);
        foreach (InterruptDeliveryHold hold in _holds) {
            hold.KeepListedLines(otherLines);
        }
    }

    private void ForgetLinesLetThrough() {
        _linesLetThrough = 0;
    }

    private void NotifyDeliveryPoint(InterruptDeliveryPoint point) {
        if (_holdsWithPointObserver == 0) {
            return;
        }

        for (int i = 0; i < _holds.Count; i++) {
            InterruptDeliveryHold hold = _holds[i];
            hold.PointObserver?.OnDeliveryPoint(hold, point);
        }
    }

    /// <summary>
    ///     Holds hardware interrupt delivery until the returned hold is disposed.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         While a hold is active, <see cref="AcceptInterrupt" /> returns <see langword="null" /> to both of its
    ///         callers, the interpreter and <c>CSharpOverrideHelper.CheckExternalEvents</c>, except for a line a hold
    ///         let through with <see cref="InterruptDeliveryHold.Deliver" />. Devices can still raise and lower lines
    ///         and the program can still program the controllers through their ports. The hold lists each request the
    ///         CPU asked for and did not get, with the cycle count and CS:IP of the first time it asked. The CPU asks
    ///         only when its interrupt flag is set, so an entry marks a point where the program could have been
    ///         interrupted.
    ///     </para>
    ///     <para>
    ///         When <paramref name="pointObserver" /> is not <see langword="null" />, the CPU asks the controllers at
    ///         every delivery point while the hold is active, whether a request is latched or not, and the observer is
    ///         called each time, before the controllers choose a request. From the callback, or from any other hook,
    ///         <see cref="InterruptDeliveryHold.Deliver" /> lets a chosen IRQ through, so a tool can replay the hardware
    ///         interrupts a recorded run took, at points it picks, in the interpreter and in generated code alike.
    ///     </para>
    ///     <para>
    ///         Holds nest: delivery resumes when the last one is disposed, and the requests still latched are delivered
    ///         then. A halted CPU stays halted while delivery is held until a request is let through, since only a
    ///         delivered interrupt ends HLT.
    ///     </para>
    ///     <para>
    ///         Call this on the emulation thread, or while the emulation is paused.
    ///     </para>
    /// </remarks>
    /// <param name="pointObserver">Observer told about each delivery point, or <see langword="null" /> for none.</param>
    /// <returns>The hold. Dispose it to resume delivery.</returns>
    public InterruptDeliveryHold HoldDelivery(IInterruptDeliveryPointObserver? pointObserver = null) {
        if (pointObserver is not null) {
            _holdsWithPointObserver++;
        }

        InterruptDeliveryHold hold = new(this, pointObserver);
        _holds.Add(hold);
        return hold;
    }

    /// <summary>
    ///     Lets the CPU take one request on <paramref name="irq" /> while delivery is held, and raises the line.
    ///     Called by <see cref="InterruptDeliveryHold.Deliver" />.
    /// </summary>
    /// <param name="irq">IRQ line in the range 0 to 15.</param>
    internal void LetThrough(byte irq) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(irq, MaxIrq);
        _linesLetThrough |= (ushort)(1 << irq);
        _dualPic.ActivateIrq(irq);
    }

    /// <summary>
    ///     Removes a hold. Called by <see cref="InterruptDeliveryHold.Dispose" />.
    /// </summary>
    /// <param name="hold">Hold to remove.</param>
    internal void ReleaseDeliveryHold(InterruptDeliveryHold hold) {
        _holds.Remove(hold);
        if (hold.PointObserver is not null) {
            _holdsWithPointObserver--;
        }

        if (_holds.Count == 0) {
            _linesLetThrough = 0;
        }
    }

    /// <summary>
    ///     Lists the request the CPU would receive now in every active hold that has not listed that line since its
    ///     request was latched. Each hold keeps its own record, so a hold created while a request is already latched
    ///     and listed by an outer hold still lists it. Reads controller state and changes none of it.
    /// </summary>
    /// <param name="point">Where and when the CPU asked.</param>
    private void RecordHeldDelivery(InterruptDeliveryPoint point) {
        // A line whose request went away is listed again the next time it is the one to deliver.
        ushort latchedLines = _dualPic.RequestedLines;
        foreach (InterruptDeliveryHold hold in _holds) {
            hold.KeepListedLines(latchedLines);
        }

        if (_dualPic.PeekNextRequest() is not { } next) {
            return;
        }

        HardwareInterruptRequest request = new(next.Irq, next.VectorNumber, point);
        foreach (InterruptDeliveryHold hold in _holds) {
            hold.Record(request);
        }
    }
}
