namespace Spice86.Tests.AsmFixtures;

using Spice86.Shared.Emulator.Memory;

using static Spice86.Core.Emulator.CPU.Flags;

// Reference values from Artem Litvinovich's Zet CPU tests; see Resources/cpuTests/LICENSE.
internal static class CpuResults {
    internal static MemoryExpectations Control() {
        MemoryExpectations result = new(16);
        const ushort ioplAndNestedTask = 0x7000;
        // DOSBox keeps the IOPL and nested task bits loaded by POPF FEFFh.
        Saved(result, 0, Parity | Auxiliary | Zero | Sign | Overflow | ioplAndNestedTask,
            "POPF FEFF then CLC CLD CLI saved FLAGS");
        Saved(result, 2, Carry | Interrupt | Direction, "after CMC STC STD STI");
        return result;
    }

    internal static MemoryExpectations DataTransfer() {
        MemoryExpectations result = new(48);
        result.Byte(0, 0xC7, "SAHF then LAHF");
        result.Word(2, 0xA5C7, "AX before SAHF");
        result.Word(4, 0x5678, "LDS DS");
        result.Word(6, 0x1234, "LDS SI");
        result.Pointer(8, new SegmentedAddress(0xABCD, 0x8CF1), "LES ES:DI");
        result.Word(12, 0x8B2D, "LEA SI");
        Saved(result, 14, Carry | Auxiliary | Zero | Sign | Direction | Overflow, "XCHG DI with saved FLAGS");
        result.Word(16, 0x8CF1, "PUSH memory POP ES copied through DX");
        result.Word(18, 0xABCD, "POP CX then XCHG BX");
        result.Word(20, 0xFFFF, "XCHG original BX in CX");
        result.Word(22, 0x8CF1, "two XLAT lookups");
        result.Word(24, 0x8CF1, "MOV AL,F1h preserves AH");
        result.Word(32, 0x87C7, "LAHF after SAHF A5h");
        return result;
    }

    internal static MemoryExpectations InterruptFlow() {
        MemoryExpectations result = new(32);
        result.Byte(0, 0, "before INT 13");
        result.Byte(1, 1, "inside INT 13");
        result.Byte(2, 2, "after IRET");
        result.Byte(3, 3, "JMP AX using saved flags");
        result.Byte(4, 4, "after INT 3");
        result.Byte(5, 5, "INTO handler");
        result.Byte(6, 6, "redirected IRET");
        Saved(result, 8, Carry | Parity | Auxiliary | Zero | Sign | Direction | Overflow,
            "handler FLAGS with IF cleared");
        Saved(result, 10, Carry | Parity | Auxiliary | Zero | Sign | Interrupt | Direction | Overflow,
            "IRET restores IF");
        result.Word(12, 0x4002, "redirected return IP CX overwrites INT 3");
        result.Word(14, 0x04FF, "DX supplied to POPF");
        result.Word(16, 0, "balanced SP overwrites INTO offset");
        result.Word(18, 0xF000, "INTO handler segment");
        return result;
    }

    internal static MemoryExpectations Jump1() {
        MemoryExpectations result = new(16);
        result.Word(0, 0x1234, "all sixteen Jcc checks reached success");
        return result;
    }

    internal static MemoryExpectations Jump2() {
        MemoryExpectations result = new(16);
        result.Word(0, 0x2FF0, "BX after LOOP, JCXZ and near/far returns");
        return result;
    }

    internal static MemoryExpectations Repeat() {
        MemoryExpectations result = new(16);
        result.Word(4, 0x1234, "REP string tests reached 601Bh");
        return result;
    }

    internal static MemoryExpectations Segments() {
        MemoryExpectations result = new(48);
        result.Pointer(0, new SegmentedAddress(0xF000, 0x1100), "INT 0 via ES-prefixed PUSH BX and MOV");
        result.Pointer(4, new SegmentedAddress(0xF000, 0x1100), "LES ES:DX");
        result.Word(8, 0x001C, "LEA ignores CS base");
        result.Word(10, 0x2345, "DS word untouched by ES XLAT");
        result.Word(12, 0x0078, "ES XLAT AX");
        result.Word(14, 0x005F, "DIV fault IP");
        result.Word(16, 7, "INC SS:[0]");
        result.Word(18, 0, "SS divisor");
        result.Word(20, 0x1200, "SS indirect call target");
        result.Word(22, 0xFF01, "REP CS MOVSB copied pair 1");
        result.Word(24, 0x80FF, "REP CS MOVSB copied pair 2");
        result.Word(26, 0x0002, "REP CS MOVSB copied pair 3");
        Saved(result, 38, Carry | Parity | Auxiliary | Sign, "ES CMPSB");
        result.Word(40, 0x0079, "near CALL return IP");
        result.Pointer(42, new SegmentedAddress(0xF000, 0x0065), "INT 0 adjusted IRET");
        Saved(result, 46, 0, "saved fault FLAGS");
        return result;
    }

    internal static MemoryExpectations Strings() {
        MemoryExpectations result = new(16);
        result.Word(0, 0x0042, "IRQ0 MOVSW backwards DI");
        result.Word(2, 0x1234, "string chain success");
        result.Word(4, 0x0022, "first clear DF copy DI");
        result.Word(6, 0x0026, "second clear DF copy DI");
        result.Word(8, 0x002A, "mixed copy forward DI");
        result.Word(10, 0x002A, "mixed copy backward DI");
        result.Word(12, 0x002E, "DI after callee sets DF");
        result.Word(14, 0x0036, "indirect entry backward DI");
        return result;
    }

    private static void Saved(MemoryExpectations result, int offset, ushort flags, string operation) =>
        result.SavedFlags(offset, (ushort)(MemoryExpectations.ReservedBit | flags), operation);
}
