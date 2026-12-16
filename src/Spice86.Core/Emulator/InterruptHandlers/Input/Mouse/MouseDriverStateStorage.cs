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
    private const int OffButtonPressesLeft = 0x00;
    private const int OffButtonPressesRight = 0x06;
    private const int OffButtonPressesMiddle = 0x0C;
    private const int OffButtonReleasesLeft = 0x12;
    private const int OffButtonReleasesRight = 0x18;
    private const int OffButtonReleasesMiddle = 0x1E;
    private const int OffCursorHiddenCounter = 0x24;
    private const int OffTriggerMask = 0x28;
    private const int OffUserCallbackSegment = 0x29;
    private const int OffUserCallbackOffset = 0x2B;
    private const int OffScreenHeight = 0x2D;
    private const int OffMinX = 0x2F;
    private const int OffMaxX = 0x31;
    private const int OffMinY = 0x33;
    private const int OffMaxY = 0x35;
    private const int OffMouseXRelative = 0x37;
    private const int OffMouseYRelative = 0x39;
    private const int OffPreviousMouseXRelative = 0x3B;
    private const int OffPreviousMouseYRelative = 0x3D;
    private const int OffDeltaX = 0x3F;
    private const int OffDeltaY = 0x41;
    private const int OffDoubleSpeedThreshold = 0x43;
    private const int OffHorizontalMickeysPerPixel = 0x45;
    private const int OffVerticalMickeysPerPixel = 0x47;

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
    /// The size, in bytes, of the driver state buffer: the end of the last field.
    /// </summary>
    public const ushort Size = OffVerticalMickeysPerPixel + sizeof(ushort);

    /// <summary>
    /// The linear address of the buffer: the ES segment base plus the DX offset the CPU registers hold.
    /// </summary>
    public override uint BaseAddress => base.BaseAddress + _state.DX;

    /// <summary>
    /// The press counters of the left, right and middle mouse buttons.
    /// </summary>
    public MouseButtonCountersState ButtonPresses {
        get => new(
            new MouseButtonCounterState(UInt16[OffButtonPressesLeft], UInt16[OffButtonPressesLeft + 2], UInt16[OffButtonPressesLeft + 4]),
            new MouseButtonCounterState(UInt16[OffButtonPressesRight], UInt16[OffButtonPressesRight + 2], UInt16[OffButtonPressesRight + 4]),
            new MouseButtonCounterState(UInt16[OffButtonPressesMiddle], UInt16[OffButtonPressesMiddle + 2], UInt16[OffButtonPressesMiddle + 4]));
        set {
            UInt16[OffButtonPressesLeft] = (ushort)value.Left.Count;
            UInt16[OffButtonPressesLeft + 2] = (ushort)value.Left.LastX;
            UInt16[OffButtonPressesLeft + 4] = (ushort)value.Left.LastY;
            UInt16[OffButtonPressesRight] = (ushort)value.Right.Count;
            UInt16[OffButtonPressesRight + 2] = (ushort)value.Right.LastX;
            UInt16[OffButtonPressesRight + 4] = (ushort)value.Right.LastY;
            UInt16[OffButtonPressesMiddle] = (ushort)value.Middle.Count;
            UInt16[OffButtonPressesMiddle + 2] = (ushort)value.Middle.LastX;
            UInt16[OffButtonPressesMiddle + 4] = (ushort)value.Middle.LastY;
        }
    }

    /// <summary>
    /// The release counters of the left, right and middle mouse buttons.
    /// </summary>
    public MouseButtonCountersState ButtonReleases {
        get => new(
            new MouseButtonCounterState(UInt16[OffButtonReleasesLeft], UInt16[OffButtonReleasesLeft + 2], UInt16[OffButtonReleasesLeft + 4]),
            new MouseButtonCounterState(UInt16[OffButtonReleasesRight], UInt16[OffButtonReleasesRight + 2], UInt16[OffButtonReleasesRight + 4]),
            new MouseButtonCounterState(UInt16[OffButtonReleasesMiddle], UInt16[OffButtonReleasesMiddle + 2], UInt16[OffButtonReleasesMiddle + 4]));
        set {
            UInt16[OffButtonReleasesLeft] = (ushort)value.Left.Count;
            UInt16[OffButtonReleasesLeft + 2] = (ushort)value.Left.LastX;
            UInt16[OffButtonReleasesLeft + 4] = (ushort)value.Left.LastY;
            UInt16[OffButtonReleasesRight] = (ushort)value.Right.Count;
            UInt16[OffButtonReleasesRight + 2] = (ushort)value.Right.LastX;
            UInt16[OffButtonReleasesRight + 4] = (ushort)value.Right.LastY;
            UInt16[OffButtonReleasesMiddle] = (ushort)value.Middle.Count;
            UInt16[OffButtonReleasesMiddle + 2] = (ushort)value.Middle.LastX;
            UInt16[OffButtonReleasesMiddle + 4] = (ushort)value.Middle.LastY;
        }
    }

    /// <summary>
    /// Cursor visibility counter. The cursor shows when it is 0.
    /// </summary>
    public int CursorHiddenCounter {
        get => Int32[OffCursorHiddenCounter];
        set => Int32[OffCursorHiddenCounter] = value;
    }

    /// <summary>
    /// The user routine the driver calls on mouse events, and its event mask.
    /// </summary>
    public MouseUserCallback UserCallback {
        get => new((MouseEventMask)UInt8[OffTriggerMask],
            UInt16[OffUserCallbackSegment],
            UInt16[OffUserCallbackOffset]);
        set {
            UInt8[OffTriggerMask] = (byte)value.TriggerMask;
            UInt16[OffUserCallbackSegment] = value.Segment;
            UInt16[OffUserCallbackOffset] = value.Offset;
        }
    }

    /// <summary>
    /// Height in pixels of the video mode the driver was last reset for.
    /// </summary>
    public ushort ScreenHeight {
        get => UInt16[OffScreenHeight];
        set => UInt16[OffScreenHeight] = value;
    }

    /// <summary>
    /// Lower bound of the horizontal position.
    /// </summary>
    public ushort MinX {
        get => UInt16[OffMinX];
        set => UInt16[OffMinX] = value;
    }

    /// <summary>
    /// Upper bound of the horizontal position.
    /// </summary>
    public ushort MaxX {
        get => UInt16[OffMaxX];
        set => UInt16[OffMaxX] = value;
    }

    /// <summary>
    /// Lower bound of the vertical position.
    /// </summary>
    public ushort MinY {
        get => UInt16[OffMinY];
        set => UInt16[OffMinY] = value;
    }

    /// <summary>
    /// Upper bound of the vertical position.
    /// </summary>
    public ushort MaxY {
        get => UInt16[OffMaxY];
        set => UInt16[OffMaxY] = value;
    }

    /// <summary>
    /// Horizontal position, from 0 (left) to 1 (right).
    /// </summary>
    public ushort MouseXRelative {
        get => UInt16[OffMouseXRelative];
        set => UInt16[OffMouseXRelative] = value;
    }

    /// <summary>
    /// Vertical position, from 0 (top) to 1 (bottom).
    /// </summary>
    public ushort MouseYRelative {
        get => UInt16[OffMouseYRelative];
        set => UInt16[OffMouseYRelative] = value;
    }

    /// <summary>
    /// Horizontal position at the last host event, used to detect motion.
    /// </summary>
    public ushort PreviousMouseXRelative {
        get => UInt16[OffPreviousMouseXRelative];
        set => UInt16[OffPreviousMouseXRelative] = value;
    }

    /// <summary>
    /// Vertical position at the last host event, used to detect motion.
    /// </summary>
    public ushort PreviousMouseYRelative {
        get => UInt16[OffPreviousMouseYRelative];
        set => UInt16[OffPreviousMouseYRelative] = value;
    }

    /// <summary>
    /// Horizontal motion accumulated since the motion counters were last reset.
    /// </summary>
    public short DeltaX {
        get => Int16[OffDeltaX];
        set => Int16[OffDeltaX] = value;
    }

    /// <summary>
    /// Vertical motion accumulated since the motion counters were last reset.
    /// </summary>
    public short DeltaY {
        get => Int16[OffDeltaY];
        set => Int16[OffDeltaY] = value;
    }

    /// <summary>
    /// Double speed threshold in mickeys per second.
    /// </summary>
    public ushort DoubleSpeedThreshold {
        get => UInt16[OffDoubleSpeedThreshold];
        set => UInt16[OffDoubleSpeedThreshold] = value;
    }

    /// <summary>
    /// Horizontal mickeys per 8 pixels.
    /// </summary>
    public ushort HorizontalMickeysPerPixel {
        get => UInt16[OffHorizontalMickeysPerPixel];
        set => UInt16[OffHorizontalMickeysPerPixel] = value;
    }

    /// <summary>
    /// Vertical mickeys per 8 pixels.
    /// </summary>
    public ushort VerticalMickeysPerPixel {
        get => UInt16[OffVerticalMickeysPerPixel];
        set => UInt16[OffVerticalMickeysPerPixel] = value;
    }
}