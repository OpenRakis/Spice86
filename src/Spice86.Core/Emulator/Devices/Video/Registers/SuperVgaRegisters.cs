namespace Spice86.Core.Emulator.Devices.Video.Registers;

/// <summary>
///     Super VGA additions to the VGA registers. No I/O port maps them: the video BIOS sets them.
/// </summary>
public class SuperVgaRegisters {
    /// <summary>
    ///     Whether a 256-color mode uses all of the video memory: chain-4 addresses are linear, the CPU sees one
    ///     64 KiB bank, and each character clock shows 8 pixels in place of 4.
    /// </summary>
    public bool IsLinear256ColorMode { get; set; }

    /// <summary>
    ///     The 64 KiB bank of video memory that the CPU sees at A0000h.
    /// </summary>
    public byte WindowBank { get; set; }
}
