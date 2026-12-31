namespace Spice86.Tests.CfgCpu;

using System.Globalization;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction.ControlFlow;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Visitor;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionRenderer;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Utils;

using Xunit;

/// <summary>
/// The static successors <see cref="Core.Emulator.CPU.CfgCpu.Parser.InstructionParser.ParseInstructionAt"/>
/// registers on a parsed instruction, and the interrupt shadow it adds to one that writes SS.
/// </summary>
public sealed class InstructionParserTest : SpeculativeTestBase {
    private CfgInstruction WriteBytesAndParse(SegmentedAddress address, params byte[] bytes) {
        uint physAddr = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset);
        for (int i = 0; i < bytes.Length; i++) {
            Memory.UInt8[physAddr + (uint)i] = bytes[i];
        }
        return Parser.ParseInstructionAt(address);
    }

    [Fact]
    public void RenderInstruction_TurkishCulture_KeepsAsciiMnemonicAndRegister() {
        CfgInstruction instruction = WriteBytesAndParse(new SegmentedAddress(0, 0x100), 0x46);
        AstInstructionRenderer renderer = new(AsmRenderingConfig.Create(AsmRenderingStyle.DosBox));
        CultureInfo previous = CultureInfo.CurrentCulture;
        try {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            instruction.DisplayAst.Accept(renderer).Should().Be("inc  si");
        } finally {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("mov ss, ax", new byte[] { 0x8E, 0xD0 })]
    [InlineData("mov ss, [bx]", new byte[] { 0x8E, 0x17 })]
    [InlineData("pop ss", new byte[] { 0x17 })]
    [InlineData("o32 pop ss", new byte[] { 0x66, 0x17 })]
    [InlineData("lss sp, [bx]", new byte[] { 0x0F, 0xB2, 0x27 })]
    [InlineData("lss esp, [bx]", new byte[] { 0x66, 0x0F, 0xB2, 0x27 })]
    public void InstructionThatWritesSsStartsTheInterruptShadowBeforeItMovesIp(string assembly, byte[] bytes) {
        CfgInstruction parsed = WriteBytesAndParse(new SegmentedAddress(0, 0x100), bytes);

        BlockNode root = parsed.ExecutionAst.Should().BeOfType<BlockNode>(assembly).Subject;
        root.Statements.Should().ContainSingle(statement => statement is SetInterruptShadowNode, assembly);
        root.Statements[^2].Should().BeOfType<SetInterruptShadowNode>(assembly);
        root.Statements[^1].Should().BeOfType<MoveIpNextNode>(assembly);
    }

    [Theory]
    [InlineData("mov ds, ax", new byte[] { 0x8E, 0xD8 })]
    [InlineData("mov ax, ss", new byte[] { 0x8C, 0xD0 })]
    [InlineData("mov [ss:bx], ax", new byte[] { 0x36, 0x89, 0x07 })]
    [InlineData("push ss", new byte[] { 0x16 })]
    [InlineData("pop ds", new byte[] { 0x1F })]
    [InlineData("lds sp, [bx]", new byte[] { 0xC5, 0x27 })]
    public void InstructionThatDoesNotWriteSsStartsNoInterruptShadow(string assembly, byte[] bytes) {
        CfgInstruction parsed = WriteBytesAndParse(new SegmentedAddress(0, 0x100), bytes);

        InterruptShadowDetectorVisitor.StartsInterruptShadow(parsed.ExecutionAst).Should().BeFalse(assembly);
    }

    [Fact]
    public void StiEndsItsBlockButFallsThroughToTheNextInstructionInMemory() {
        SegmentedAddress address = new(0, 0x100);
        CfgInstruction parsed = WriteBytesAndParse(address, 0xFB);

        parsed.IsBlockTerminator.Should().BeTrue();
        parsed.StaticSuccessorAddresses.Should().Equal(new SegmentedAddress(0, 0x101));
    }

    [Fact]
    public void PopfEndsItsBlockButFallsThroughToTheNextInstructionInMemory() {
        SegmentedAddress address = new(0, 0x100);
        CfgInstruction parsed = WriteBytesAndParse(address, 0x9D);

        parsed.IsBlockTerminator.Should().BeTrue();
        parsed.StaticSuccessorAddresses.Should().Equal(new SegmentedAddress(0, 0x101));
    }

    [Fact]
    public void PopfdEndsItsBlockButFallsThroughToTheNextInstructionInMemory() {
        SegmentedAddress address = new(0, 0x100);
        CfgInstruction parsed = WriteBytesAndParse(address, 0x66, 0x9D);

        parsed.IsBlockTerminator.Should().BeTrue();
        parsed.StaticSuccessorAddresses.Should().Equal(new SegmentedAddress(0, 0x102));
    }

    [Fact]
    public void RetRegistersNoStaticSuccessor() {
        SegmentedAddress address = new(0, 0x100);
        CfgInstruction parsed = WriteBytesAndParse(address, 0xC3);

        parsed.StaticSuccessorAddresses.Should().BeEmpty();
    }
}
