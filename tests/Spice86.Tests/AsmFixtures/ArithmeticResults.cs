namespace Spice86.Tests.AsmFixtures;

using static Spice86.Core.Emulator.CPU.Flags;

// Reference values from Artem Litvinovich's Zet CPU tests; see Resources/cpuTests/LICENSE.
internal static class ArithmeticResults {
    internal static MemoryExpectations Add() {
        MemoryExpectations result = new(160);
        result.Word(0, 0xFFFF, "ADD source AX");
        Word(result, 2, 0x0000, "ADD BX,AX", Carry | Parity | Auxiliary | Zero);
        Word(result, 4, 0xFFFE, "ADD [4],DX", Carry | Auxiliary | Sign);
        result.Word(6, 0xFFFF, "ADD source DX");
        result.Word(8, 2, "ADD source word");
        Word(result, 10, 3, "ADD CX,[8]", Parity);
        Word(result, 12, 0x8000, "ADD AX,7FFFh", Parity | Auxiliary | Sign | Overflow);
        Word(result, 14, 0x7FFF, "ADD BP,-1", Carry | Parity | Overflow);
        Word(result, 16, 0xB2AD, "ADD SI,EB2Ah", Carry | Sign);
        Word(result, 18, 0x93F5, "ADD [18],0A95h", Parity | Sign);
        Word(result, 20, 0xF245, "ADD [20],64h", Sign);
        Byte(result, 22, 0x00, "ADD byte 1,FFh", Carry | Parity | Auxiliary | Zero);
        Word(result, 23, 0xFEFF, "ADD DH,FFh (DX)", Carry | Auxiliary | Sign);
        Word(result, 25, 0x8003, "ADD AL,2 (AX)", Parity);
        result.Byte(27, 0x7F, "ADD source byte");
        Word(result, 28, 0x8003, "ADD CH,[27] (CX)", Auxiliary | Sign | Overflow);
        Byte(result, 30, 0x7F, "ADD [30],BL", Carry | Overflow);
        result.Word(31, 0x0080, "ADD source BX");
        Word(result, 33, 0x2CA6, "ADD AH,AL (AX)", Carry | Overflow);
        result.Word(35, 0xFFFF, "ADC source AX");
        Word(result, 37, 1, "ADC BX,AX", Carry | Auxiliary);
        Word(result, 39, 0xFFFF, "ADC [39],DX", Carry | Parity | Auxiliary | Sign);
        result.Word(41, 0xFFFF, "ADC source DX");
        result.Word(43, 2, "ADC source word");
        Word(result, 45, 4, "ADC CX,[43]", 0);
        Word(result, 47, 0x8000, "ADC AX,7FFFh", Parity | Auxiliary | Sign | Overflow);
        Word(result, 49, 0x7FFF, "ADC BP,-1", Carry | Parity | Overflow);
        Word(result, 51, 0xFBF9, "ADC SI,8425h", Parity | Sign);
        Word(result, 53, 0xBF61, "ADC [53],D3C1h", Carry | Sign);
        Word(result, 55, 0x7F46, "ADC [55],-11", Carry);
        Byte(result, 57, 1, "ADC byte 1,FFh", Carry | Auxiliary);
        Word(result, 58, 0xFFFF, "ADC DH,FFh (DX)", Carry | Parity | Auxiliary | Sign);
        Word(result, 60, 0x8004, "ADC AL,2 (AX)", 0);
        result.Byte(62, 0x7F, "ADC source byte");
        Word(result, 63, 0x8004, "ADC CH,[62] (CX)", Auxiliary | Sign | Overflow);
        Byte(result, 65, 0x7F, "ADC [65],BL", Carry | Overflow);
        result.Word(66, 0x0080, "ADC source BX");
        Word(result, 68, 0x8DB9, "ADC AH,AL (AX)", Carry | Parity | Sign);
        Word(result, 70, 0, "INC DI", Carry | Parity | Auxiliary | Zero);
        Word(result, 72, 0x8000, "INC BP", Carry | Parity | Auxiliary | Sign | Overflow);
        Word(result, 74, 0x7413, "INC word [74]", Carry);
        Byte(result, 76, 0x80, "INC DL (high byte overwritten)", Carry | Auxiliary | Sign | Overflow);
        Byte(result, 77, 0, "INC byte FFh", Carry | Parity | Auxiliary | Zero);
        Byte(result, 78, 0xB6, "INC byte B5h", Carry | Sign);
        return result;
    }

