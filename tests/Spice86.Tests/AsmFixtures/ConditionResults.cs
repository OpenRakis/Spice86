namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.Memory;

internal static class ConditionResults {
    internal static MemoryExpectations FlagConditions() {
        MemoryExpectations result = new(0x100, segment: MemoryMap.FreeMemoryStartSegment);
        Pass(result, 0, 1, 2, overflow: false, evenParity: true, shiftZero: false);
        Pass(result, 1, 2, 2, overflow: false, evenParity: true, shiftZero: false);
        Pass(result, 2, 0x8000, 1, overflow: true, evenParity: true, shiftZero: true);
        Pass(result, 3, 1, 0x8000, overflow: true, evenParity: false, shiftZero: true);
        return result;
    }

    private static void Pass(MemoryExpectations result, int pass, ushort a, ushort b, bool overflow,
        bool evenParity, bool shiftZero) {
        int at = pass * 0x40;
        string inputs = $"AX=0x{a:X4}, CX=0x{b:X4}: ";
        void Jump(int offset, string operation, bool taken) =>
            result.Byte(at + offset, taken ? (byte)1 : (byte)2, inputs + operation);
        bool below = a < b;
        bool negative = (short)(a - b) < 0;
        Jump(0x00, "JB", below);
        Jump(0x01, "JAE", a >= b);
        Jump(0x02, "JE", a == b);
        Jump(0x03, "JNE", a != b);
        Jump(0x04, "JBE", a <= b);
        Jump(0x05, "JA", a > b);
        Jump(0x06, "JL", (short)a < (short)b);
        Jump(0x07, "JGE", (short)a >= (short)b);
        Jump(0x08, "JLE", (short)a <= (short)b);
        Jump(0x09, "JG", (short)a > (short)b);
        Jump(0x0A, "CMP AX,2; JL", (short)a < 2);
        Jump(0x0B, "CMP AL,CL; JB", (byte)a < (byte)b);
        Jump(0x0C, "TEST AX,CX; JZ", (a & b) == 0);
        Jump(0x0D, "TEST after DEC; JNZ", a != 1);
        Jump(0x0E, "TEST AH,80h; JNZ", (short)a < 0);
        Jump(0x0F, "CMP AX,[CX copy]; JB", below);
        Jump(0x10, "DEC DX; JZ", a == 1);
        Jump(0x11, "SUB DX,CX; JS", negative);
        Jump(0x12, "AND DX,CX; JNZ", (a & b) != 0);
        Jump(0x13, "XOR DX,CX; JZ", a == b);
        Jump(0x14, "CMP; JS", negative);
        Jump(0x15, "TEST AX,AX; JS", (short)a < 0);
        Jump(0x16, "INC DX; JNS", (short)(a + 1) >= 0);
        Jump(0x17, "DEC [AX copy]; JZ", a == 1);
        Jump(0x18, "JB across MOV", below);
        Jump(0x19, "JB across INC", below);
        Jump(0x1A, "SUB; MOV; JZ", a == b);
        Jump(0x1B, "JB before ADC", below);
        result.Byte(at + 0x1C, Convert.ToByte(below), inputs + "ADC reads carry after JB");
        Jump(0x1D, "JO", overflow);
        Jump(0x1E, "JP", evenParity);
        Jump(0x1F, "SHL DX,CL; JZ (zero count preserves CMP AX,AX)", shiftZero);
        Jump(0x20, "JB across MOV DL", below);
        Jump(0x21, "JB across MOV DH", below);
        Jump(0x22, "JB across PUSHF/POP DI", below);
        Jump(0x23, "memory CMP; MOV; JB", below);
        Jump(0x24, "CMP SP,DX; PUSH DX; JZ", a + 0xFF == 0x100);
        Jump(0x25, "JB across STI", below);
        Jump(0x26, "JB after callee CMP", below);
        Jump(0x27, "JB inside callee", below);
        Jump(0x28, "shared JB: AX vs CX", below);
        Jump(0x29, "shared JB: CX vs AX", b < a);
        bool lowEqual = (byte)a == (byte)b;
        result.Byte(at + 0x2A, Convert.ToByte(!lowEqual), inputs + "REPE CMPSB remaining CL");
        Jump(0x2B, "REPE CMPSB; JNE", a != b);
        result.Byte(at + 0x2C, Convert.ToByte(lowEqual), inputs + "REPNE SCASB remaining CL");
        Jump(0x2D, "REPNE SCASB; JZ", lowEqual || (byte)a == (b >> 8));
        result.Word(at + 0x2E, (ushort)(a + b), inputs + "ADD");
        result.Word(at + 0x30, (ushort)(a - b), inputs + "SUB");
        result.Word(at + 0x32, (ushort)(a + 1), inputs + "INC AX copy");
        result.Word(at + 0x34, (ushort)(b - 1), inputs + "DEC CX copy");
        result.Word(at + 0x36, (ushort)-a, inputs + "NEG");
        result.Word(at + 0x38, (ushort)(a | b), inputs + "OR");
        result.Byte(at + 0x3A, (byte)(a + 5), inputs + "ADD byte in memory");
        result.Byte(at + 0x3B, (byte)(a >> 15), inputs + "ADC after doubling AX");
        result.Byte(at + 0x3C, (byte)(a + 2), inputs + "two INCs");
        result.Byte(at + 0x3D, 7, inputs + "store after TEST");
        result.Byte(at + 0x3E, 9, inputs + "store after memory CMP");
        result.Byte(at + 0x3F, (byte)(4 - pass), inputs + "remaining passes BP");
    }
}
