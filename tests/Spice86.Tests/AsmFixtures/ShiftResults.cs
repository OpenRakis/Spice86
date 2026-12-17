namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.Memory;
using static Spice86.Core.Emulator.CPU.Flags;

// Reference values from Artem Litvinovich's Zet CPU tests; see Resources/cpuTests/LICENSE.
internal static class ShiftResults {
    internal static MemoryExpectations Rotate() {
        MemoryExpectations result = new(160, segment: MemoryMap.FreeMemoryStartSegment);
        Group(result, 0, "RCL", 8,
            (0x76BC, 0), (0x40E4, 0), (0xC8A7, 0), (0xD914, Carry), (0xA7E4, Overflow),
            (0xE791, Carry), (0x7D7C, Overflow | Carry), (0xAD2F, Carry), (0x5941, 0), (0x6F36, 0));
        Group(result, 1, "RCR", 5,
            (0x0AEB, 0), (0x4D5B, Overflow | Carry), (0x8307, Overflow | Carry), (0x183E, 0), (0x7418, Overflow),
            (0xC28B, 0), (0x1D8D, 0), (0x5214, Overflow), (0x7EA9, Overflow), (0x28E0, 0));
        Group(result, 2, "ROL", 4,
            (0x041A, 0), (0x51BA, 0), (0x8D5A, 0), (0x46AD, Overflow | Carry), (0xD5A8, Overflow),
            (0x74AD, Overflow | Carry), (0x9348, Carry), (0x1680, 0), (0x9D84, Overflow), (0x4874, 0));
        Group(result, 3, "ROR", 4,
            (0x792F, Overflow), (0x80A8, Overflow | Carry), (0x2EB5, Overflow | Carry), (0x5D6A, Overflow), (0x52EB, Overflow),
            (0x7723, Overflow), (0xC5AB, Carry), (0xAED9, Overflow | Carry), (0x4211, 0), (0xC7EF, Carry));
        return result;
    }

    internal static MemoryExpectations Shifts() {
        MemoryExpectations result = new(128);
        Group(result, 0, "SHL", 8,
            (0xDD8A, Sign | Overflow), (0xA670, Sign | Overflow), (0xB1A8, Sign | Overflow), (0x0000, Parity | Zero),
            (0xA800, Carry | Parity | Sign), (0x31E0, Carry | Sign), (0x8493, Parity | Sign | Overflow), (0x66C0, Parity),
            (0x9580, Carry | Sign), (0x6480, Carry | Sign));
        Group(result, 1, "SAR", 5,
            (0xFDB9, Sign), (0x0F5D, Carry), (0xDFB9, Carry), (0xFFFF, Carry | Parity | Sign),
            (0xFEFD, Carry | Sign), (0x7402, Carry), (0x3388, Parity), (0xE5D4, Sign),
            (0x93FF, Parity | Sign), (0x6EFF, Carry | Parity | Sign));
        Group(result, 2, "SHR", 4,
            (0x3DD0, Carry), (0x5D55, Parity | Overflow), (0x54E8, Parity | Overflow), (0x0000, Parity | Zero),
            (0x054E, Carry | Parity), (0x3403, Parity), (0x0B28, 0), (0x1D26, Carry | Parity),
            (0x0400, Parity | Zero), (0x8D00, Parity | Zero));
        return result;
    }

    // Each group stores four in-place operands, six register snapshots and ten descending PUSHFs.
    private static void Group(MemoryExpectations result, int group, string mnemonic, int count,
        params (ushort Snapshot, ushort Flags)[] cases) {
        int memory = group * 8;
        int register = 32 + group * 12;
        int index = 0;
        void Check(int offset, string operand) {
            (ushort snapshot, ushort flags) = cases[index++];
            string operation = $"{mnemonic} {operand}";
            result.Word(offset, snapshot, operation);
            result.PushFlags(operation, flags);
        }
        string countedMemoryOperand = "word [mem+2],CL=4";
        if (mnemonic is "SHL" or "SAR" or "SHR") {
            countedMemoryOperand = "byte [mem+2],CL=4 (low byte)";
        }
        Check(register, "AX,1");
        Check(memory, "word [mem],1");
        Check(register + 2, "BX,CL=0");
        Check(register + 4, "DX,CL=0xFF");
        Check(register + 6, $"BX,CL={count}");
        Check(memory + 2, countedMemoryOperand);
        Check(register + 8, "AH,1 (AX)");
        Check(memory + 4, "byte [mem+5],1 (high byte)");
        Check(register + 10, "DL,CL=7 (DX)");
        Check(memory + 6, "byte [mem+6],CL=7 (low byte)");
    }
}