    internal static MemoryExpectations Sub() {
        MemoryExpectations result = new(160);
        Word(result, 0, 0xFFFF, "SUB AX,BX", Carry | Parity | Auxiliary | Sign);
        result.Word(2, 2, "SUB source BX");
        Word(result, 4, 0, "SUB [4],DX", Parity | Zero);
        result.Word(6, 0xFFFF, "SUB source DX");
        result.Word(8, 1, "SUB source word");
        Word(result, 10, 0xFFFE, "SUB CX,[8]", Sign);
        Word(result, 12, 0x7FFF, "SUB AX,1", Parity | Auxiliary | Overflow);
        Word(result, 14, 0x8001, "SUB BP,-1", Carry | Auxiliary | Sign);
        Word(result, 16, 0xEF45, "SUB SI,903Ch", Carry | Auxiliary | Sign | Overflow);
        Word(result, 18, 0x295F, "SUB [18],C664h", Parity | Auxiliary);
        Word(result, 20, 0xE8CF, "SUB [20],64h", Parity | Auxiliary | Sign);
        Byte(result, 22, 0xFF, "SUB byte 1,2", Carry | Parity | Auxiliary | Sign);
        Word(result, 23, 0x00FF, "SUB DH,FFh (DX)", Parity | Zero);
        Word(result, 25, 0x7FFE, "SUB AL,1 (AX)", Sign);
        result.Byte(27, 0x80, "SUB source byte");
        Word(result, 28, 0x81FE, "SUB CH,[27] (CX)", Carry | Parity | Sign | Overflow);
        Byte(result, 30, 0xFF, "SUB [30],BL", Carry | Parity | Sign | Overflow);
        result.Word(31, 0x0080, "SUB source BX");
        Word(result, 33, 0xD2BC, "SUB AH,AL (AX)", Carry | Parity | Sign);
        result.Word(35, 1, "SBB source AX");
        Word(result, 37, 0, "SBB BX,AX", Parity | Zero);
        Word(result, 39, 0, "SBB [39],DX", Parity | Zero);
        result.Word(41, 0xFFFF, "SBB source DX");
        result.Word(43, 1, "SBB source word");
        Word(result, 45, 0xFFFE, "SBB CX,[43]", Sign);
        Word(result, 47, 0x7FFF, "SBB AX,1", Parity | Auxiliary | Overflow);
        Word(result, 49, 0x8001, "SBB BP,-1", Carry | Auxiliary | Sign);
        Word(result, 51, 0x707A, "SBB SI,E248h", Carry | Auxiliary);
        Word(result, 53, 0xC48B, "SBB [53],22C0h", Parity | Sign);
        Word(result, 55, 0xFD90, "SBB [55],-11", Carry | Parity | Sign);
        Byte(result, 57, 0xFE, "SBB byte 1,2", Carry | Auxiliary | Sign);
        Word(result, 58, 0xFFFF, "SBB DH,FFh (DX)", Carry | Parity | Auxiliary | Sign);
        Word(result, 60, 0x7FFD, "SBB AL,1 (AX)", Sign);
        result.Byte(62, 0x80, "SBB source byte");
        Word(result, 63, 0x81FE, "SBB CH,[62] (CX)", Carry | Parity | Sign | Overflow);
        Byte(result, 65, 0x7E, "SBB [65],BL", Parity);
        result.Word(66, 0x0080, "SBB source BX");
        Word(result, 68, 0x1AB9, "SBB AH,AL (AX)", Auxiliary);
        Word(result, 70, 0xFFFF, "DEC DI", Parity | Auxiliary | Sign);
        Word(result, 72, 0x7FFF, "DEC BP", Parity | Auxiliary | Overflow);
        Word(result, 74, 0x7411, "DEC word [74]", Parity);
        Byte(result, 76, 0xFF, "DEC DL (high byte overwritten)", Parity | Auxiliary | Sign);
        Byte(result, 77, 0x7F, "DEC byte 80h", Auxiliary | Overflow);
        Byte(result, 78, 0xB4, "DEC byte B5h", Parity | Sign);
        return result;
    }

