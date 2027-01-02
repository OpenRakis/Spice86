namespace Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;

using System.Collections.Immutable;
using System.Text.Json.Serialization;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.Input.Mouse;
using Spice86.Core.Emulator.Memory.Indexable;
using Spice86.Shared.Emulator.Memory;

/// <summary>
///     The single store of the INT 33h mouse driver state: the live state of the driver and the buffer that
///     INT 33h functions 15h, 16h and 17h save and restore. The buffer is byte-compatible with the
///     CuteMouse driver save area (szSaveArea, 0xAC bytes).
/// </summary>
/// <remarks>
///     The data lives in emulated memory, either at a fixed segment (the live state of the driver, in the
///     memory block the emulated DOS memory manager allocates for it) or at the ES:DX address the CPU
///     registers hold (the buffer the INT 33h handler saves and restores). A host byte array holds
///     independent snapshots. The position, the buttons and the motion counters of the device belong
///     to <see cref="MouseDeviceState" />. The CuteMouse fields the emulator does not act on (senscoeff,
///     sensval, startscan, endscan, hotspot, screenmask, cursormask, upleft, lowright, granpos,
///     sensround, rounderr, wheel, wheelUIR) are preserved byte for byte by the buffer copy. The state
///     CuteMouse keeps outside its save area (the previous positions, the double speed threshold, the
///     screen height) stays host-side in <see cref="MouseDriver" /> and the mouse device.
/// </remarks>
public sealed class MouseDriverState {
    /// <summary>
    ///     Offset of the horizontal mickeys per 8 pixels (CuteMouse mickey8.X), a 16-bit field.
    /// </summary>
    public const int HorizontalMickeysPerPixelOffset = 0x00;

    /// <summary>
    ///     Offset of the vertical mickeys per 8 pixels (CuteMouse mickey8.Y), a 16-bit field.
    /// </summary>
    public const int VerticalMickeysPerPixelOffset = 0x02;

    /// <summary>
    ///     Offset of the cursor-hide counter (CuteMouse nocursorcnt), a single byte. The cursor shows when it is 0.
    /// </summary>
    public const int NoCursorCntOffset = 0x54;

    /// <summary>
    ///     Offset of the lower bound of the horizontal position (CuteMouse rangemin.X), a 16-bit field.
    /// </summary>
    public const int MinXOffset = 0x76;

    /// <summary>
    ///     Offset of the upper bound of the horizontal position (CuteMouse rangemax.X), a 16-bit field.
    /// </summary>
    public const int MaxXOffset = 0x56;

    /// <summary>
    ///     Offset of the lower bound of the vertical position (CuteMouse rangemin.Y), a 16-bit field.
    /// </summary>
    public const int MinYOffset = 0x78;

    /// <summary>
    ///     Offset of the upper bound of the vertical position (CuteMouse rangemax.Y), a 16-bit field.
    /// </summary>
    public const int MaxYOffset = 0x58;

    /// <summary>
    ///     Offset of the horizontal cursor position in pixels (CuteMouse pos.X), a 16-bit field.
    /// </summary>
    public const int PosXOffset = 0x62;

    /// <summary>
    ///     Offset of the vertical cursor position in pixels (CuteMouse pos.Y), a 16-bit field.
    /// </summary>
    public const int PosYOffset = 0x64;

    /// <summary>
    ///     Offset of the user interrupt routine offset word (CuteMouse UIR@ far pointer, low word), a 16-bit field.
    /// </summary>
    public const int UserCallbackRoutineOffset = 0x6A;

    /// <summary>
    ///     Offset of the user interrupt routine segment word (CuteMouse UIR@ far pointer, high word), a 16-bit field.
    /// </summary>
    public const int UserCallbackSegmentOffset = 0x6C;

    /// <summary>
    ///     Offset of the user routine event mask (CuteMouse callmask), a single byte.
    /// </summary>
    public const int CallMaskOffset = 0x7B;

    /// <summary>
    ///     Offset of the horizontal motion accumulated since the counters were last reset
    ///     (CuteMouse mickeys.X), a 16-bit field.
    /// </summary>
    public const int DeltaXOffset = 0x7C;

    /// <summary>
    ///     Offset of the vertical motion accumulated since the counters were last reset
    ///     (CuteMouse mickeys.Y), a 16-bit field.
    /// </summary>
    public const int DeltaYOffset = 0x7E;

    /// <summary>
    ///     Offset of the press counters region: the left, right and middle button press counters,
    ///     laid out by <see cref="MouseButtonCountersState" />.
    /// </summary>
    public const uint ButtonPressesOffset = 0x80;

    /// <summary>
    ///     Offset of the release counters region: the left, right and middle button release counters,
    ///     laid out by <see cref="MouseButtonCountersState" />.
    /// </summary>
    public const uint ButtonReleasesOffset = 0x92;

