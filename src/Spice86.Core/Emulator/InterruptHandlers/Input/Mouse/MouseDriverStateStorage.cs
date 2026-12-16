namespace Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.Input.Mouse;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.ReverseEngineer.DataStructure;

/// <summary>
/// The mouse driver state buffer that INT 33h functions 0x16 and 0x17 save and restore.
/// The buffer lives in emulated memory at the ES:DX address the CPU registers hold.
/// </summary>
public sealed class MouseDriverStateStorage : MemoryBasedDataStructureWithEsBaseAddress {
    /// <summary>
    /// Offset of the left button press counter: count, last X and last Y, each 16 bits.
    /// </summary>
    public const int ButtonPressesLeftOffset = 0x00;

    /// <summary>
    /// Offset of the right button press counter: count, last X and last Y, each 16 bits.
    /// </summary>
    public const int ButtonPressesRightOffset = 0x06;

    /// <summary>
    /// Offset of the middle button press counter: count, last X and last Y, each 16 bits.
    /// </summary>
    public const int ButtonPressesMiddleOffset = 0x0C;

    /// <summary>
    /// Offset of the left button release counter: count, last X and last Y, each 16 bits.
    /// </summary>
    public const int ButtonReleasesLeftOffset = 0x12;

    /// <summary>
    /// Offset of the right button release counter: count, last X and last Y, each 16 bits.
    /// </summary>
    public const int ButtonReleasesRightOffset = 0x18;

    /// <summary>
    /// Offset of the middle button release counter: count, last X and last Y, each 16 bits.
    /// </summary>
    public const int ButtonReleasesMiddleOffset = 0x1E;

    /// <summary>
    /// Offset of the cursor visibility counter, a 32-bit field. The cursor shows when it is 0.
    /// </summary>
    public const int CursorHiddenCounterOffset = 0x24;

    /// <summary>
    /// Offset of the event trigger mask, a single byte.
    /// </summary>
    public const int TriggerMaskOffset = 0x28;

    /// <summary>
    /// Offset of the user routine segment, a 16-bit field.
    /// </summary>
    public const int UserCallbackSegmentOffset = 0x29;

    /// <summary>
    /// Offset of the user routine offset, a 16-bit field.
    /// </summary>
    public const int UserCallbackRoutineOffset = 0x2B;

    /// <summary>
    /// Offset of the screen height in pixels, a 16-bit field.
    /// </summary>
    public const int ScreenHeightOffset = 0x2D;

    /// <summary>
    /// Offset of the lower bound of the horizontal position, a 16-bit field.
    /// </summary>
    public const int MinXOffset = 0x2F;

    /// <summary>
    /// Offset of the upper bound of the horizontal position, a 16-bit field.
    /// </summary>
    public const int MaxXOffset = 0x31;

    /// <summary>
    /// Offset of the lower bound of the vertical position, a 16-bit field.
    /// </summary>
    public const int MinYOffset = 0x33;

    /// <summary>
    /// Offset of the upper bound of the vertical position, a 16-bit field.
    /// </summary>
    public const int MaxYOffset = 0x35;

    /// <summary>
    /// Offset of the horizontal position, from 0 (left) to 1 (right), a 16-bit field.
    /// </summary>
    public const int MouseXRelativeOffset = 0x37;

    /// <summary>
    /// Offset of the vertical position, from 0 (top) to 1 (bottom), a 16-bit field.
    /// </summary>
    public const int MouseYRelativeOffset = 0x39;

    /// <summary>
    /// Offset of the horizontal position at the last host event, used to detect motion, a 16-bit field.
    /// </summary>
    public const int PreviousMouseXRelativeOffset = 0x3B;

    /// <summary>
    /// Offset of the vertical position at the last host event, used to detect motion, a 16-bit field.
    /// </summary>
    public const int PreviousMouseYRelativeOffset = 0x3D;

    /// <summary>
    /// Offset of the horizontal motion accumulated since the counters were last reset, a 16-bit field.
    /// </summary>
    public const int DeltaXOffset = 0x3F;

    /// <summary>
    /// Offset of the vertical motion accumulated since the counters were last reset, a 16-bit field.
    /// </summary>
    public const int DeltaYOffset = 0x41;

    /// <summary>
    /// Offset of the double speed threshold in mickeys per second, a 16-bit field.
    /// </summary>
    public const int DoubleSpeedThresholdOffset = 0x43;