    internal static MemoryExpectations CompareNegate() {
        MemoryExpectations result = new(96);
        Word(result, 0, 1, "CMP AX,BX", Carry | Parity | Auxiliary | Sign);
        result.Word(2, 2, "CMP source BX");
        Word(result, 4, 0xFFFF, "CMP [4],DX", Parity | Zero);
        result.Word(6, 0xFFFF, "CMP source DX");
        Word(result, 8, 1, "CMP [8],CX", Carry | Auxiliary);
        result.Word(10, 0xFFFF, "CMP source CX");
        Word(result, 12, 0x8000, "CMP AX,1", Parity | Auxiliary | Overflow);
        Word(result, 14, 0x8000, "CMP BP,-1", Carry | Auxiliary | Sign);
        Word(result, 16, 0x7F81, "CMP SI,903Ch", Carry | Auxiliary | Sign | Overflow);
        Word(result, 18, 0xEFC3, "CMP [18],C664h", Parity | Auxiliary);
        Word(result, 20, 0xE933, "CMP [20],64h", Parity | Auxiliary | Sign);
        Byte(result, 22, 1, "CMP byte 1,2", Carry | Parity | Auxiliary | Sign);
        Word(result, 23, 0xFFFF, "CMP DH,FFh (DX)", Parity | Zero);
        Word(result, 25, 0x80FF, "CMP AL,1 (AX)", Sign);
        result.Byte(27, 0x80, "CMP source byte");
        Word(result, 28, 0x01FF, "CMP CH,[27] (CX)", Carry | Parity | Sign | Overflow);
        Byte(result, 30, 0x7F, "CMP [30],BL", Carry | Parity | Sign | Overflow);
        result.Word(31, 0x0080, "CMP source BX");
        Byte(result, 33, 0xBC, "CMP AH,AL (only AL survives NEG CX store)", Carry | Parity | Sign);
        Word(result, 34, 0, "NEG CX", Parity | Zero);
        Word(result, 36, 0x8001, "NEG word 7FFFh", Carry | Auxiliary | Sign);
        Word(result, 38, 0x8000, "NEG BP minimum signed word", Carry | Parity | Sign | Overflow);
        Word(result, 40, 0x5317, "NEG word ACE9h", Carry | Parity | Auxiliary);
        Word(result, 42, 0x00BC, "NEG AH (AX)", Parity | Zero);
        Byte(result, 44, 0x81, "NEG byte 7Fh", Carry | Parity | Auxiliary | Sign);
        Word(result, 45, 0x0037, "NEG CL (CX)", Carry | Auxiliary);
        Byte(result, 47, 0x80, "NEG minimum signed byte", Carry | Sign | Overflow);
        return result;
    }

