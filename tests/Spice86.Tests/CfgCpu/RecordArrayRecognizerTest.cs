namespace Spice86.Tests.CfgCpu;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Visitor;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Shared.Emulator.Memory;

using System.Collections.Generic;
using System.Linq;

using Xunit;

/// <summary>
/// Tests of <see cref="RecordArrayRecognizer"/>: the backward walk from a
/// <c>call word [cs:di+0x0C]</c> site must reach the search loop even when an unproductive
/// predecessor branch (a call whose uncrossed callee has many callers, like Dune's DBB2)
/// fans out into tens of dead-end paths. The path budget must cover both.
/// </summary>
public class RecordArrayRecognizerTest : SpeculativeTestBase {
    private const ushort FindEntry = 0x0200;
    private const ushort CallA = 0x0300;
    private const ushort Site = 0x0303;
    private const ushort CallB = 0x0400;
    private const ushort Decoy = 0x0500;
    private const ushort DecoyCallers = 0x0600;
    private const ushort ListBase = 0x0400;

    private RecordArrayRecognizer CreateRecognizer() =>
        new(NodeIndex, _ => (ushort)RegisterBits.AllExceptCs, new MemoryInstructionMatcher(Memory));

    /// <summary>find_p: <c>mov di,list; mov cx,2; l: cmp [cs:di],al; je hit; add di,14; loop l;
    /// clc; ret; hit: stc; ret</c>. Every edge the backward walk needs is wired.</summary>
    private List<CfgInstruction> DecodeFind() {
        List<CfgInstruction> nodes = DecodeRoutine(FindEntry,
            0xBF, 0x00, 0x04,             // 0200 mov di,0x0400
            0xB9, 0x02, 0x00,             // 0203 mov cx,2
            0x2E, 0x38, 0x05,             // 0206 l: cmp byte [cs:di],al
            0x74, 0x07,                   // 0209 je hit (->0212)
            0x83, 0xC7, 0x0E,             // 020B add di,14
            0xE2, 0xF6,                   // 020E loop l (->0206)
            0xF8,                         // 0210 clc
            0xC3,                         // 0211 ret (miss)
            0xF9,                         // 0212 hit: stc
            0xC3);                        // 0213 ret
        for (int i = 1; i < nodes.Count; i++) {
            WireEdge(nodes[i - 1], nodes[i]);
        }
        // The head's predecessors are mov cx (entry) and the loop back edge.
        WireEdge(nodes[5], nodes[2]);
        // The hit return is reached through the taken je, not by fall-through: rewire.
        nodes[8].Predecessors.Remove(nodes[7]);
        nodes[8].Successors.Remove(nodes[7]);
        WireEdge(nodes[3], nodes[8]);
        return nodes;
    }

    private CfgInstruction DecodeCall(ushort at, ushort target) {
        short rel = (short)(target - (at + 3));
        return DecodeRoutine(at, 0xE8, (byte)rel, (byte)(rel >> 8))[0];
    }

    /// <summary>The site <c>call word [cs:di+0x0C]</c> at <see cref="Site"/> with two call
    /// predecessors, both with a CallToReturn edge to it and a single static callee: callA to
    /// find_p (the productive path) and callB to decoy, a callee whose return has 40 callers
    /// (the D93E fan-out that eats the path budget).</summary>
    private CfgInstruction BuildSite() {
        DecodeFind();
        CfgInstruction callA = DecodeCall(CallA, FindEntry);
        CfgInstruction site = DecodeRoutine(Site, 0x2E, 0xFF, 0x95, 0x0C, 0x00)[0];
        CfgInstruction callB = DecodeCall(CallB, Decoy);
        CfgInstruction decoyRet = DecodeRoutine(Decoy, 0xC3)[0];
        // The decoy is wired first: its dead-end fan-out is enumerated before the productive path.
        WireEdge(callB, site);
        WireEdge(callA, site);
        callB.SuccessorsPerType[InstructionSuccessorType.CallToReturn] = new HashSet<ICfgNode> { site };
        callA.SuccessorsPerType[InstructionSuccessorType.CallToReturn] = new HashSet<ICfgNode> { site };
        WireEdge(callB, decoyRet);
        for (int i = 0; i < 40; i++) {
            CfgInstruction caller = DecodeCall((ushort)(DecoyCallers + i * 3), Decoy);
            WireEdge(caller, decoyRet);
        }
        return site;
    }

    [Fact]
    public void DecoyFanOutBeforeTheLoopPathDoesNotDropTheList() {
        CfgInstruction site = BuildSite();
        RecordArrayRecognizer.RecordArrayShape? shape = CreateRecognizer().Recognize(site);
        Assert.NotNull(shape);
        Assert.Contains(shape.Lists,
            list => list.Base == ListBase && list.Stride == 0x0E && list.CountConstant == 2);
    }

    [Fact]
    public void DiagnosticsReportTheUncrossedCallsAndTheCounts() {
        CfgInstruction site = BuildSite();
        RecordArrayRecognizer.WalkDiagnostics diagnostics = new();
        RecordArrayRecognizer.RecordArrayShape? shape = CreateRecognizer().Recognize(site, diagnostics);
        Assert.NotNull(shape);
        Assert.True(diagnostics.PathsUsed > 40, $"expected the decoy fan-out in {diagnostics.PathsUsed} paths");
        Assert.True(diagnostics.NodeVisits > 0);
        Assert.Equal(0, diagnostics.PathsTruncated);
        Assert.Contains(diagnostics.UncrossedCalls,
            call => call.CallSite == new SegmentedAddress(Seg, CallA)
                && call.Callee == new SegmentedAddress(Seg, FindEntry)
                && call.Mask == (ushort)RegisterBits.AllExceptCs);
        Assert.Contains(diagnostics.UncrossedCalls,
            call => call.CallSite == new SegmentedAddress(Seg, CallB)
                && call.Callee == new SegmentedAddress(Seg, Decoy));
    }

    [Fact]
    public void DecoyFanOutAloneGivesNothing() {
        CfgInstruction site = BuildSite();
        site.Predecessors.Remove(NodeIndex.GetAtAddress(new SegmentedAddress(Seg, CallA)).Single());
        Assert.Null(CreateRecognizer().Recognize(site));
    }
}
