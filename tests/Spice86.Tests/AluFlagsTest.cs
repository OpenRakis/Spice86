namespace Spice86.Tests;

using Spice86.Core.Emulator.CPU;
using Spice86.Shared.Emulator.Memory;
using Spice86.Tests.CfgCodeGeneration;

using Xunit;

public sealed class AluFlagsTest {
    [Fact]
    public void ByteFlagsMatchWidenedArithmetic() {
        for (int a = 0; a <= byte.MaxValue; a++) {
            for (int b = 0; b <= byte.MaxValue; b++) {
                byte left = (byte)a;
                byte right = (byte)b;
                Check(left, right, width: 8, AluFlags.AddCarry8(left, right), AluFlags.AddOverflow8(left, right),
                    AluFlags.SubOverflow8(left, right), AluFlags.AddAuxiliary8(left, right),
                    AluFlags.SubAuxiliary8(left, right), AluFlags.Parity8(left));
            }
        }
    }

    [Fact]
    public void WordFlagsMatchWidenedArithmetic() {
        foreach ((uint a, uint b) in AluAssignmentRewriteTest.Inputs("Add", BitWidth.WORD_16)) {
            ushort left = (ushort)a;
            ushort right = (ushort)b;
            Check(left, right, width: 16, AluFlags.AddCarry16(left, right), AluFlags.AddOverflow16(left, right),
                AluFlags.SubOverflow16(left, right), AluFlags.AddAuxiliary16(left, right),
                AluFlags.SubAuxiliary16(left, right), AluFlags.Parity16(left));
        }
    }

    [Fact]
    public void DoubleWordFlagsMatchWidenedArithmetic() {
        foreach ((uint a, uint b) in AluAssignmentRewriteTest.Inputs("Add", BitWidth.DWORD_32)) {
            Check(a, b, width: 32, AluFlags.AddCarry32(a, b), AluFlags.AddOverflow32(a, b),
                AluFlags.SubOverflow32(a, b), AluFlags.AddAuxiliary32(a, b),
                AluFlags.SubAuxiliary32(a, b), AluFlags.Parity32(a));
        }
    }

    private static void Check(long a, long b, int width, bool carry, bool addOverflow, bool subOverflow,
        bool addAuxiliary, bool subAuxiliary, bool parity) {
        long modulus = 1L << width;
        long limit = modulus / 2;
        long signedA = a < limit ? a : a - modulus;
        long signedB = b < limit ? b : b - modulus;
        long sum = signedA + signedB;
        long difference = signedA - signedB;
        Assert.Equal(a + b >= modulus, carry);
        Assert.Equal(sum < -limit || sum >= limit, addOverflow);
        Assert.Equal(difference < -limit || difference >= limit, subOverflow);
        Assert.Equal(a % 16 + b % 16 >= 16, addAuxiliary);
        Assert.Equal(a % 16 < b % 16, subAuxiliary);
        Assert.Equal(Convert.ToString((byte)a, 2).Count(bit => bit == '1') % 2 == 0, parity);
    }
}
