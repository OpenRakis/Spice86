namespace Spice86.Core.Emulator.CPU.CfgCpu.Feeder;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Memory;

using System.Buffers.Binary;

/// <summary>
/// Watches every IVT cell that can hold code for guest interrupt-handler installs, written directly
/// or through DOS AH=25h, and queues completed targets for speculative discovery. The BIOS data
/// tables (1Dh-1Fh, 41h, 43h, 46h) and the DOS terminate-address store (22h) never hold code and
/// are not watched. Speculative code is never monitored or invalidated when memory changes under
/// it, and a half-written far pointer is never evaluated.
/// </summary>
internal sealed class IvtWriteObserver {
    private readonly List<MultiByteWriteBreakpoint> _cells = new();
    private readonly HashSet<SegmentedAddress> _emulatorAddresses;
    private readonly IMemory _memory;
    private readonly DiscoveryQueue _discoveryQueue;

    /// <summary>Starts watching the IVT cells; emulator handler addresses and chained vectors are
    /// snapshotted once: the emulator never installs more handlers afterwards.</summary>
    internal IvtWriteObserver(IMemory memory, AddressReadWriteBreakpoints breakpoints,
        DiscoveryQueue discoveryQueue, InterruptVectorTable ivt, InstalledInterruptHandlers installed) {
        _memory = memory;
        _discoveryQueue = discoveryQueue;
        _emulatorAddresses = new HashSet<SegmentedAddress>(installed.Addresses);
        HashSet<byte> entryVectors = new(installed.HardwareVectorNumbers);
        entryVectors.UnionWith(installed.ChainedVectorNumbers);
        for (int i = 0; i < ivt.Count; i++) {
            byte vector = (byte)i;
            if (vector is 0x1D or 0x1E or 0x1F or 0x22 or 0x41 or 0x43 or 0x46) {
                continue;
            }
            bool registerEntry = entryVectors.Contains(vector);
            MultiByteWriteBreakpoint cell = new(memory, (uint)(i * ivt.ValueSize), ivt.ValueSize,
                bytes => OnCellCompleted(vector, bytes, registerEntry));
            breakpoints.ToggleBreakPoint(cell, AddressOperation.WRITE, true);
            _cells.Add(cell);
        }
    }

    private void OnCellCompleted(byte vector, ReadOnlySpan<byte> bytes, bool registerEntry) {
        SegmentedAddress target = new(BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]), BinaryPrimitives.ReadUInt16LittleEndian(bytes));
        if (_memory.A20Gate.TransformAddress(target.Linear) < (MemoryMap.FreeMemoryStartSegment << 4)
            || _emulatorAddresses.Contains(target)) {
            return;
        }
        _discoveryQueue.QueueGuestHandler(vector, target, registerEntry);
    }

    /// <summary>Drops all partially written IVT cells.</summary>
    internal void ResetMasks() {
        foreach (MultiByteWriteBreakpoint cell in _cells) {
            cell.Reset();
        }
    }
}
