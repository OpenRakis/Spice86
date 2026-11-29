namespace Spice86.Tests.CfgCpu;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Visitor;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Shared.Emulator.Memory;

using Xunit;

/// <summary>
/// Direct tests of <see cref="RegisterWriteSet.MayWrite"/> on hand-assembled instructions: the
/// mask must name exactly the written registers where the shape is understood, and the full
/// all-but-CS mask anywhere it is not.
/// </summary>
public class RegisterWriteSetTest : SpeculativeTestBase {

    private CfgInstruction Parse(params byte[] opcodes) {
        uint physical = (uint)(Seg * 16 + 0x100);
        for (int i = 0; i < opcodes.Length; i++) {
            Memory.UInt8[physical + (uint)i] = opcodes[i];
        }
        return Parser.ParseInstructionAt(new SegmentedAddress(Seg, 0x100));
    }

    private static ushort Regs(params RegisterBits[] bits) {
        ushort mask = 0;
        foreach (RegisterBits bit in bits) {
            mask |= (ushort)bit;
        }
        return mask;
    }

    private static ushort AllExcept(params RegisterBits[] bits) =>
        (ushort)((ushort)RegisterBits.All & ~Regs(bits));

    [Fact]
    public void MovRegImmediateMarksOnlyThatRegister() {
        // mov di,0x1234
        Assert.Equal(Regs(RegisterBits.Di), RegisterWriteSet.MayWrite(Parse(0xBF, 0x34, 0x12)));
    }

    [Fact]
    public void MovReg8HighMarksWholeRegister() {
        // mov ah,0x05
        Assert.Equal(Regs(RegisterBits.Ax), RegisterWriteSet.MayWrite(Parse(0xB4, 0x05)));
    }

    [Fact]
    public void MovToSegmentRegisterMarksSegment() {
        // mov ds,ax
        Assert.Equal(Regs(RegisterBits.Ds), RegisterWriteSet.MayWrite(Parse(0x8E, 0xD8)));
    }

    [Fact]
    public void XchgMarksSwappedRegisters() {
        // xchg ax,bx - expands to temp/assign statements naming AX and BX
        Assert.Equal(Regs(RegisterBits.Ax, RegisterBits.Bx), RegisterWriteSet.MayWrite(Parse(0x93)));
    }

    [Fact]
    public void AddRegImmediateMarksRegister() {
        // add ax,0x0300
        Assert.Equal(Regs(RegisterBits.Ax), RegisterWriteSet.MayWrite(Parse(0x05, 0x00, 0x03)));
    }

    [Fact]
    public void CompareWritesNothing() {
        // cmp ax,0x0002
        Assert.Equal(0, RegisterWriteSet.MayWrite(Parse(0x3D, 0x02, 0x00)));
    }

    [Fact]
    public void MemoryWriteMarksNoRegister() {
        // mov [bx],ax
        Assert.Equal(0, RegisterWriteSet.MayWrite(Parse(0x89, 0x07)));
    }

    [Fact]
    public void PopRegisterMarksRegisterAndSp() {
        // pop ax - the popped value is a StackCallValueNode that increments SP
        Assert.Equal(Regs(RegisterBits.Ax, RegisterBits.Sp), RegisterWriteSet.MayWrite(Parse(0x58)));
    }

    [Fact]
    public void PopMemoryMarksSp() {
        // pop word [bx] - the memory target marks nothing, the pop still writes SP
        Assert.Equal(Regs(RegisterBits.Sp), RegisterWriteSet.MayWrite(Parse(0x8F, 0x07)));
    }

    [Fact]
    public void MovRegRegMarksOnlyTarget() {
        // mov ax,bx - the source register is a pure read
        Assert.Equal(Regs(RegisterBits.Ax), RegisterWriteSet.MayWrite(Parse(0x89, 0xD8)));
    }

    [Fact]
    public void MovRegMemMarksOnlyTarget() {
        // mov ax,[bx+si+4] - pointer segment/offset reads are pure
        Assert.Equal(Regs(RegisterBits.Ax), RegisterWriteSet.MayWrite(Parse(0x8B, 0x40, 0x04)));
    }

    [Fact]
    public void PushMarksOnlySp() {
        // push ax - pushing a pure register read only moves SP
        Assert.Equal(Regs(RegisterBits.Sp), RegisterWriteSet.MayWrite(Parse(0x50)));
    }

    [Fact]
    public void PushaMarksOnlySp() {
        // pusha - the pushed values are reads; only SP changes
        Assert.Equal(Regs(RegisterBits.Sp), RegisterWriteSet.MayWrite(Parse(0x60)));
    }

    [Fact]
    public void PopaMarksAllGeneralRegisters() {
        // popa - every general register is reloaded, SP included
        Assert.Equal((ushort)RegisterBits.AllGeneralPurpose, RegisterWriteSet.MayWrite(Parse(0x61)));
    }

