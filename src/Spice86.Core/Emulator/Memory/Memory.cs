namespace Spice86.Core.Emulator.Memory;

using Spice86.Core.Emulator.Memory.Indexer;
using Spice86.Core.Emulator.Memory.Mmu;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Utils;

/// <summary>
/// Represents the memory bus of the IBM PC.
/// </summary>
public sealed class Memory : Indexable.Indexable, IMemory {
    /// <inheritdoc/>
    public IMemoryDevice Ram { get; }

    private readonly AddressReadWriteBreakpoints _memoryBreakpoints;
    // Addresses above the last device mapping go straight to RAM. A per-byte device
    // reference for the extended memory pool would cost eight times the guest RAM size.
    private IMemoryDevice[] _memoryDevices = [];

    /// <summary>
    /// Represents the optional 20th address line suppression feature for legacy 8086 programs.
    /// </summary>
    public A20Gate A20Gate { get; }

    /// <inheritdoc />
    public IMmu Mmu { get; }

    /// <summary>
    /// Instantiate a new memory bus.
    /// </summary>
    /// <param name="memoryBreakpoints">The class that holds breakpoints based on memory access.</param>
    /// <param name="baseMemory">The memory device that should provide the default memory implementation</param>
    /// <param name="a20gate">The class that implements A20 Gate on/off support.</param>
    /// <param name="mmu">The MMU used for segmented access validation and translation.</param>
    /// <param name="initializeResetVector">Whether to initialize the reset vector with a HLT instruction.</param>
    public Memory(AddressReadWriteBreakpoints memoryBreakpoints, IMemoryDevice baseMemory, A20Gate a20gate, IMmu mmu,
        bool initializeResetVector) {
        _memoryBreakpoints = memoryBreakpoints;
        Mmu = mmu;
        Ram = baseMemory;
        (UInt8, UInt16, UInt16BigEndian, UInt32, Int8, Int16, Int32, SegmentedAddress16, SegmentedAddress32) =
            InstantiateIndexersFromByteReaderWriter(this, Mmu);
        A20Gate = a20gate;
    }

    /// <inheritdoc />
    public byte[] ReadRam(uint length = 0, uint offset = 0) {
        if (length == 0) {
            length = (uint)Length;
        }

        length = Math.Min(length, (uint)Length - offset);
        byte[] copy = new byte[length];
        int mappedLength = (int)Math.Min(length, Math.Max(0L, _memoryDevices.Length - (long)offset));
        for (int i = 0; i < mappedLength; i++) {
            uint address = offset + (uint)i;
            copy[i] = _memoryDevices[address].Read(address);
        }
        if (mappedLength < copy.Length && Ram is Ram ram) {
            ram.CopyTo(offset + (uint)mappedLength, copy.AsSpan(mappedLength));
        } else {
            for (int i = mappedLength; i < copy.Length; i++) {
                copy[i] = Ram.Read(offset + (uint)i);
            }
        }

        return copy;
    }

    /// <inheritdoc />
    public void WriteRam(byte[] array, uint offset = 0) {
        var length = Math.Min(array.Length, (uint)Length - offset);
        for (uint address = 0; address < length; address++) {
            SneakilyWrite(address + offset, array[address]);
        }
    }

    /// <inheritdoc />
    public byte SneakilyRead(uint address) {
        return DeviceAt(address).Read(address);
    }

    /// <inheritdoc />
    public void SneakilyWrite(uint address, byte value) {
        DeviceAt(address).Write(address, value);
    }

    private IMemoryDevice DeviceAt(uint address) => address < _memoryDevices.Length ? _memoryDevices[address] : Ram;

    /// <inheritdoc />
    public void WriteUInt16Segmented(ushort segment, uint offset, ushort value) {
        this[Mmu.TranslateAddress(segment, offset, isWrite: true)] = (byte)value;
        this[Mmu.TranslateAddress(segment, offset + 1u, isWrite: true)] = (byte)(value >> 8);
    }