    internal static MemoryExpectations BcdConvert() {
        MemoryExpectations result = new(144);
        int offset = 0;
        void Case(string operation, ushort value, ushort flags) {
            Word(result, offset, value, operation, flags);
            offset += 2;
        }

        Case("AAA 000A", 0x0100, Carry | Auxiliary);
        Case("AAA FFF9", 0x000F, Carry | Parity | Auxiliary | Sign);
        Case("AAA FFF9 after POPF 1", 0xFF09, Parity | Sign);
        Case("AAA 5D50", 0x5D00, Parity);
        Case("AAA 4726", 0x4706, 0);
        Case("AAS 000A", 0xFF04, Carry | Auxiliary);
        Case("AAS FFF9", 0xFE03, Carry | Parity | Auxiliary | Sign);
        Case("AAS FFF9 after POPF 1", 0xFF09, Parity | Sign);
        Case("AAS DCC0", 0xDC00, Parity | Sign);
        Case("AAS 5FFB", 0x5E05, Carry | Parity | Auxiliary | Sign);
        Case("DAA 00AC", 0x0012, Carry | Parity | Auxiliary);
        Case("DAA FFF9", 0xFF5F, Carry | Parity | Auxiliary);
        Case("DAA FFF8 after POPF 1", 0xFF58, Carry);
        Case("DAA FF8B after POPF 0", 0xFF91, Auxiliary | Sign);
        Case("DAA 0082 after POPF 0", 0x0082, Parity | Sign);
        Case("DAA CD3C", 0xCD42, Parity | Auxiliary);
        Case("DAA 3F00", 0x3F06, Parity | Auxiliary);
        Case("DAS 00AC", 0x0046, Carry | Auxiliary);
        Case("DAS FFF9", 0xFF93, Carry | Parity | Auxiliary | Sign);
        Case("DAS FFF8 after POPF 1", 0xFF98, Carry | Sign);
        Case("DAS FF8B after POPF 0", 0xFF85, Auxiliary | Sign);
        Case("DAS 0082 after POPF 0", 0x0082, Parity | Sign);
        Case("DAS 059A", 0x0534, Carry | Auxiliary);
        Case("DAS 54F6", 0x5490, Carry | Parity | Auxiliary | Sign);

        const ushort preserved = Carry | Parity | Auxiliary | Sign;
        Word(result, 48, 0x007F, "CBW FF7F", preserved);
        result.Word(50, 0, "CBW FF7F: DX");
        Word(result, 52, 0xFF80, "CBW 0080", preserved);
        result.Word(54, 0, "CBW 0080: DX");
        Word(result, 56, 0xFFED, "CBW F1ED", preserved);
        result.Word(58, 0, "CBW F1ED: DX");
        Word(result, 60, 0x8000, "CWD 8000", preserved);
        result.Word(62, 0xFFFF, "CWD 8000: DX");
        Word(result, 64, 0x7FFF, "CWD 7FFF", preserved);
        result.Word(66, 0, "CWD 7FFF: DX");
        Word(result, 68, 0x43F1, "CWD 43F1", preserved);
        result.Word(70, 0, "CWD 43F1: DX");
        return result;
    }