    /// <summary>
    /// Offset of the horizontal mickeys per 8 pixels, a 16-bit field.
    /// </summary>
    public const int HorizontalMickeysPerPixelOffset = 0x45;

    /// <summary>
    /// Offset of the vertical mickeys per 8 pixels, a 16-bit field. The field after it ends the buffer.
    /// </summary>
    public const int VerticalMickeysPerPixelOffset = 0x47;

    /// <summary>
    /// The size, in bytes, of the driver state buffer: the end of the last field.
    /// </summary>
    public const ushort Size = VerticalMickeysPerPixelOffset + sizeof(ushort);

    private readonly State _state;

    /// <summary>
    /// Initializes a new instance.
    /// </summary>
    /// <param name="state">The CPU state. The buffer address is read live from ES:DX on every field access.</param>
    /// <param name="memory">The main memory bus the buffer is written to and read from.</param>
    public MouseDriverStateStorage(State state, IMemory memory) : base(memory, state.SegmentRegisters) {
        _state = state;
    }

    /// <summary>
    /// The linear address of the buffer: the ES segment base plus the DX offset the CPU registers hold.
    /// </summary>
    public override uint BaseAddress => base.BaseAddress + _state.DX;

    /// <summary>
    /// The press counters of the left, right and middle mouse buttons.
    /// </summary>
    public MouseButtonCountersState ButtonPresses {
        get => new(
            new MouseButtonCounterState(UInt16[ButtonPressesLeftOffset], UInt16[ButtonPressesLeftOffset + 2], UInt16[ButtonPressesLeftOffset + 4]),
            new MouseButtonCounterState(UInt16[ButtonPressesRightOffset], UInt16[ButtonPressesRightOffset + 2], UInt16[ButtonPressesRightOffset + 4]),
            new MouseButtonCounterState(UInt16[ButtonPressesMiddleOffset], UInt16[ButtonPressesMiddleOffset + 2], UInt16[ButtonPressesMiddleOffset + 4]));
        set {
            UInt16[ButtonPressesLeftOffset] = (ushort)value.Left.Count;
            UInt16[ButtonPressesLeftOffset + 2] = (ushort)value.Left.LastX;
            UInt16[ButtonPressesLeftOffset + 4] = (ushort)value.Left.LastY;
            UInt16[ButtonPressesRightOffset] = (ushort)value.Right.Count;
            UInt16[ButtonPressesRightOffset + 2] = (ushort)value.Right.LastX;
            UInt16[ButtonPressesRightOffset + 4] = (ushort)value.Right.LastY;
            UInt16[ButtonPressesMiddleOffset] = (ushort)value.Middle.Count;
            UInt16[ButtonPressesMiddleOffset + 2] = (ushort)value.Middle.LastX;
            UInt16[ButtonPressesMiddleOffset + 4] = (ushort)value.Middle.LastY;
        }
    }

    /// <summary>
    /// The release counters of the left, right and middle mouse buttons.
    /// </summary>
    public MouseButtonCountersState ButtonReleases {
        get => new(
            new MouseButtonCounterState(UInt16[ButtonReleasesLeftOffset], UInt16[ButtonReleasesLeftOffset + 2], UInt16[ButtonReleasesLeftOffset + 4]),
            new MouseButtonCounterState(UInt16[ButtonReleasesRightOffset], UInt16[ButtonReleasesRightOffset + 2], UInt16[ButtonReleasesRightOffset + 4]),
            new MouseButtonCounterState(UInt16[ButtonReleasesMiddleOffset], UInt16[ButtonReleasesMiddleOffset + 2], UInt16[ButtonReleasesMiddleOffset + 4]));
        set {
            UInt16[ButtonReleasesLeftOffset] = (ushort)value.Left.Count;
            UInt16[ButtonReleasesLeftOffset + 2] = (ushort)value.Left.LastX;
            UInt16[ButtonReleasesLeftOffset + 4] = (ushort)value.Left.LastY;
            UInt16[ButtonReleasesRightOffset] = (ushort)value.Right.Count;
            UInt16[ButtonReleasesRightOffset + 2] = (ushort)value.Right.LastX;
            UInt16[ButtonReleasesRightOffset + 4] = (ushort)value.Right.LastY;
            UInt16[ButtonReleasesMiddleOffset] = (ushort)value.Middle.Count;
            UInt16[ButtonReleasesMiddleOffset + 2] = (ushort)value.Middle.LastX;
            UInt16[ButtonReleasesMiddleOffset + 4] = (ushort)value.Middle.LastY;
        }
    }