    /// <summary>
    ///     The size, in bytes, of the driver state buffer: the CuteMouse save area, 0xAC bytes.
    /// </summary>
    public const ushort Size = 0xAC;

    private readonly IStateBacking _backing;

    /// <summary>
    ///     Initializes a host byte array store, used for state snapshots and JSON serialization.
    /// </summary>
    public MouseDriverState() {
        _backing = new ArrayStateBacking();
    }

    /// <summary>
    ///     Initializes an emulated-memory store at a fixed segment: the live state of the driver, in the
    ///     memory block the driver owns through the emulated DOS memory manager.
    /// </summary>
    /// <param name="memory">The main memory bus the state lives in.</param>
    /// <param name="liveSegment">The segment of the memory block that holds the live state.</param>
    public MouseDriverState(IIndexable memory, ushort liveSegment) {
        _backing = new FixedSegmentStateBacking(memory, liveSegment);
    }

    /// <summary>
    ///     Initializes an emulated-memory store: the buffer lives at the ES:DX address the CPU registers hold.
    /// </summary>
    /// <param name="state">The CPU state. The buffer address is read live from ES:DX on every field access.</param>
    /// <param name="memory">The main memory bus the buffer is written to and read from.</param>
    public MouseDriverState(State state, IIndexable memory) {
        _backing = new EsDxStateBacking(state, memory);
    }

    /// <summary>
    ///     The press counters of the left, right and middle mouse buttons.
    /// </summary>
    [JsonIgnore]
    public MouseButtonCountersState ButtonPresses => new(_backing.Memory, new(_backing.BaseAddress.Segment, (ushort)(_backing.BaseAddress.Offset + ButtonPressesOffset)));

    /// <summary>
    ///     The release counters of the left, right and middle mouse buttons.
    /// </summary>
    [JsonIgnore]
    public MouseButtonCountersState ButtonReleases => new(_backing.Memory, new(_backing.BaseAddress.Segment, (ushort)(_backing.BaseAddress.Offset + ButtonReleasesOffset)));

    /// <summary>
    ///     The CuteMouse save area buffer, as a byte array. The named accessors above are views over
    ///     these bytes; this property is the JSON snapshot surface of the buffer, because a
    ///     deserializer cannot populate the view properties.
    /// </summary>
    public byte[] BufferBytes {
        get {
            byte[] buffer = new byte[Size];
            for (int offset = 0; offset < Size; offset++) {
                buffer[offset] = ReadByte(offset);
            }
            return buffer;
        }
        set {
            for (int offset = 0; offset < Size; offset++) {
                WriteByte(offset, value[offset]);
            }
        }
    }

    /// <summary>
    ///     Cursor-hide counter (CuteMouse nocursorcnt). The cursor shows when it is 0.
    /// </summary>
    public byte NoCursorCnt {
        get => ReadByte(NoCursorCntOffset);
        set => WriteByte(NoCursorCntOffset, value);
    }

    /// <summary>
    ///     The user routine the driver calls on mouse events, and its event mask.
    /// </summary>
    public MouseUserCallback UserCallback {
        get => new((MouseEventMask)ReadByte(CallMaskOffset),
            ReadUInt16(UserCallbackSegmentOffset),
            ReadUInt16(UserCallbackRoutineOffset));
        set {
            WriteByte(CallMaskOffset, (byte)value.TriggerMask);
            WriteUInt16(UserCallbackSegmentOffset, value.Segment);
            WriteUInt16(UserCallbackRoutineOffset, value.Offset);
        }
    }

    /// <summary>
    ///     Lower bound of the horizontal position.
    /// </summary>
    public ushort MinX {
        get => ReadUInt16(MinXOffset);
        set => WriteUInt16(MinXOffset, value);
    }

    /// <summary>
    ///     Upper bound of the horizontal position.
    /// </summary>
    public ushort MaxX {
        get => ReadUInt16(MaxXOffset);
        set => WriteUInt16(MaxXOffset, value);
    }

    /// <summary>
    ///     Lower bound of the vertical position.
    /// </summary>
    public ushort MinY {
        get => ReadUInt16(MinYOffset);
        set => WriteUInt16(MinYOffset, value);
    }

    /// <summary>
    ///     Upper bound of the vertical position.
    /// </summary>
    public ushort MaxY {
        get => ReadUInt16(MaxYOffset);
        set => WriteUInt16(MaxYOffset, value);
    }

    /// <summary>
    ///     Horizontal cursor position in pixels.
    /// </summary>
    public ushort PosX {
        get => ReadUInt16(PosXOffset);
        set => WriteUInt16(PosXOffset, value);
    }

    /// <summary>
    ///     Vertical cursor position in pixels.
    /// </summary>
    public ushort PosY {
        get => ReadUInt16(PosYOffset);
        set => WriteUInt16(PosYOffset, value);
    }

