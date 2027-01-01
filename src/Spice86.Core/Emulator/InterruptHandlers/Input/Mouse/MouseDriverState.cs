namespace Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;

using System.Collections.Immutable;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.Input.Mouse;
using Spice86.Core.Emulator.Memory.Indexable;

/// <summary>
///     The single store of the INT 33h mouse driver state: the live state of the driver and the buffer that
///     INT 33h functions 15h, 16h and 17h save and restore.
/// </summary>
/// <remarks>
///     The data lives in emulated memory, either at a fixed segment (the live state of the driver, in the
///     memory block the emulated DOS memory manager allocates for it) or at the ES:DX address the CPU
///     registers hold (the buffer the INT 33h handler saves and restores). A host byte array holds
///     independent snapshots. The position, the buttons and the motion counters of the device belong
///     to <see cref="Spice86.Core.Emulator.Devices.Input.Mouse.MouseDeviceState" />.
/// </remarks>
public sealed class MouseDriverState {
    /// <summary>
    ///     Offset of the press counters region: the left, right and middle button press counters,
    ///     laid out by <see cref="MouseButtonCountersState" />.
    /// </summary>
    public const uint ButtonPressesOffset = 0x00;

    /// <summary>
    ///     Offset of the release counters region: the left, right and middle button release counters,
    ///     laid out by <see cref="MouseButtonCountersState" />.
    /// </summary>
    public const uint ButtonReleasesOffset = 0x12;

    /// <summary>
    ///     Offset of the cursor visibility counter, a 32-bit field. The cursor shows when it is 0.
    /// </summary>
    public const int CursorHiddenCounterOffset = 0x24;

    /// <summary>
    ///     Offset of the event trigger mask, a single byte.
    /// </summary>
    public const int TriggerMaskOffset = 0x28;

    /// <summary>
    ///     Offset of the user routine segment, a 16-bit field.
    /// </summary>
    public const int UserCallbackSegmentOffset = 0x29;

    /// <summary>
    ///     Offset of the user routine offset, a 16-bit field.
    /// </summary>
    public const int UserCallbackRoutineOffset = 0x2B;

    /// <summary>
    ///     Offset of the screen height in pixels, a 16-bit field.
    /// </summary>
    public const int ScreenHeightOffset = 0x2D;

    /// <summary>
    ///     Offset of the lower bound of the horizontal position, a 16-bit field.
    /// </summary>
    public const int MinXOffset = 0x2F;

    /// <summary>
    ///     Offset of the upper bound of the horizontal position, a 16-bit field.
    /// </summary>
    public const int MaxXOffset = 0x31;

    /// <summary>
    ///     Offset of the lower bound of the vertical position, a 16-bit field.
    /// </summary>
    public const int MinYOffset = 0x33;

    /// <summary>
    ///     Offset of the upper bound of the vertical position, a 16-bit field.
    /// </summary>
    public const int MaxYOffset = 0x35;

    /// <summary>
    ///     Offset of the horizontal position, from 0 (left) to 1 (right), a 16-bit field.
    /// </summary>
    public const int MouseXRelativeOffset = 0x37;

    /// <summary>
    ///     Offset of the vertical position, from 0 (top) to 1 (bottom), a 16-bit field.
    /// </summary>
    public const int MouseYRelativeOffset = 0x39;

    /// <summary>
    ///     Offset of the horizontal position at the last host event, used to detect motion, a 16-bit field.
    /// </summary>
    public const int PreviousMouseXRelativeOffset = 0x3B;

    /// <summary>
    ///     Offset of the vertical position at the last host event, used to detect motion, a 16-bit field.
    /// </summary>
    public const int PreviousMouseYRelativeOffset = 0x3D;

    /// <summary>
    ///     Offset of the horizontal motion accumulated since the counters were last reset, a 16-bit field.
    /// </summary>
    public const int DeltaXOffset = 0x3F;

    /// <summary>
    ///     Offset of the vertical motion accumulated since the counters were last reset, a 16-bit field.
    /// </summary>
    public const int DeltaYOffset = 0x41;

    /// <summary>
    ///     Offset of the double speed threshold in mickeys per second, a 16-bit field.
    /// </summary>
    public const int DoubleSpeedThresholdOffset = 0x43;

    /// <summary>
    ///     Offset of the horizontal mickeys per 8 pixels, a 16-bit field.
    /// </summary>
    public const int HorizontalMickeysPerPixelOffset = 0x45;

    /// <summary>
    ///     Offset of the vertical mickeys per 8 pixels, a 16-bit field. The field after it ends the buffer.
    /// </summary>
    public const int VerticalMickeysPerPixelOffset = 0x47;

    /// <summary>
    ///     The size, in bytes, of the driver state buffer: the end of the last field.
    /// </summary>
    public const ushort Size = VerticalMickeysPerPixelOffset + sizeof(ushort);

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
    public MouseButtonCountersState ButtonPresses {
        get => MouseButtonCountersState.ReadFrom(_backing.Memory, _backing.BaseAddress + ButtonPressesOffset);
        set => value.WriteTo(_backing.Memory, _backing.BaseAddress + ButtonPressesOffset);
    }

