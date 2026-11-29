namespace Spice86.Tests.CfgCpu;

using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;

using Xunit;

/// <summary>
/// Tests of <see cref="CalleeReturnScanner"/> for the <c>push bp; mov bp,sp</c> frame: <c>mov sp,bp</c>
/// restores the stack only while BP still holds the frame.
/// </summary>
public class CalleeReturnScannerTest : SpeculativeTestBase {
    private CalleeReturnScanner.Outcome Scan(ushort entry) =>
        new CalleeReturnScanner(NodeIndex).Scan(At(entry), _ => true).Outcome;

    [Fact]
    public void FrameRestoredFromBpReturnsBalanced() {
        // push bp; mov bp,sp; sub sp,4; mov sp,bp; pop bp; ret
        DecodeRoutine(0x100, 0x55, 0x89, 0xE5, 0x83, 0xEC, 0x04, 0x89, 0xEC, 0x5D, 0xC3);
        Assert.Equal(CalleeReturnScanner.Outcome.Near, Scan(0x100));
    }

    [Fact]
    public void BpReloadedFromAnotherRegisterBreaksTheFrame() {
        // push bp; mov bp,sp; mov bp,ax; mov sp,bp; pop bp; ret - mov sp,bp reads AX, not the frame
        DecodeRoutine(0x100, 0x55, 0x89, 0xE5, 0x89, 0xC5, 0x89, 0xEC, 0x5D, 0xC3);
        Assert.Equal(CalleeReturnScanner.Outcome.Refused, Scan(0x100));
    }

    [Fact]
    public void CmpAndBranchReturnBalanced() {
        // cmp ax,1; je +1; inc ax; ret - a comparison is no stack effect
        DecodeRoutine(0x100, 0x83, 0xF8, 0x01, 0x74, 0x01, 0x40, 0xC3);
        Assert.Equal(CalleeReturnScanner.Outcome.Near, Scan(0x100));
    }

    [Fact]
    public void TestAndBranchReturnBalanced() {
        // test al,1; jz +1; nop; ret
        DecodeRoutine(0x100, 0xA8, 0x01, 0x74, 0x01, 0x90, 0xC3);
        Assert.Equal(CalleeReturnScanner.Outcome.Near, Scan(0x100));
    }

    [Fact]
    public void RepStringOpReturnsBalanced() {
        // push di; rep stosb; pop di; ret - the string op writes no register the scan tracks
        DecodeRoutine(0x100, 0x57, 0xF3, 0xAA, 0x5F, 0xC3);
        Assert.Equal(CalleeReturnScanner.Outcome.Near, Scan(0x100));
    }

    [Fact]
    public void PortIoReturnsBalanced() {
        // out dx,al; in al,dx; ret - port I/O writes no stack register
        DecodeRoutine(0x100, 0xEE, 0xEC, 0xC3);
        Assert.Equal(CalleeReturnScanner.Outcome.Near, Scan(0x100));
    }

    [Fact]
    public void CmpsbReturnsBalanced() {
        // cmpsb; ret
        DecodeRoutine(0x100, 0xA6, 0xC3);
        Assert.Equal(CalleeReturnScanner.Outcome.Near, Scan(0x100));
    }

    [Fact]
    public void MovSpFromAxIsStillRefused() {
        // cmp ax,1; mov sp,ax; ret - an SP write no shape accounts for
        DecodeRoutine(0x100, 0x83, 0xF8, 0x01, 0x89, 0xC4, 0xC3);
        Assert.Equal(CalleeReturnScanner.Outcome.Refused, Scan(0x100));
    }

    [Fact]
    public void ReturnAddressStoreIsStillRefused() {
        // cmp ax,1; mov bp,sp; mov word [bp+0],ax; ret - [bp+0] is the near return address
        DecodeRoutine(0x100, 0x83, 0xF8, 0x01, 0x89, 0xE5, 0x89, 0x46, 0x00, 0xC3);
        Assert.Equal(CalleeReturnScanner.Outcome.Refused, Scan(0x100));
    }

    [Fact]
    public void DivAndMovAhReturnBalanced() {
        // div cl; mov ah,3; ret - writing AH is not writing SP (8-bit high registers share
        // the hardware encoding of SP/BP/SI/DI)
        DecodeRoutine(0x100, 0xF6, 0xF1, 0xB4, 0x03, 0xC3);
        Assert.Equal(CalleeReturnScanner.Outcome.Near, Scan(0x100));
    }
    [Fact]
    public void AamThenRetReturnsBalanced() {
        // aam; ret - the division-error throw writes no register
        DecodeRoutine(0x100, 0xD4, 0x0A, 0xC3);
        Assert.Equal(CalleeReturnScanner.Outcome.Near, Scan(0x100));
    }

}