    /// <summary>
    ///     Horizontal motion accumulated since the motion counters were last reset.
    /// </summary>
    public short DeltaX {
        get => ReadInt16(DeltaXOffset);
        set => WriteInt16(DeltaXOffset, value);
    }

    /// <summary>
    ///     Vertical motion accumulated since the motion counters were last reset.
    /// </summary>
    public short DeltaY {
        get => ReadInt16(DeltaYOffset);
        set => WriteInt16(DeltaYOffset, value);
    }

    /// <summary>
    ///     Horizontal mickeys per 8 pixels.
    /// </summary>
    public ushort HorizontalMickeysPerPixel {
        get => ReadUInt16(HorizontalMickeysPerPixelOffset);
        set => WriteUInt16(HorizontalMickeysPerPixelOffset, value);
    }

    /// <summary>
    ///     Vertical mickeys per 8 pixels.
    /// </summary>
    public ushort VerticalMickeysPerPixel {
        get => ReadUInt16(VerticalMickeysPerPixelOffset);
        set => WriteUInt16(VerticalMickeysPerPixelOffset, value);
    }

    /// <summary>
    ///     Registers saved before the running user routine was called, or <see langword="null" /> when none are.
    ///     This part of the state is not part of the buffer.
    /// </summary>
    public MouseRegisters? SavedRegisters { get; set; }

    /// <summary>
    ///     Whether the user routine is running. This part of the state is not part of the buffer.
    /// </summary>
    public bool IsUserRoutineRunning { get; set; }

    /// <summary>
    ///     One entry per driver pass in progress, innermost last: whether that pass called the user routine.
    ///     This part of the state is not part of the buffer.
    /// </summary>
    public ImmutableArray<bool> PassesInProgress { get; set; } = ImmutableArray<bool>.Empty;

    /// <summary>
    ///     The height in pixels of the video mode the driver was last reset for. This part of the state is
    ///     not part of the buffer, matching CuteMouse, which keeps its screen dimensions outside the save area.
    /// </summary>
    public ushort ScreenHeight { get; set; }

    /// <summary>
    ///     Copies the <see cref="Size" /> bytes of the buffer from another store of the same layout.
    /// </summary>
    /// <param name="source">The store to copy the buffer from.</param>
    internal void CopyBufferFrom(MouseDriverState source) {
        for (int offset = 0; offset < Size; offset++) {
            WriteByte(offset, source.ReadByte(offset));
        }
    }

    private byte ReadByte(int offset) => _backing.Memory.UInt8[_backing.BaseAddress.Segment, (ushort)(_backing.BaseAddress.Offset + offset)];

    private void WriteByte(int offset, byte value) => _backing.Memory.UInt8[_backing.BaseAddress.Segment, (ushort)(_backing.BaseAddress.Offset + offset)] = value;

    private ushort ReadUInt16(int offset) => _backing.Memory.UInt16[_backing.BaseAddress.Segment, (ushort)(_backing.BaseAddress.Offset + offset)];

    private void WriteUInt16(int offset, ushort value) => _backing.Memory.UInt16[_backing.BaseAddress.Segment, (ushort)(_backing.BaseAddress.Offset + offset)] = value;

    private short ReadInt16(int offset) => _backing.Memory.Int16[_backing.BaseAddress.Segment, (ushort)(_backing.BaseAddress.Offset + offset)];

    private void WriteInt16(int offset, short value) => _backing.Memory.Int16[_backing.BaseAddress.Segment, (ushort)(_backing.BaseAddress.Offset + offset)] = value;

    private interface IStateBacking {
        SegmentedAddress BaseAddress { get; }
        IIndexable Memory { get; }
    }

    private sealed class ArrayStateBacking : IStateBacking {
        private readonly ByteArrayBasedIndexable _indexable = new(new byte[Size]);

        public SegmentedAddress BaseAddress => SegmentedAddress.ZERO;

        public IIndexable Memory => _indexable;
    }

    private sealed class FixedSegmentStateBacking : IStateBacking {
        private readonly IIndexable _memory;

        public FixedSegmentStateBacking(IIndexable memory, ushort segment) {
            _memory = memory;
            BaseAddress = new SegmentedAddress(segment, 0);
        }

        public SegmentedAddress BaseAddress { get; }

        public IIndexable Memory => _memory;
    }

    private sealed class EsDxStateBacking : IStateBacking {
        private readonly State _state;
        private readonly IIndexable _memory;

        public EsDxStateBacking(State state, IIndexable memory) {
            _state = state;
            _memory = memory;
        }

        public SegmentedAddress BaseAddress => new(_state.ES, _state.DX);

        public IIndexable Memory => _memory;
    }
}
