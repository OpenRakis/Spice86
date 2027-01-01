namespace Spice86.Core.Emulator.VM.Breakpoint;

using System.Linq;

/// <summary>
/// Manages breakpoints for read / write access to memory
/// </summary>
public class AddressReadWriteBreakpoints {
    private readonly BreakPointHolder _readBreakPoints = new();
    private readonly BreakPointHolder _writeBreakPoints = new();

    /// <summary>
    ///     Enable or disable a memory breakpoint.
    /// </summary>
    /// <param name="breakPoint">The breakpoint to enable or disable</param>
    /// <param name="trigger">Trigger for the breakpoint</param>
    /// <param name="on">true to enable a breakpoint, false to disable it</param>
    /// <exception cref="NotSupportedException"></exception>
    public void ToggleBreakPoint(BreakPoint breakPoint, AddressOperation trigger, bool on) {
        switch (trigger) {
            case AddressOperation.READ:
                _readBreakPoints.ToggleBreakPoint(breakPoint, on);
                break;
            case AddressOperation.WRITE:
                _writeBreakPoints.ToggleBreakPoint(breakPoint, on);
                break;
            case AddressOperation.ACCESS:
                _readBreakPoints.ToggleBreakPoint(breakPoint, on);
                _writeBreakPoints.ToggleBreakPoint(breakPoint, on);
                break;
        }
    }

    /// <summary>
    ///     Enable or disable a memory breakpoint at one address.
    /// </summary>
    /// <param name="breakPoint">The breakpoint to enable or disable</param>
    /// <param name="trigger">Trigger for the breakpoint</param>
    /// <param name="address">The address to register it at or remove it from</param>
    /// <param name="on">true to enable a breakpoint, false to disable it</param>
    public void ToggleBreakPointAt(BreakPoint breakPoint, AddressOperation trigger, long address, bool on) {
        switch (trigger) {
            case AddressOperation.READ:
                _readBreakPoints.ToggleBreakPointAt(breakPoint, address, on);
                break;
            case AddressOperation.WRITE:
                _writeBreakPoints.ToggleBreakPointAt(breakPoint, address, on);
                break;
            case AddressOperation.ACCESS:
                _readBreakPoints.ToggleBreakPointAt(breakPoint, address, on);
                _writeBreakPoints.ToggleBreakPointAt(breakPoint, address, on);
                break;
        }
    }

    internal IEnumerable<AddressBreakPoint> SerializableBreakpoints => _readBreakPoints.
        SerializableBreakpoints.Concat(_writeBreakPoints.SerializableBreakpoints);

    internal IEnumerable<UnconditionalBreakPoint> SerializableWildcardBreakpoints => _readBreakPoints.
        SerializableWildcardBreakpoints.Concat(_writeBreakPoints.SerializableWildcardBreakpoints);

    /// <summary>
    /// Triggers all the breakpoints matching the specified address, if the memory was read.
    /// </summary>
    /// <param name="address">The address to match.</param>
    public void MonitorReadAccess(uint address) {
        _readBreakPoints.TriggerMatchingBreakPoints(address);
    }

    /// <summary>
    /// Triggers all the breakpoints matching the specified address, if the memory was written to.
    /// </summary>
    /// <param name="address">The address to match.</param>
    public void MonitorWriteAccess(uint address) {
        _writeBreakPoints.TriggerMatchingBreakPoints(address);
    }

    /// <summary>
    /// The first address from <paramref name="address"/> on, and before <paramref name="end"/>, that can have write
    /// breakpoints; <paramref name="end"/> when there is none.
    /// </summary>
    internal uint FindNextMonitoredWrite(uint address, uint end) =>
        (uint)_writeBreakPoints.FindNextAddressWithBreakPoints(address, end);

    /// <summary>
    /// Triggers only the write breakpoints that track parsed code at the specified address.
    /// </summary>
    /// <param name="address">The address a write that skips breakpoints is about to change.</param>
    internal void MonitorUnmonitoredWrite(uint address) {
        _writeBreakPoints.TriggerCodeTrackingBreakPoints(address);
    }

}