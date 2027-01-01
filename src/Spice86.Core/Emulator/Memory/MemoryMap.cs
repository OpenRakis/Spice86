namespace Spice86.Core.Emulator.Memory;

using Spice86.Core.Emulator.OperatingSystem.Devices;

/// <summary> Information about memory mapping of an IBM PC </summary>
public static class MemoryMap {
    /// <summary>
    /// Segment that contains a list of addresses of interrupt handlers.
    /// </summary>
    public const int InterruptVectorSegment = 0x0000;

    /// <summary>
    /// Segment of the VGA static functionality table.
    /// </summary>
    public const ushort StaticFunctionalityTableSegment = 0x0100;

    /// <summary>
    /// Segment containing the BIOS data area.
    /// </summary>
    public const ushort BiosDataSegment = 0x0040;

    /// <summary>
    /// The length of the boot sector code.
    /// </summary>
    public const int BootSectorCodeLength = 512;

    /// <summary>
    /// Segment where the boot sector code is stored.
    /// </summary>
    public const int BootSectorCodeSegment = 0x07C0;

    /// <summary>
    /// The length of the color text video memory.
    /// </summary>
    public const int ColorTextVideoMemoryLength = 32767;

    /// <summary>
    /// Segment of the color text video memory.
    /// </summary>
    public const int ColorTextVideoMemorySegment = 0xB800;

    /// <summary>
    /// The start segment of the free memory area.
    /// </summary>
    public const int FreeMemoryStartSegment = 0x50;

    /// <summary>
    /// The length of the graphic video memory.
    /// </summary>
    public const int GraphicVideoMemorylength = 65535;

    /// <summary>
    /// Segment of the graphic video memory.
    /// </summary>
    public const int GraphicVideoMemorySegment = 0xA000;

    /// <summary>
    /// The length of the interrupt vector table.
    /// </summary>
    public const int InterruptVectorLength = 1024;

    /// <summary>
    /// The length of the monochrome text video memory.
    /// </summary>
    public const int MonochromeTextVideoMemoryLength = 32767;

    /// <summary>
    /// Segment of the monochrome text video memory.
    /// </summary>
    public const int MonochromeTextVideoMemorySegment = 0xB000;

    /// <summary>
    /// Segment where VGA BIOS is stored.
    /// </summary>
    public const ushort VideoBiosSegment = 0xC000;

    /// <summary>
    /// Segment where DOS device driver headers are stored.
    /// <see cref="VirtualDeviceBase"/>
    /// </summary>
    public const ushort DeviceDriversSegment = 0xF800;

    /// <summary>
    /// Segment where the mouse driver stub assembly is written.
    /// </summary>
    public const ushort DriverStubSegment = 0xF000;

    /// <summary>
    /// Segment where the live mouse driver state buffer is stored.
    /// </summary>
    public const ushort DriverStateSegment = 0x9000;

    /// <summary>
    /// Segment of the mouse user routine called on mouse events.
    /// </summary>
    public const ushort UserRoutineSegment = 0x2000;

    /// <summary>
    /// Offset of the mouse user routine inside its segment.
    /// </summary>
    public const ushort UserRoutineOffset = 0x0010;

    /// <summary>
    /// Stack pointer of the interrupted mouse pass.
    /// </summary>
    public const ushort InterruptedSp = 0xFFF0;

    /// <summary>
    /// AX register value of the interrupted mouse pass.
    /// </summary>
    public const ushort InterruptedAx = 0x1234;

    /// <summary>
    /// Stack pointer of the mouse user routine.
    /// </summary>
    public const ushort UserRoutineSp = 0xFFD0;

    /// <summary>
    /// AX register value of the mouse user routine.
    /// </summary>
    public const ushort UserRoutineAx = 0x5678;
}