    /// <summary>
    ///     The release counters of the left, right and middle mouse buttons.
    /// </summary>
    public MouseButtonCountersState ButtonReleases {
        get => MouseButtonCountersState.ReadFrom(_backing.Memory, _backing.BaseAddress + ButtonReleasesOffset);
        set => value.WriteTo(_backing.Memory, _backing.BaseAddress + ButtonReleasesOffset);
    }

    /// <summary>
    ///     Cursor visibility counter. The cursor shows when it is 0.
    /// </summary>
    public int CursorHiddenCounter {
        get => ReadInt32(CursorHiddenCounterOffset);
        set => WriteInt32(CursorHiddenCounterOffset, value);
    }

    /// <summary>
    ///     The user routine the driver calls on mouse events, and its event mask.
    /// </summary>
    public MouseUserCallback UserCallback {
        get => new((MouseEventMask)ReadByte(TriggerMaskOffset),
            ReadUInt16(UserCallbackSegmentOffset),
            ReadUInt16(UserCallbackRoutineOffset));
        set {
            WriteByte(TriggerMaskOffset, (byte)value.TriggerMask);
            WriteUInt16(UserCallbackSegmentOffset, value.Segment);
            WriteUInt16(UserCallbackRoutineOffset, value.Offset);
        }
    }

    /// <summary>
    ///     Height in pixels of the video mode the driver was last reset for.
    /// </summary>
    public ushort ScreenHeight {
        get => ReadUInt16(ScreenHeightOffset);
        set => WriteUInt16(ScreenHeightOffset, value);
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
    ///     Horizontal position, from 0 (left) to 1 (right).
    /// </summary>
    public ushort MouseXRelative {
        get => ReadUInt16(MouseXRelativeOffset);
        set => WriteUInt16(MouseXRelativeOffset, value);
    }

    /// <summary>
    ///     Vertical position, from 0 (top) to 1 (bottom).
    /// </summary>
    public ushort MouseYRelative {
        get => ReadUInt16(MouseYRelativeOffset);
        set => WriteUInt16(MouseYRelativeOffset, value);
    }

    /// <summary>
    ///     Horizontal position at the last host event, used to detect motion.
    /// </summary>
    public ushort PreviousMouseXRelative {
        get => ReadUInt16(PreviousMouseXRelativeOffset);
        set => WriteUInt16(PreviousMouseXRelativeOffset, value);
    }

    /// <summary>
    ///     Vertical position at the last host event, used to detect motion.
    /// </summary>
    public ushort PreviousMouseYRelative {
        get => ReadUInt16(PreviousMouseYRelativeOffset);
        set => WriteUInt16(PreviousMouseYRelativeOffset, value);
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
    ///     Double speed threshold in mickeys per second.
    /// </summary>
    public ushort DoubleSpeedThreshold {
        get => ReadUInt16(DoubleSpeedThresholdOffset);
        set => WriteUInt16(DoubleSpeedThresholdOffset, value);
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
    ///     Copies the <see cref="Size" /> bytes of the buffer from another store of the same layout.
    /// </summary>
    /// <param name="source">The store to copy the buffer from.</param>
    internal void CopyBufferFrom(MouseDriverState source) {
        for (int offset = 0; offset < Size; offset++) {
            WriteByte((uint)offset, source.ReadByte((uint)offset));
        }
    }

    private byte ReadByte(uint offset) => _backing.Memory.UInt8[_backing.BaseAddress + offset];

    private void WriteByte(uint offset, byte value) => _backing.Memory.UInt8[_backing.BaseAddress + offset] = value;

    private ushort ReadUInt16(uint offset) => _backing.Memory.UInt16[_backing.BaseAddress + offset];

    private void WriteUInt16(uint offset, ushort value) => _backing.Memory.UInt16[_backing.BaseAddress + offset] = value;

    private short ReadInt16(uint offset) => _backing.Memory.Int16[_backing.BaseAddress + offset];

    private void WriteInt16(uint offset, short value) => _backing.Memory.Int16[_backing.BaseAddress + offset] = value;

    private int ReadInt32(uint offset) => _backing.Memory.Int32[_backing.BaseAddress + offset];

    private void WriteInt32(uint offset, int value) => _backing.Memory.Int32[_backing.BaseAddress + offset] = value;

    private interface IStateBacking {
        uint BaseAddress { get; }
        IIndexable Memory { get; }
    }

    private sealed class ArrayStateBacking : IStateBacking {
        private readonly ByteArrayBasedIndexable _indexable = new(new byte[Size]);

        public uint BaseAddress => 0;

        public IIndexable Memory => _indexable;
    }

    private sealed class FixedSegmentStateBacking : IStateBacking {
        private readonly IIndexable _memory;

        public FixedSegmentStateBacking(IIndexable memory, ushort segment) {
            _memory = memory;
            BaseAddress = (uint)segment * 0x10;
        }

        public uint BaseAddress { get; }

        public IIndexable Memory => _memory;
    }

    private sealed class EsDxStateBacking : IStateBacking {
        private readonly State _state;
        private readonly IIndexable _memory;

        public EsDxStateBacking(State state, IIndexable memory) {
            _state = state;
            _memory = memory;
        }

        public uint BaseAddress => (uint)_state.ES * 0x10 + _state.DX;

        public IIndexable Memory => _memory;
    }
}