    internal static MemoryExpectations Multiply() {
        MemoryExpectations result = new(192);
        Word(result, 0, 0x15, "MUL BX (AX)", 0);
        result.Word(2, 0, "MUL BX high DX");
        Word(result, 4, 0x5CE0, "MUL DX (AX)", Carry | Overflow);
        result.Word(6, 0xA31F, "MUL DX high DX");
        result.Word(8, 1, "MUL memory factor");
        Word(result, 10, 0xFFFF, "MUL word [8] (AX)", 0);
        result.Word(12, 0, "MUL [8] high DX");
        result.Word(14, 0xFFFF, "MUL memory factor");
        Word(result, 16, 1, "MUL word [14] (AX)", Carry | Overflow);
        result.Word(18, 0xFFFE, "MUL [14] high DX");
        result.Word(20, 0, "MUL factor BP");
        Word(result, 22, 0, "MUL BP (AX)", Zero);
        result.Word(24, 0, "MUL BP high DX");
        result.Word(26, 0xEEEB, "MUL factor SI");
        Word(result, 28, 0xA509, "MUL SI (AX)", Carry | Overflow);
        result.Word(30, 0x4220, "MUL SI high DX");
        Word(result, 32, 0x8C, "MUL BL (AX)", 0);
        result.Word(34, 0xFFFF, "MUL BL preserves DX");
        Word(result, 36, 0x23DC, "MUL CH (AX)", Carry | Overflow);
        result.Word(38, 0xFFFF, "MUL CH preserves DX");
        result.Byte(40, 1, "MUL byte factor");
        Word(result, 41, 0xFF, "MUL byte [40] (AX)", 0);
        result.Word(43, 0xFFFF, "MUL [40] preserves DX");
        result.Byte(45, 0xFF, "MUL byte factor");
        Word(result, 46, 0xFFFF, "MUL byte [45]: DX overwrites AX snapshot", Carry | Overflow);
        result.Word(48, 0, "MUL factor DX");
        Word(result, 50, 0, "MUL DL (AX)", Zero);
        result.Word(52, 0xEEEB, "MUL DH preserves SI");
        Word(result, 54, 0xB00D, "MUL DH (AX)", Carry | Overflow);
        result.Word(56, 0xF900, "MUL DH preserves DX");

        Word(result, 60, 0x15, "IMUL BX (AX)", 0);
        result.Word(62, 0, "IMUL BX high DX");
        Word(result, 64, 0x5CE0, "IMUL DX (AX)", 0);
        result.Word(66, 0, "IMUL DX high DX");
        result.Word(68, 1, "IMUL memory factor");
        Word(result, 70, 0xFFFF, "IMUL word [68] (AX)", Parity | Sign);
        result.Word(72, 0xFFFF, "IMUL [68] high DX");
        result.Word(74, 0xFFFF, "IMUL memory factor");
        Word(result, 76, 1, "IMUL word [74] (AX)", 0);
        result.Word(78, 0, "IMUL [74] high DX");
        result.Word(80, 0, "IMUL factor BP");
        Word(result, 82, 0, "IMUL BP (AX)", Parity | Zero);
        result.Word(84, 0, "IMUL BP high DX");
        result.Word(86, 0xEEEB, "IMUL factor SI");
        Word(result, 88, 0xA509, "IMUL SI (AX)", Carry | Parity | Sign | Overflow);
        result.Word(90, 0xFB45, "IMUL SI high DX");
        Word(result, 92, 0x8C, "IMUL BL (AX)", Carry | Sign | Overflow);
        result.Word(94, 0xFFFF, "IMUL BL preserves DX");
        Word(result, 96, 0xFFDC, "IMUL CH (AX)", Sign);
        result.Word(98, 0xFFFF, "IMUL CH preserves DX");
        result.Byte(100, 1, "IMUL byte factor");
        Word(result, 101, 0xFFFF, "IMUL byte [100] (AX)", Parity | Sign);
        result.Word(103, 0xFFFF, "IMUL [100] preserves DX");
        result.Byte(105, 0xFF, "IMUL byte factor");
        Word(result, 106, 0xFFFF, "IMUL byte [105]: DX overwrites AX snapshot", 0);
        result.Word(108, 0, "IMUL factor DX");
        Word(result, 110, 0, "IMUL DL (AX)", Parity | Zero);
        result.Word(112, 0xEEEB, "IMUL DH preserves SI");
        // DOSBox fixes AX for -75 * -7 = 525 (0x020D) and preserves the historical undefined non-CF/OF flags.
        Word(result, 114, 0x020D, "IMUL DH: -75 * -7 (AX)", Carry | Overflow);
        result.Word(116, 0xF900, "IMUL DH preserves DX");
        Word(result, 118, 0xF6, "AAD base 10", Parity | Sign);
        Word(result, 120, 0xED, "AAD base 12h", Parity | Sign);
        Word(result, 122, 0xFF, "AAD base FFh", Parity | Sign);
        Word(result, 124, 0xA8, "AAD base 39h", Sign);
        return result;
    }

