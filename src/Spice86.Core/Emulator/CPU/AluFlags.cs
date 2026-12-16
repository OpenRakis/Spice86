namespace Spice86.Core.Emulator.CPU;

using System.Numerics;

/// <summary>Computes individual arithmetic flags without reading or changing CPU state.</summary>
public static class AluFlags {
    // The ALU also uses these masks with a result that includes a carry or borrow input.
    internal static uint BorrowBitsSub(uint a, uint b, uint result) =>
        a ^ b ^ result ^ OverflowBitsSub(a, b, result);

    internal static uint CarryBitsAdd(uint a, uint b, uint result) =>
        a ^ b ^ result ^ OverflowBitsAdd(a, b, result);

    // https://www.vogons.org/viewtopic.php?t=55377
    internal static uint OverflowBitsAdd(uint a, uint b, uint result) => (a ^ result) & ~(a ^ b);

    internal static uint OverflowBitsSub(uint a, uint b, uint result) => (a ^ result) & (a ^ b);

    /// <summary>Tests for carry out of an unsigned byte sum.</summary>
    public static bool AddCarry8(byte a, byte b) => (CarryBitsAdd(a, b, (byte)(a + b)) & 0x80) != 0;

    /// <summary>Tests for carry out of an unsigned word sum.</summary>
    public static bool AddCarry16(ushort a, ushort b) => (CarryBitsAdd(a, b, (ushort)(a + b)) & 0x8000) != 0;

    /// <summary>Tests for carry out of an unsigned double word sum.</summary>
    public static bool AddCarry32(uint a, uint b) => (CarryBitsAdd(a, b, a + b) & 0x80000000) != 0;

    /// <summary>Tests whether the signed byte sum is out of range.</summary>
    public static bool AddOverflow8(byte a, byte b) => (OverflowBitsAdd(a, b, (byte)(a + b)) & 0x80) != 0;

    /// <summary>Tests whether the signed word sum is out of range.</summary>
    public static bool AddOverflow16(ushort a, ushort b) => (OverflowBitsAdd(a, b, (ushort)(a + b)) & 0x8000) != 0;

    /// <summary>Tests whether the signed double word sum is out of range.</summary>
    public static bool AddOverflow32(uint a, uint b) => (OverflowBitsAdd(a, b, a + b) & 0x80000000) != 0;

    /// <summary>Tests whether the signed byte difference is out of range.</summary>
    public static bool SubOverflow8(byte a, byte b) => (OverflowBitsSub(a, b, (byte)(a - b)) & 0x80) != 0;

    /// <summary>Tests whether the signed word difference is out of range.</summary>
    public static bool SubOverflow16(ushort a, ushort b) => (OverflowBitsSub(a, b, (ushort)(a - b)) & 0x8000) != 0;

    /// <summary>Tests whether the signed double word difference is out of range.</summary>
    public static bool SubOverflow32(uint a, uint b) => (OverflowBitsSub(a, b, a - b) & 0x80000000) != 0;

    /// <summary>Tests for carry out of bit 3 in a byte sum.</summary>
    public static bool AddAuxiliary8(byte a, byte b) => AddAuxiliary32(a, b);

    /// <summary>Tests for carry out of bit 3 in a word sum.</summary>
    public static bool AddAuxiliary16(ushort a, ushort b) => AddAuxiliary32(a, b);

    /// <summary>Tests for carry out of bit 3 in a double word sum.</summary>
    public static bool AddAuxiliary32(uint a, uint b) => (CarryBitsAdd(a, b, a + b) & 8) != 0;

    /// <summary>Tests for a borrow from bit 4 in a byte difference.</summary>
    public static bool SubAuxiliary8(byte a, byte b) => SubAuxiliary32(a, b);

    /// <summary>Tests for a borrow from bit 4 in a word difference.</summary>
    public static bool SubAuxiliary16(ushort a, ushort b) => SubAuxiliary32(a, b);

    /// <summary>Tests for a borrow from bit 4 in a double word difference.</summary>
    public static bool SubAuxiliary32(uint a, uint b) => (BorrowBitsSub(a, b, a - b) & 8) != 0;

    /// <summary>Tests whether the byte contains an even number of set bits.</summary>
    public static bool Parity8(byte value) => (BitOperations.PopCount(value) & 1) == 0;

    /// <summary>Tests even parity of the low byte of a word.</summary>
    public static bool Parity16(ushort value) => Parity8((byte)value);

    /// <summary>Tests even parity of the low byte of a double word.</summary>
    public static bool Parity32(uint value) => Parity8((byte)value);
}
