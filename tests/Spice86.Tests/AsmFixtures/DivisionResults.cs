namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.Memory;
using static Spice86.Core.Emulator.CPU.Flags;

// Reference values from Artem Litvinovich's Zet CPU tests; see Resources/cpuTests/LICENSE.
internal static class DivisionResults {
    internal static MemoryExpectations Div() {
        MemoryExpectations result = new(0x110, segment: MemoryMap.FreeMemoryStartSegment);
        int bp = 0xD0;
        int sp = bp;

        // Each test writes the instruction length. INT 0 replaces it with the faulting IP.
        // PUSHF records ADD BP,2, not the undefined division flags.
        void Case(string operation, ushort lengthOrIp, ushort flags) {
            string field = lengthOrIp is 2 or 4 ? "instruction length" : "INT 0 fault IP";
            result.Word(bp, lengthOrIp, $"{operation}: {field}");
            bp += 2;
            sp -= 2;
            result.SavedFlags(sp, (ushort)(MemoryExpectations.ReservedBit | flags), $"{operation}: ADD BP,2");
        }

        Case("DIV 20 / 5", 2, Parity);
        result.Word(0x80, 4, "20 / 5: quotient AX");
        result.Word(0x82, 5, "20 / 5: divisor BX");
        result.Word(0x04, 0, "20 / 5: remainder DX");
        Case("DIV 0xA320C3DA / 0xFFFF", 4, Parity);
        result.Word(0x06, 0xFFFF, "DIV memory divisor");
        result.Word(0x08, 0xA321, "DIV 0xA320C3DA / 0xFFFF: quotient AX");
        result.Word(0x0A, 0x66FB, "DIV 0xA320C3DA / 0xFFFF: remainder DX");
        Case("DIV 0xFFFFFFFF / 1", 0x005F, 0);
        result.Word(0x0C, 0xFFFF, "DIV CX overflow: AX");
        result.Word(0x0E, 1, "DIV CX overflow: CX");
        result.Word(0x10, 0xFFFF, "DIV CX overflow: DX");
        Case("DIV 0xFFFFFFFF / 0xFFFF", 0x0081, Parity);
        result.Word(0x12, 0xFFFF, "DIV overflow: memory divisor");
        result.Dword(0x14, 0xFFFFFFFF, "DIV memory overflow: unchanged DX:AX");
        Case("DIV 0xFBB4C3DA / 0xAE8E", 0x009E, 0);
        result.Word(0x18, 0xC3DA, "DIV CX overflow: low dividend");
        result.Word(0x1A, 0xAE8E, "DIV CX overflow: divisor");
        result.Word(0x1C, 0xFBB4, "DIV CX overflow: high dividend");
        Case("DIV 0x25C9F110 / AX", 2, 0);
        result.Word(0x1E, 0x2821, "DIV AX: quotient");
        result.Word(0x20, 0x5E00, "DIV AX: remainder");

        Case("DIV BL", 2, Parity);
        result.Word(0x22, 4, "DIV BL: AH remainder, AL quotient");
        result.Word(0x24, 5, "DIV BL: BX");
        result.Word(0x26, 0x5E00, "DIV BL preserves DX");
        Case("DIV 0xC3DA / 0xFF", 4, Auxiliary);
        result.Word(0x28, 0xFF, "DIV byte: memory divisor");
        result.Word(0x2A, 0x9EC4, "DIV byte: AH remainder, AL quotient");
        result.Word(0x2C, 0xA320, "DIV byte preserves DX");
        Case("DIV 0xFFFF / DH", 0x010D, Parity);
        result.Word(0x2E, 0xFFFF, "DIV DH overflow: AX");
        result.Word(0x30, 0x0120, "DIV DH overflow: DX");
        Case("DIV 0xFFFF / 0xFF", 0x0128, Parity);
        result.Word(0x32, 0xFFFF, "DIV high byte: divisor word");
        result.Word(0x34, 0xFFFF, "DIV high byte overflow: AX");
        result.Word(0x36, 0x0120, "DIV high byte overflow: DX");
        Case("DIV 0x8A / CL", 2, 0);
        result.Word(0x38, 0x8A00, "DIV CL: remainder 0x8A, quotient zero");
        result.Word(0x3A, 0xAE8E, "DIV CL: CX");
        Case("DIV 0x89F3 / AL", 2, Parity);
        result.Word(0x3C, 0x5091, "DIV AL: AH remainder, AL quotient");
        result.Word(0x3E, 0x0669, "DIV AL preserves DX");

        Case("IDIV 20 / 250", 2, 0);
        result.Word(0x40, 0, "IDIV BX: quotient");
        result.Word(0x42, 250, "IDIV BX: divisor");
        result.Word(0x44, 20, "IDIV BX: remainder");
        Case("IDIV 0xA320C3DA / -1", 0x0197, 0);
        result.Word(0x46, 0xFFFF, "IDIV memory divisor -1");
        result.Dword(0x48, 0xA320C3DA, "IDIV overflow: unchanged DX:AX");
        Case("IDIV -1 / 1", 2, Parity);
        result.Word(0x4C, 0xFFFF, "IDIV CX: quotient -1");
        result.Word(0x4E, 1, "IDIV CX: divisor");
        result.Word(0x50, 0, "IDIV CX: remainder");
        Case("IDIV -1 / -1", 4, Auxiliary | Parity);
        result.Word(0x52, 0xFFFF, "IDIV -1 / -1: divisor");
        result.Word(0x54, 1, "IDIV -1 / -1: quotient");
        result.Word(0x56, 0, "IDIV -1 / -1: remainder");
        Case("IDIV 0xFBB4C3DA / 0xAE8E", 2, 0);
        result.Word(0x58, 0x0D7F, "IDIV negative by negative: quotient");
        result.Word(0x5A, 0xAE8E, "IDIV negative by negative: divisor");
        result.Word(0x5C, 0xF568, "IDIV negative by negative: remainder");
        Case("IDIV 0x25C9F110 / AX", 0x020F, 0);
        result.Dword(0x5E, 0x25C9F110, "IDIV AX overflow: unchanged DX:AX");
        Case("IDIV BL", 2, Parity);
        result.Word(0x62, 4, "IDIV BL: AH remainder, AL quotient");
        result.Word(0x64, 5, "IDIV BL: BX");
        result.Word(0x66, 0x25C9, "IDIV BL preserves DX");
        Case("IDIV 0xC3DA / -1", 0x0249, 0);
        result.Word(0x68, 0xFF, "IDIV byte: divisor -1");
        result.Dword(0x6A, 0xA320C3DA, "IDIV byte overflow: unchanged DX:AX");
        Case("IDIV -1 / DH", 2, Parity);
        result.Word(0x6E, 0x00FF, "IDIV DH: remainder zero, quotient -1");
        result.Word(0x70, 0x0120, "IDIV DH: DX");
        Case("IDIV byte -1 / -1", 4, Parity);
        result.Word(0x72, 0xFFFF, "IDIV high byte: divisor word");
        result.Word(0x74, 1, "IDIV high byte: remainder zero, quotient 1");
        result.Word(0x76, 0x0120, "IDIV high byte preserves DX");
        Case("IDIV 0x8A / CL", 2, 0);
        result.Word(0x78, 0x18FF, "IDIV CL: remainder 24, quotient -1");
        result.Word(0x7A, 0xAE8E, "IDIV CL: CX");
        Case("IDIV 0x89F3 / AL", 0x02AF, Auxiliary | Parity);
        result.Word(0x7C, 0x89F3, "IDIV AL overflow: AX");
        result.Word(0x7E, 0x0669, "IDIV AL overflow: DX");

        Case("AAM 0 with AL=255", 0x02C4, 0);
        result.Word(0x84, 0xFFFF, "AAM 0 fault preserves AX");
        Case("AAM 1 with AL=255", 2, 0);
        result.Word(0x86, 0xFF00, "AAM 1: 255 groups, no remainder");
        Case("AAM 10 with AL=255", 2, Parity);
        result.Word(0x88, 0x1905, "AAM 10: 25 tens and 5 units");
        Case("AAM 0 with AL=0", 0x02F4, 0);
        result.Word(0x8A, 0xFF00, "AAM 0 fault preserves AX");
        Case("AAM 1 with AL=0", 2, Parity);
        result.Word(0x8C, 0, "AAM 1: zero groups and remainder");
        Case("AAM 10 with AL=251", 2, Parity);
        result.Word(0x8E, 0x1901, "AAM 10: 25 tens and 1 unit");
        result.Word(0x90, 0, "Last INT 0: saved DI below PUSHF stack");
        result.Word(0x92, 0xFF00, "Last INT 0: saved AX below PUSHF stack");
        return result;
    }
}