    internal static MemoryExpectations Bitwise() {
        MemoryExpectations result = new(256);
        const ushort ioplOne = 1 << 12;
        const ushort notFlags = ioplOne | Carry | Auxiliary | Sign | Interrupt;

        Word(result, 32, 0x4218, "AND BX,AX", Parity);
        Word(result, 34, 0x2400, "AND CX,[2]", Parity);
        Word(result, 0, 0, "AND [0],CX", Parity | Zero);
        Word(result, 36, 0x4451, "AND AX,4571h", 0);
        Word(result, 38, 0x0208, "AND BX,27E9h", 0);
        result.PushFlags("AND [2],3549h", Parity);
        Byte(result, 40, 0x40, "AND AH,AL", 0);
        Byte(result, 41, 0, "AND CL,[1]", Parity | Zero);
        Byte(result, 3, 0x24, "AND [3],CH", Parity);
        Byte(result, 42, 0x40, "AND AL,46h", 0);
        Byte(result, 43, 8, "AND BL,2Dh", 0);
        Byte(result, 2, 0, "AND [2],C6h", Parity | Zero);

        result.Word(4, 0x30C0, "OR source word");
        Word(result, 44, 0xFDF7, "OR BX,AX", Sign);
        Word(result, 46, 0x7AE8, "OR CX,[4]", Parity);
        result.PushFlags("OR [6],AX", 0);
        Word(result, 48, 0x45E3, "OR AX,41C3h", 0);
        Word(result, 50, 0xBB7D, "OR DX,B05Dh", Parity | Sign);
        Word(result, 8, 0xFF6E, "OR [8],8D4Ch", Sign);
        Byte(result, 52, 0xE7, "OR AH,AL", Parity | Sign);
        Byte(result, 53, 0xF8, "OR CL,[5]", Sign);
        Byte(result, 6, 0xFF, "OR [6],CH", Parity | Sign);
        Byte(result, 54, 0xE3, "OR AL,43h", Sign);
        Byte(result, 55, 0xF7, "OR BL,57h", Sign);
        Byte(result, 7, 0x57, "OR [7],54h", 0);

        result.Word(10, 0x3939, "XOR source word");
        Word(result, 56, 0xCB0C, "XOR BX,AX", Parity | Sign);
        Word(result, 58, 0x123A, "XOR CX,[10]", Parity);
        result.PushFlags("XOR [12],AX", Parity);
        Word(result, 60, 0xEDB7, "XOR AX,3D03h", Parity | Sign);
        Word(result, 62, 0xA0CB, "XOR DX,632Dh", Sign);
        Word(result, 14, 0x4A80, "XOR [14],CF07h", 0);
        Byte(result, 64, 0x5A, "XOR AH,AL", Parity);
        Byte(result, 65, 0x03, "XOR CL,[11]", Parity);
        Byte(result, 12, 0xED, "XOR [12],CH", Parity | Sign);
        Byte(result, 66, 0x01, "XOR AL,B6h", 0);
        Byte(result, 67, 0xA2, "XOR BL,AEh", Sign);
        Byte(result, 13, 0x89, "XOR [13],DFh", Sign);

        result.Word(16, 0xA8A8, "TEST source word");
        Word(result, 68, 0xDBE1, "TEST BX,AX", Parity);
        Word(result, 70, 0x6549, "TEST CX,[16]", 0);
        Word(result, 18, 0x35F6, "TEST [18],AX", Parity);
        Word(result, 72, 0x4D37, "TEST AX,DC6Fh", Parity);
        Word(result, 74, 0x5CC4, "TEST DX,3046h", Parity);
        Word(result, 20, 0x4F00, "TEST [20],96E4h", Parity);
        Byte(result, 76, 0x4D, "TEST AH,AL", Parity);
        Byte(result, 77, 0x49, "TEST CL,[15]", Parity);
        result.PushFlags("TEST [16],CH", 0);
        Byte(result, 78, 0x37, "TEST AL,C0h", Parity | Zero);
        Byte(result, 79, 0xE1, "TEST BL,E0h", Sign);
        result.PushFlags("TEST [17],BBh", Sign);

        // DOSBox's NOT preserves IOPL bit 12 of POPF 12B1.
        Word(result, 80, 0x405A, "NOT DX", notFlags);
        Word(result, 22, 0xB419, "NOT word [22]", notFlags);
        Byte(result, 82, 0xA5, "NOT DL", notFlags);
        Word(result, 24, 0xE92D, "NOT byte [24] preserves adjacent E9h", notFlags);
        return result;
    }

    private static void Word(MemoryExpectations result, int offset, ushort value, string operation, ushort flags) {
        result.Word(offset, value, operation);
        result.PushFlags(operation, flags);
    }

    private static void Byte(MemoryExpectations result, int offset, byte value, string operation, ushort flags) {
        result.Byte(offset, value, operation);
        result.PushFlags(operation, flags);
    }
}