    /// <inheritdoc />
    public void WriteUInt32Segmented(ushort segment, uint offset, uint value) {
        this[Mmu.TranslateAddress(segment, offset, isWrite: true)] = (byte)value;
        this[Mmu.TranslateAddress(segment, offset + 1u, isWrite: true)] = (byte)(value >> 8);
        this[Mmu.TranslateAddress(segment, offset + 2u, isWrite: true)] = (byte)(value >> 16);
        this[Mmu.TranslateAddress(segment, offset + 3u, isWrite: true)] = (byte)(value >> 24);
    }

    /// <inheritdoc/>
    public byte this[uint address] {
        get {
            address = A20Gate.TransformAddress(address);
            _memoryBreakpoints.MonitorReadAccess(address);
            return SneakilyRead(address);
        }
        set {
            address = A20Gate.TransformAddress(address);
            CurrentlyWritingByte = value;
            _memoryBreakpoints.MonitorWriteAccess(address);
            SneakilyWrite(address, value);
        }
    }

    /// <summary>
    ///     Allows memory write breakpoints to access the byte being written before it actually is.
    /// </summary>
    public byte CurrentlyWritingByte {
        get;
        private set;
    }

    /// <inheritdoc/>
    public int Length => Math.Max((int)Ram.Size, _memoryDevices.Length);

    public IList<byte> GetSlice(int address, int length) {
        return UInt8.GetSlice(address, length);
    }

    /// <summary>
    ///     Find the address of a value in memory.
    /// </summary>
    /// <param name="address">The address in memory to start the search from</param>
    /// <param name="len">The maximum amount of memory to search</param>
    /// <param name="value">The sequence of bytes to search for</param>
    /// <returns>The address of the first occurence of the specified sequence of bytes, or null if not found.</returns>
    public uint? SearchValue(uint address, int len, IList<byte> value) {
        int end = (int)(address + len);
        if (end >= Length) {
            end = Length;
        }

        for (long i = address; i < end; i++) {
            long endValue = value.Count;
            if (endValue + i >= Length) {
                endValue = Length - i;
            }

            int j = 0;
            while (j < endValue && SneakilyRead((uint)(i + j)) == value[j]) {
                j++;
            }

            if (j == endValue) {
                return (uint)i;
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public override UInt8Indexer UInt8 {
        get;
    }

    /// <inheritdoc/>
    public override UInt16Indexer UInt16 {
        get;
    }

    /// <inheritdoc/>
    public override UInt16BigEndianIndexer UInt16BigEndian {
        get;
    }

    /// <inheritdoc/>
    public override UInt32Indexer UInt32 {
        get;
    }

    /// <inheritdoc/>
    public override Int8Indexer Int8 {
        get;
    }

    /// <inheritdoc/>
    public override Int16Indexer Int16 {
        get;
    }

    /// <inheritdoc/>
    public override Int32Indexer Int32 {
        get;
    }

    /// <inheritdoc/>
    public override SegmentedAddress16Indexer SegmentedAddress16 {
        get;
    }

    /// <inheritdoc/>
    public override SegmentedAddress32Indexer SegmentedAddress32 {
        get;
    }

    /// <inheritdoc/>
    public void RegisterMapping(uint baseAddress, uint size, IMemoryDevice memoryDevice) {
        uint endAddress = baseAddress + size;
        int oldLength = _memoryDevices.Length;
        if (endAddress > oldLength) {
            Array.Resize(ref _memoryDevices, (int)endAddress);
            int gapEnd = (int)Math.Min(baseAddress, Ram.Size);
            if (gapEnd > oldLength) {
                Array.Fill(_memoryDevices, Ram, oldLength, gapEnd - oldLength);
            }
        }

        Array.Fill(_memoryDevices, memoryDevice, (int)baseAddress, (int)size);
    }
}