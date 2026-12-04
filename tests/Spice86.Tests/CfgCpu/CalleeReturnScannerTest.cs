namespace Spice86.Tests.CfgCpu;

using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Shared.Emulator.Memory;

using Xunit;

/// <summary>
/// Tests of <see cref="CalleeReturnScanner"/> for the <c>push bp; mov bp,sp</c> frame: <c>mov sp,bp</c>
/// restores the stack only while BP still holds the frame.
/// </summary>
public class CalleeReturnScannerTest : SpeculativeTestBase {
    private CalleeReturnScanner.ScanResult ScanDetailed(ushort entry,
        Func<CfgInstruction, bool>? callMayReturn = null,
        Func<CfgInstruction, SegmentedAddress, bool>? targetMayReturn = null) =>
        new CalleeReturnScanner(NodeIndex).Scan(At(entry),
            callMayReturn ?? (_ => true),
            targetMayReturn ?? ((_, _) => true));

    private CalleeReturnScanner.Outcome Scan(ushort entry) => ScanDetailed(entry).Outcome;

    private static void WireNormalEdge(CfgInstruction from,
        CfgInstruction to) {
        WireEdge(from, to);
        if (!from.SuccessorsPerType.TryGetValue(InstructionSuccessorType.Normal, out ISet<ICfgNode>? targets)) {
            targets = new HashSet<ICfgNode>();
            from.SuccessorsPerType[InstructionSuccessorType.Normal] = targets;
        }
        targets.Add(to);
    }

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

    [Fact]
    public void IndirectJumpFollowsEveryKnownTarget() {
        // jmp bx, with two known targets that both end in ret
        List<CfgInstruction> jump = DecodeRoutine(0x100, 0xFF, 0xE3);
        CfgInstruction target1 = DecodeRoutine(0x200, 0xC3)[0];
        CfgInstruction target2 = DecodeRoutine(0x201, 0xC3)[0];
        WireNormalEdge(jump[0], target1);
        WireNormalEdge(jump[0], target2);

        Assert.Equal(CalleeReturnScanner.Outcome.Near, Scan(0x100));
    }

    [Fact]
    public void IndirectJumpWithNoKnownTargetIsRefused() {
        DecodeRoutine(0x100, 0xFF, 0xE3);

        CalleeReturnScanner.ScanResult result = ScanDetailed(0x100);

        Assert.Equal(CalleeReturnScanner.Outcome.Refused, result.Outcome);
        Assert.Equal("indirect transfer with no known target", result.Reason);
    }

    [Fact]
    public void IndirectJumpRefusesWhenOneTargetIsUnbalanced() {
        List<CfgInstruction> jump = DecodeRoutine(0x100, 0xFF, 0xE3);
        CfgInstruction balanced = DecodeRoutine(0x200, 0xC3)[0];
        CfgInstruction unbalanced = DecodeRoutine(0x201, 0x50, 0xC3)[0];
        WireNormalEdge(jump[0], balanced);
        WireNormalEdge(jump[0], unbalanced);

        CalleeReturnScanner.ScanResult result = ScanDetailed(0x100);

        Assert.Equal(CalleeReturnScanner.Outcome.Refused, result.Outcome);
        Assert.Equal("unbalanced path (+2)", result.Reason);
    }

    [Fact]
    public void IndirectCallStepsOverWhenEveryKnownTargetReturns() {
        // call bp; ret, with two known targets that both end in ret
        List<CfgInstruction> routine = DecodeRoutine(0x100, 0xFF, 0xD5, 0xC3);
        CfgInstruction target1 = DecodeRoutine(0x200, 0xC3)[0];
        CfgInstruction target2 = DecodeRoutine(0x201, 0xC3)[0];
        WireNormalEdge(routine[0], target1);
        WireNormalEdge(routine[0], target2);

        Assert.Equal(CalleeReturnScanner.Outcome.Near, Scan(0x100));
    }

    [Fact]
    public async Task LoopPushingEveryLapIsRefusedInsteadOfWalkingForever() {
        // next: xor dx,dx; div bx; push dx; inc cx; or ax,ax; jz print; jmp next
        // print: pop dx; nop; loop print; ret
        DecodeRoutine(0x100, 0x31, 0xD2, 0xF7, 0xF3, 0x52, 0x41, 0x09, 0xC0,
            0x74, 0x02, 0xEB, 0xF4, 0x5A, 0x90, 0xE2, 0xFB, 0xC3);

        Task<CalleeReturnScanner.ScanResult> scanTask = Task.Run(() => ScanDetailed(0x100));

        Task completed = await Task.WhenAny(scanTask,
            Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.Same(scanTask, completed);
        CalleeReturnScanner.ScanResult result = await scanTask;
        Assert.Equal(CalleeReturnScanner.Outcome.Refused, result.Outcome);
        Assert.Equal("over 2048 path states", result.Reason);
    }

    [Fact]
    public void IndirectCallIsBlockedOnTheFirstTargetNotKnownToReturn() {
        List<CfgInstruction> routine = DecodeRoutine(0x100, 0xFF, 0xD5, 0xC3);
        CfgInstruction target1 = DecodeRoutine(0x200, 0xC3)[0];
        CfgInstruction target2 = DecodeRoutine(0x201, 0xC3)[0];
        WireNormalEdge(routine[0], target1);
        WireNormalEdge(routine[0], target2);

        CalleeReturnScanner.ScanResult result = ScanDetailed(0x100,
            targetMayReturn: (_, target) => target != At(0x201));

        Assert.Equal(CalleeReturnScanner.Outcome.Refused, result.Outcome);
        Assert.Equal(new BlockedOn(At(0x201), ReturnDistance.Near), result.BlockedOn);
    }

    [Fact]
    public void DirectNestedCallIsBlockedOnItsCallee() {
        // call 0x0200; ret
        DecodeRoutine(0x100, 0xE8, 0xFD, 0x00, 0xC3);
        DecodeRoutine(0x200, 0xC3);

        CalleeReturnScanner.ScanResult result = ScanDetailed(0x100, callMayReturn: _ => false);

        Assert.Equal(CalleeReturnScanner.Outcome.Refused, result.Outcome);
        Assert.Equal(new BlockedOn(At(0x200), ReturnDistance.Near), result.BlockedOn);
    }
}