    [Fact]
    public void LeaveMarksSpAndBp() {
        // leave - SP takes BP's value and BP is popped
        Assert.Equal(Regs(RegisterBits.Sp, RegisterBits.Bp), RegisterWriteSet.MayWrite(Parse(0xC9)));
    }

    [Fact]
    public void CallIsConservative() {
        // call 0x0200
        Assert.Equal((ushort)RegisterBits.AllExceptCs, RegisterWriteSet.MayWrite(Parse(0xE8, 0x00, 0x01)));
    }

    [Fact]
    public void IntIsConservative() {
        // int 0x21
        Assert.Equal((ushort)RegisterBits.AllExceptCs, RegisterWriteSet.MayWrite(Parse(0xCD, 0x21)));
    }

    [Fact]
    public void StringOpMarksIndexRegisters() {
        // movsb expands to explicit index increments; the assignments name SI and DI
        Assert.Equal(Regs(RegisterBits.Si, RegisterBits.Di), RegisterWriteSet.MayWrite(Parse(0xA4)));
    }

    [Fact]
    public void NearJumpWritesNothing() {
        // jmp 0x0200
        Assert.Equal(0, RegisterWriteSet.MayWrite(Parse(0xE9, 0x00, 0x01)));
    }

    [Fact]
    public void CensusOfNonStackInstructionsHasExactMasks() {
        ushort ax = Regs(RegisterBits.Ax);
        ushort axDx = Regs(RegisterBits.Ax, RegisterBits.Dx);
        List<(string Name, byte[] Bytes, ushort Expected)> cases = [
            ("aam", [0xD4, 0x0A], ax),
            ("aad", [0xD5, 0x0A], ax),
            ("div cl", [0xF6, 0xF1], ax),
            ("idiv cl", [0xF6, 0xF9], ax),
            ("mul cl", [0xF6, 0xE1], ax),
            ("imul cl", [0xF6, 0xE9], ax),
            ("div cx", [0xF7, 0xF1], axDx),
            ("idiv cx", [0xF7, 0xF9], axDx),
            ("mul cx", [0xF7, 0xE1], axDx),
            ("imul cx", [0xF7, 0xE9], axDx),
            ("cbw", [0x98], ax),
            ("cwd", [0x99], Regs(RegisterBits.Dx)),
            ("xlat", [0xD7], ax),
            ("lodsb", [0xAC], Regs(RegisterBits.Ax, RegisterBits.Si)),
            ("rep lodsb", [0xF3, 0xAC], Regs(RegisterBits.Ax, RegisterBits.Cx, RegisterBits.Si)),
            ("stosb", [0xAA], Regs(RegisterBits.Di)),
            ("rep stosb", [0xF3, 0xAA], Regs(RegisterBits.Cx, RegisterBits.Di)),
            ("movsb", [0xA4], Regs(RegisterBits.Si, RegisterBits.Di)),
            ("rep movsb", [0xF3, 0xA4], Regs(RegisterBits.Cx, RegisterBits.Si, RegisterBits.Di)),
            ("cmpsb", [0xA6], Regs(RegisterBits.Si, RegisterBits.Di)),
            ("rep cmpsb", [0xF3, 0xA6], Regs(RegisterBits.Cx, RegisterBits.Si, RegisterBits.Di)),
            ("scasb", [0xAE], Regs(RegisterBits.Di)),
            ("rep scasb", [0xF3, 0xAE], Regs(RegisterBits.Cx, RegisterBits.Di)),
            ("in al,dx", [0xEC], ax),
            ("out dx,al", [0xEE], 0),
            ("daa", [0x27], ax),
            ("das", [0x2F], ax),
            ("aaa", [0x37], ax),
            ("aas", [0x3F], ax),
            ("lahf", [0x9F], ax),
            ("sahf", [0x9E], 0),
            ("cld", [0xFC], 0),
            ("std", [0xFD], 0),
            ("cli", [0xFA], 0),
            ("sti", [0xFB], 0),
            ("xchg ax,bx", [0x93], Regs(RegisterBits.Ax, RegisterBits.Bx)),
            ("lea ax,[bx]", [0x8D, 0x07], ax),
            ("les ax,[bx]", [0xC4, 0x07], Regs(RegisterBits.Ax, RegisterBits.Es)),
            ("lds ax,[bx]", [0xC5, 0x07], Regs(RegisterBits.Ax, RegisterBits.Ds))
        ];
        List<string> failures = [];
        foreach ((string name, byte[] bytes, ushort expected) in cases) {
            CfgInstruction instruction = Parse(bytes);
            ushort mask = RegisterWriteSet.MayWrite(instruction, out IVisitableAstNode? unhandled);
            if ((mask & (ushort)RegisterBits.Sp) != 0) {
                failures.Add($"{name}: SP bit set");
            }
            if (mask == (ushort)RegisterBits.AllExceptCs) {
                failures.Add($"{name}: conservative mask through {unhandled?.GetType().Name ?? "unknown"}");
            }
            if (mask != expected) {
                failures.Add($"{name}: mask {mask:X4}, expected {expected:X4}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }
}