    /// <summary>
    /// Cursor visibility counter. The cursor shows when it is 0.
    /// </summary>
    public int CursorHiddenCounter {
        get => Int32[CursorHiddenCounterOffset];
        set => Int32[CursorHiddenCounterOffset] = value;
    }

    /// <summary>
    /// The user routine the driver calls on mouse events, and its event mask.
    /// </summary>
    public MouseUserCallback UserCallback {
        get => new((MouseEventMask)UInt8[TriggerMaskOffset],
            UInt16[UserCallbackSegmentOffset],
            UInt16[UserCallbackRoutineOffset]);
        set {
            UInt8[TriggerMaskOffset] = (byte)value.TriggerMask;
            UInt16[UserCallbackSegmentOffset] = value.Segment;
            UInt16[UserCallbackRoutineOffset] = value.Offset;
        }
    }

    /// <summary>
    /// Height in pixels of the video mode the driver was last reset for.
    /// </summary>
    public ushort ScreenHeight {
        get => UInt16[ScreenHeightOffset];
        set => UInt16[ScreenHeightOffset] = value;
    }

    /// <summary>
    /// Lower bound of the horizontal position.
    /// </summary>
    public ushort MinX {
        get => UInt16[MinXOffset];
        set => UInt16[MinXOffset] = value;
    }

    /// <summary>
    /// Upper bound of the horizontal position.
    /// </summary>
    public ushort MaxX {
        get => UInt16[MaxXOffset];
        set => UInt16[MaxXOffset] = value;
    }

    /// <summary>
    /// Lower bound of the vertical position.
    /// </summary>
    public ushort MinY {
        get => UInt16[MinYOffset];
        set => UInt16[MinYOffset] = value;
    }

    /// <summary>
    /// Upper bound of the vertical position.
    /// </summary>
    public ushort MaxY {
        get => UInt16[MaxYOffset];
        set => UInt16[MaxYOffset] = value;
    }

    /// <summary>
    /// Horizontal position, from 0 (left) to 1 (right).
    /// </summary>
    public ushort MouseXRelative {
        get => UInt16[MouseXRelativeOffset];
        set => UInt16[MouseXRelativeOffset] = value;
    }

    /// <summary>
    /// Vertical position, from 0 (top) to 1 (bottom).
    /// </summary>
    public ushort MouseYRelative {
        get => UInt16[MouseYRelativeOffset];
        set => UInt16[MouseYRelativeOffset] = value;
    }

    /// <summary>
    /// Horizontal position at the last host event, used to detect motion.
    /// </summary>
    public ushort PreviousMouseXRelative {
        get => UInt16[PreviousMouseXRelativeOffset];
        set => UInt16[PreviousMouseXRelativeOffset] = value;
    }

    /// <summary>
    /// Vertical position at the last host event, used to detect motion.
    /// </summary>
    public ushort PreviousMouseYRelative {
        get => UInt16[PreviousMouseYRelativeOffset];
        set => UInt16[PreviousMouseYRelativeOffset] = value;
    }

    /// <summary>
    /// Horizontal motion accumulated since the motion counters were last reset.
    /// </summary>
    public short DeltaX {
        get => Int16[DeltaXOffset];
        set => Int16[DeltaXOffset] = value;
    }

    /// <summary>
    /// Vertical motion accumulated since the motion counters were last reset.
    /// </summary>
    public short DeltaY {
        get => Int16[DeltaYOffset];
        set => Int16[DeltaYOffset] = value;
    }

    /// <summary>
    /// Double speed threshold in mickeys per second.
    /// </summary>
    public ushort DoubleSpeedThreshold {
        get => UInt16[DoubleSpeedThresholdOffset];
        set => UInt16[DoubleSpeedThresholdOffset] = value;
    }

    /// <summary>
    /// Horizontal mickeys per 8 pixels.
    /// </summary>
    public ushort HorizontalMickeysPerPixel {
        get => UInt16[HorizontalMickeysPerPixelOffset];
        set => UInt16[HorizontalMickeysPerPixelOffset] = value;
    }

    /// <summary>
    /// Vertical mickeys per 8 pixels.
    /// </summary>
    public ushort VerticalMickeysPerPixel {
        get => UInt16[VerticalMickeysPerPixelOffset];
        set => UInt16[VerticalMickeysPerPixelOffset] = value;
    }
}