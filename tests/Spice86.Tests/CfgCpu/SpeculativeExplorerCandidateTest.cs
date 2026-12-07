namespace Spice86.Tests.CfgCpu;

using FluentAssertions;

using NSubstitute;

using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.Registers;
using Spice86.Core.Emulator.LoadableFile;
using Spice86.Core.Emulator.InterruptHandlers;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.InterruptHandlers.Dos;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Utils;

using System.Collections.Generic;
using System.Linq;

using Xunit;

/// <summary>
/// Tests for the candidate-based discovery entry points of <see cref="SpeculativeExplorer"/>:
/// source tracking, trusted-bytes gating, pending candidates and retry, the no-poison rule for
/// non-static sources, refused values and the per-site cap.
/// </summary>
public sealed class SpeculativeExplorerCandidateTest : SpeculativeTestBase {
    private const uint ImageStart = 0x2000;
    private const uint ImageSize = 0x200;

    private readonly SpeculativeExplorer _explorer;

    public SpeculativeExplorerCandidateTest() {
        _explorer = CreateExplorer();
    }

    private void RegisterImage() =>
        ImageRegistry.Register(new LoadedImage(LoadedImageKind.DosProgram, "TEST.COM",
            (ushort)(ImageStart >> 4), ImageStart, ImageSize, null));

    private CfgInstruction CreateTrigger() => CreateObservedNode(new SegmentedAddress(0x200, 0x10));


    private void InstallSingleServiceHandler(byte vector, Type handlerType) {
        InterruptServiceDeclarations declarations = InterruptServiceAttributes.Of(handlerType, null);
        IInterruptHandler handler = Substitute.For<IInterruptHandler>();
        handler.VectorNumber.Returns(vector);
        handler.Services.Returns(new HandlerServices.SingleService(declarations.SingleService!.Value.Entry));
        SegmentedAddress stubAddress = new(0xF000, 0x900);
        InstalledInterrupts.Register(handler, stubAddress);
        InterruptVectors[vector] = stubAddress;
    }

    private CfgInstruction DecodeObservedInterrupt(byte vector) {
        RegisterImage();
        uint physical = MemoryUtils.ToPhysicalAddress(0x200, 0x10);
        Memory.UInt8[physical] = 0xCD;
        Memory.UInt8[physical + 1] = vector;
        Memory.UInt8[physical + 2] = 0x90;
        CfgInstruction intNode = Parser.ParseInstructionAt(new SegmentedAddress(0x200, 0x10));
        NodeIndex.Insert(intNode);
        return intNode;
    }

    [Fact]
    public void IntToATerminatingServiceHasNoContinuation() {
        InstallSingleServiceHandler(0x23, typeof(DosInt23Handler));
        CfgInstruction intNode = DecodeObservedInterrupt(0x23);

        _explorer.ExploreFrom(intNode);

        NodeIndex.HasAddress(new SegmentedAddress(0x200, 0x12)).Should().BeFalse(
            "INT 23h terminates, so the byte after it is not a continuation");
    }

    [Fact]
    public void IntToAReturningServiceHasAContinuation() {
        InstallSingleServiceHandler(0x28, typeof(DosInt28Handler));
        CfgInstruction intNode = DecodeObservedInterrupt(0x28);

        _explorer.ExploreFrom(intNode);

        NodeIndex.HasAddress(new SegmentedAddress(0x200, 0x12)).Should().BeTrue(
            "INT 28h returns, so the byte after it is a continuation");
    }

    [Fact]
    public void NonStaticInvalidDecodeDoesNotPoisonTheAddress() {
        // Arrange: invalid opcode inside a trusted image area.
        SegmentedAddress invalid = new(0x200, 0x40);
        uint phys = MemoryUtils.ToPhysicalAddress(invalid.Segment, invalid.Offset);
        Memory.UInt8[phys] = 0x0F;
        Memory.UInt8[phys + 1] = 0xFF;
        RegisterImage();
        CfgInstruction trigger = CreateTrigger();

        // Act
        _explorer.ExploreCandidates(trigger, [
            new DiscoveryCandidate(invalid, null, InstructionSuccessorType.Normal, ExploreSource.TableEntry)
        ]);

        // Assert
        NodeIndex.PoisonSet.Should().NotContain(invalid,
            "a non-static source that decodes as invalid is dropped, never poisoned");
        NodeIndex.HasAddress(invalid).Should().BeFalse();
    }

    [Fact]
    public void StaticInvalidDecodeStillPoisonsTheAddress() {
        // Arrange
        SegmentedAddress invalid = new(0x200, 0x40);
        uint phys = MemoryUtils.ToPhysicalAddress(invalid.Segment, invalid.Offset);
        Memory.UInt8[phys] = 0x0F;
        Memory.UInt8[phys + 1] = 0xFF;
        RegisterImage();
        CfgInstruction trigger = CreateTrigger();

        // Act
        _explorer.ExploreCandidates(trigger, [
            new DiscoveryCandidate(invalid, null, InstructionSuccessorType.Normal, ExploreSource.Static)
        ]);

        // Assert
        NodeIndex.PoisonSet.Should().Contain(invalid,
            "only the existing static-edge exploration poisons invalid decodes");
    }

    [Fact]
    public void GuessedCandidateFallThroughInvalidDecodeDoesNotPoison() {
        // Arrange: a TableEntry candidate lands on a valid NOP whose fall-through is invalid.
        SegmentedAddress entry = new(0x200, 0x40);
        SegmentedAddress fallThrough = new(0x200, 0x41);
        uint phys = MemoryUtils.ToPhysicalAddress(entry.Segment, entry.Offset);
        Memory.UInt8[phys] = 0x90;
        Memory.UInt8[phys + 1] = 0x0F;
        Memory.UInt8[phys + 2] = 0xFF;
        RegisterImage();
        CfgInstruction trigger = CreateTrigger();

        // Act
        _explorer.ExploreCandidates(trigger, [
            new DiscoveryCandidate(entry, null, InstructionSuccessorType.Normal, ExploreSource.TableEntry)
        ]);

        // Assert: the item decoded from the guess enqueues its successors; the invalid
        // fall-through condemns the guess, so the root is swept - and never poisoned.
        NodeIndex.HasAddress(entry).Should().BeFalse(
            "a guess whose own code reaches trusted invalid bytes is swept");
        NodeIndex.PoisonSet.Should().NotContain(fallThrough,
            "an invalid decode descended from a guessed root is dropped, never poisoned");
    }

    [Fact]
    public void StaticExplorationFallThroughInvalidDecodeStillPoisons() {
        // Arrange: an observed NOP's static successors walk a valid NOP into invalid bytes.
        CfgInstruction observed = CreateObservedNode(new SegmentedAddress(0x200, 0x10));
        uint phys = MemoryUtils.ToPhysicalAddress(0x200, 0x11);
        Memory.UInt8[phys] = 0x90;
        Memory.UInt8[phys + 1] = 0x0F;
        Memory.UInt8[phys + 2] = 0xFF;
        RegisterImage();
        SegmentedAddress fallThrough = new(0x200, 0x12);

        // Act
        _explorer.ExploreFrom(observed);

        // Assert
        NodeIndex.PoisonSet.Should().Contain(fallThrough,
            "static exploration from an observed node keeps poisoning invalid decodes");
    }

    [Fact]
    public void DataSourcedCandidateOverChangedBytesIsPendingUntilBytesAreRestored() {
        // Arrange: NOP;RET inside the image, then the first byte is overwritten.
        SegmentedAddress target = new(0x200, 0x50);
        uint phys = MemoryUtils.ToPhysicalAddress(target.Segment, target.Offset);
        Memory.UInt8[phys] = 0x90;
        Memory.UInt8[phys + 1] = 0xC3;
        RegisterImage();
        Memory.UInt8[phys] = 0x40;
        CfgInstruction trigger = CreateTrigger();
        DiscoveryCandidate candidate = new(target, null, InstructionSuccessorType.Normal, ExploreSource.TableEntry);

        // Act: candidate is kept, not decoded, while the bytes no longer hold their loaded values.
        _explorer.ExploreCandidates(trigger, [candidate]);

        // Assert
        NodeIndex.HasAddress(target).Should().BeFalse("changed image bytes are not trusted");

        // Act: the program writes the loaded value back and the trigger retries.
        Memory.UInt8[phys] = 0x90;
        _explorer.RetryPending(trigger);

        // Assert
        CfgInstruction? node = NodeIndex.GetAtAddress(target).FirstOrDefault();
        node.Should().NotBeNull("restored bytes hold their loaded value again");
        node!.IsSpeculative.Should().BeTrue();
        node.DiscoverySource.Should().Be(ExploreSource.TableEntry,
            "the candidate records its source on the node it creates");
    }

    [Fact]
    public void DataSourcedCandidateOutsideEveryImageStaysPending() {
        // Arrange: valid code at an address no image covers.
        SegmentedAddress target = new(0x500, 0x50);
        WriteNop(target);
        WriteRet(new SegmentedAddress(0x500, 0x51));
        CfgInstruction trigger = CreateTrigger();
        DiscoveryCandidate candidate = new(target, null, InstructionSuccessorType.Normal, ExploreSource.PointerValue);

        // Act
        _explorer.ExploreCandidates(trigger, [candidate]);
        _explorer.RetryPending(trigger);

        // Assert
        NodeIndex.HasAddress(target).Should().BeFalse(
            "memory outside every loaded image is never trusted");
    }

    [Fact]
    public void NonDataSourceSkipsTheTrustedBytesCheck() {
        // Arrange: valid code outside every image, reached through a non-data source.
        SegmentedAddress target = new(0x500, 0x60);
        WriteNop(target);
        WriteRet(new SegmentedAddress(0x500, 0x61));
        CfgInstruction trigger = CreateTrigger();

        // Act
        _explorer.ExploreCandidates(trigger, [
            new DiscoveryCandidate(target, null, InstructionSuccessorType.Normal, ExploreSource.PushedReturn)
        ]);

        // Assert
        NodeIndex.HasAddress(target).Should().BeTrue(
            "PushedReturn is not a data source and needs no trusted bytes");
    }

    [Fact]
    public void RetryPendingWithNothingPendingDoesNothing() {
        // Arrange
        CfgInstruction trigger = CreateTrigger();

        // Act
        _explorer.RetryPending(trigger);

        // Assert
        NodeIndex.GetAtAddress(new SegmentedAddress(0x200, 0x50)).Should().BeEmpty();
    }

    [Fact]
    public void RefusedValuesAreDroppedAndNeverPending() {
        // Arrange
        CfgInstruction trigger = CreateTrigger();
        List<DiscoveryCandidate> candidates = [
            new(new SegmentedAddress(0x200, 0x0000), null, InstructionSuccessorType.Normal, ExploreSource.TableEntry),
            new(new SegmentedAddress(0x200, 0xFFFF), null, InstructionSuccessorType.Normal, ExploreSource.TableEntry),
            new(new SegmentedAddress(0x0000, 0x0040), null, InstructionSuccessorType.Normal, ExploreSource.TableEntry),
            new(new SegmentedAddress(0xFFFF, 0x0040), null, InstructionSuccessorType.Normal, ExploreSource.TableEntry)
        ];

        // Act
        _explorer.ExploreCandidates(trigger, candidates);
        _explorer.RetryPending(trigger);

        // Assert
        foreach (DiscoveryCandidate candidate in candidates) {
            NodeIndex.HasAddress(candidate.Target).Should().BeFalse(
                "offset or segment 0x0000/0xFFFF is refused for data-sourced candidates");
        }
    }


    [Fact]
    public void TableDependentReadsItsTableOncePerSegmentValue() {
        // Arrange: nop; cmp bx,3; ja ret; shl bx,1; jmp word [cs:bx+0100h]; ret.
        byte[] code = [
            0x90,
            0x83, 0xFB, 0x03,
            0x77, 0x07,
            0xD1, 0xE3,
            0x2E, 0xFF, 0xA7, 0x00, 0x01,
            0xC3
        ];
        uint codePhysical = MemoryUtils.ToPhysicalAddress(0x200, 0x10);
        for (int i = 0; i < code.Length; i++) {
            Memory.UInt8[codePhysical + (uint)i] = code[i];
        }
        SegmentedAddress[] targets = [
            new(0x200, 0x50), new(0x200, 0x51), new(0x200, 0x52), new(0x200, 0x53),
            new(0x200, 0x54)
        ];
        foreach (SegmentedAddress target in targets) {
            WriteRet(target);
        }
        uint tablePhysical = MemoryUtils.ToPhysicalAddress(0x200, 0x100);
        for (int i = 0; i < 4; i++) {
            Memory.UInt16[tablePhysical + (uint)(2 * i)] = targets[i].Offset;
        }
        RegisterImage();
        CfgInstruction anchor = Parser.ParseInstructionAt(new SegmentedAddress(0x200, 0x10));
        NodeIndex.Insert(anchor);
        State.CS = 0x200;

        // Act: the bounded-table walk reads the four entries once.
        _explorer.ExploreFrom(anchor);
        _explorer.EvaluateAnchorDependents(anchor);

        // Assert: the encoding reaches the indirect site and the table's four targets.
        NodeIndex.HasAddress(new SegmentedAddress(0x200, 0x18)).Should().BeTrue(
            "the manually encoded indirect jump is the table site");
        foreach (SegmentedAddress target in targets.Take(4)) {
            NodeIndex.HasAddress(target).Should().BeTrue();
        }

        // Act: entry 0 changes without firing its write breakpoint, then the anchor fires again.
        Memory.SneakilyWrite(tablePhysical, (byte)targets[4].Offset);
        Memory.SneakilyWrite(tablePhysical + 1, 0);
        _explorer.EvaluateAnchorDependents(anchor);

        // Assert: the unchanged segment value does not justify reading the table again.
        NodeIndex.HasAddress(targets[4]).Should().BeFalse(
            "an unchanged segment value reuses the table entries already read");

        // Act: a real write fires the cell watch and the queued evaluation submits the new value.
        Memory.UInt16[tablePhysical] = targets[4].Offset;
        WatchedCells.EvaluateQueued(anchor);

        // Assert
        NodeIndex.HasAddress(targets[4]).Should().BeTrue(
            "a watched table write still explores the new entry");
    }

    [Fact]
    public void SweptAnchorSiteStopsProposingTargets() {
        // Arrange: NOP anchor at 0x200:0x10 falls through to a speculative `jmp bx` at 0x11.
        // The anchor does not write BX, so the site registers a dependent on it.
        SegmentedAddress anchorAddress = new(0x200, 0x10);
        SegmentedAddress siteAddress = new(0x200, 0x11);
        SegmentedAddress firstTarget = new(0x200, 0x50);
        SegmentedAddress secondTarget = new(0x200, 0x60);
        WriteNop(anchorAddress);
        uint sitePhys = MemoryUtils.ToPhysicalAddress(siteAddress.Segment, siteAddress.Offset);
        Memory.UInt8[sitePhys] = 0xFF;
        Memory.UInt8[sitePhys + 1] = 0xE3;
        WriteNop(firstTarget);
        WriteRet(new SegmentedAddress(0x200, 0x51));
        WriteNop(secondTarget);
        WriteRet(new SegmentedAddress(0x200, 0x61));
        RegisterImage();
        CfgInstruction anchor = Parser.ParseInstructionAt(anchorAddress);
        NodeIndex.Insert(anchor);
        SetAllGeneralRegisters(0x50);
        _explorer.ExploreFrom(anchor);
        _explorer.EvaluateAnchorDependents(anchor);
        NodeIndex.HasAddress(firstTarget).Should().BeTrue("the dependent proposed BX as its target");

        // Act: the sweep discards the site; the anchor fires again with a new register value.
        CfgInstruction site = NodeIndex.GetAtAddress(siteAddress).First();
        new SpeculativeReachabilityPruner(ReplacerRegistry).Sweep(site);
        SetAllGeneralRegisters(0x60);
        _explorer.EvaluateAnchorDependents(anchor);

        // Assert
        NodeIndex.HasAddress(secondTarget).Should().BeFalse(
            "a dependent whose site a sweep removed must be dropped, so the anchor submits nothing");
    }



    [Fact]
    public void RemovedAnchorStopsEvaluatingItsDependents() {
        // Arrange: NOP anchor at 0x200:0x10 falls through to a speculative jmp bx at 0x11.
        SegmentedAddress anchorAddress = new(0x200, 0x10);
        SegmentedAddress siteAddress = new(0x200, 0x11);
        SegmentedAddress target = new(0x200, 0x50);
        WriteNop(anchorAddress);
        uint sitePhys = MemoryUtils.ToPhysicalAddress(siteAddress.Segment, siteAddress.Offset);
        Memory.UInt8[sitePhys] = 0xFF;
        Memory.UInt8[sitePhys + 1] = 0xE3;
        WriteNop(target);
        WriteRet(new SegmentedAddress(0x200, 0x51));
        RegisterImage();
        CfgInstruction anchor = Parser.ParseInstructionAt(anchorAddress);
        NodeIndex.Insert(anchor);
        _explorer.ExploreFrom(anchor);

        // Act: remove the anchor, then fire the dependent evaluation its execution would have run.
        ReplacerRegistry.RemoveInstruction(anchor);
        SetAllGeneralRegisters(target.Offset);
        _explorer.EvaluateAnchorDependents(anchor);

        // Assert
        NodeIndex.HasAddress(target).Should().BeFalse(
            "dependents of a removed anchor must be dropped");
    }

    [Fact]
    public void ReplacementKeepsTheNewNodeDependents() {
        // Arrange: an observed node and a same-address replacement that already has dependents.
        CfgInstruction oldNode = CreateObservedNode(new SegmentedAddress(0x200, 0x10));
        CfgInstruction replacement = Parser.ParseInstructionAt(oldNode.Address);
        replacement.HasDiscoveryDependents = true;

        // Act
        ReplacerRegistry.ReplaceInstruction(oldNode, replacement);

        // Assert
        replacement.HasDiscoveryDependents.Should().BeTrue(
            "replacement must never clear dependents the new node already had");
    }

    [Fact]
    public void ReplacedTriggerKeepsItsPendingCandidates() {
        // Arrange: NOP;RET inside the image at 0x200:0x50, then overwrite the first byte.
        SegmentedAddress target = new(0x200, 0x50);
        uint phys = MemoryUtils.ToPhysicalAddress(target.Segment, target.Offset);
        Memory.UInt8[phys] = 0x90;
        Memory.UInt8[phys + 1] = 0xC3;
        RegisterImage();
        Memory.UInt8[phys] = 0x40;
        CfgInstruction trigger = CreateTrigger();
        _explorer.ExploreCandidates(trigger, [
            new DiscoveryCandidate(target, null, InstructionSuccessorType.Normal, ExploreSource.TableEntry)
        ]);
        NodeIndex.HasAddress(target).Should().BeFalse("changed image bytes are not trusted");

        // Act: replace the trigger, restore the bytes, and retry through the replacement.
        CfgInstruction replacement = Parser.ParseInstructionAt(trigger.Address);
        ReplacerRegistry.ReplaceInstruction(trigger, replacement);
        Memory.UInt8[phys] = 0x90;
        _explorer.RetryPending(replacement);

        // Assert
        NodeIndex.HasAddress(target).Should().BeTrue(
            "the pending candidate migrated from the replaced trigger");
        replacement.HasDiscoveryDependents.Should().BeTrue(
            "the replacement keeps firing the evaluations its pending candidates need");
    }

    [Fact]
    public void ReplacedAnchorWalksAgainAtItsFirstExecution() {
        // Arrange: NOP anchor at 0x200:0x10 falls through to a speculative jmp bx at 0x11.
        SegmentedAddress anchorAddress = new(0x200, 0x10);
        SegmentedAddress siteAddress = new(0x200, 0x11);
        SegmentedAddress firstTarget = new(0x200, 0x50);
        SegmentedAddress secondTarget = new(0x200, 0x60);
        WriteNop(anchorAddress);
        uint sitePhys = MemoryUtils.ToPhysicalAddress(siteAddress.Segment, siteAddress.Offset);
        Memory.UInt8[sitePhys] = 0xFF;
        Memory.UInt8[sitePhys + 1] = 0xE3;
        WriteNop(firstTarget);
        WriteRet(new SegmentedAddress(0x200, 0x51));
        WriteNop(secondTarget);
        WriteRet(new SegmentedAddress(0x200, 0x61));
        RegisterImage();
        CfgInstruction anchor = Parser.ParseInstructionAt(anchorAddress);
        NodeIndex.Insert(anchor);
        SetAllGeneralRegisters(0x50);
        _explorer.ExploreFrom(anchor);
        _explorer.EvaluateAnchorDependents(anchor);
        NodeIndex.HasAddress(firstTarget).Should().BeTrue("the dependent proposed BX as its target");

        // Act: replace the anchor and fire the replacement with a new register value.
        CfgInstruction replacement = Parser.ParseInstructionAt(anchorAddress);
        ReplacerRegistry.ReplaceInstruction(anchor, replacement);
        SetAllGeneralRegisters(0x60);
        _explorer.EvaluateAnchorDependents(replacement);

        // Assert
        NodeIndex.HasAddress(secondTarget).Should().BeTrue(
            "the replacement runs the anchor walk again and registers the site's dependent");
    }

    [Fact]
    public void SweptPendingPredecessorIsNotRetried() {
        // Arrange: trusted bytes inside the image at 0x200:0x50, then the first byte is
        // overwritten so the data-sourced candidate stays pending on its trigger.
        SegmentedAddress target = new(0x200, 0x50);
        uint phys = MemoryUtils.ToPhysicalAddress(target.Segment, target.Offset);
        Memory.UInt8[phys] = 0x90;
        Memory.UInt8[phys + 1] = 0xC3;
        RegisterImage();
        Memory.UInt8[phys] = 0x40;
        CfgInstruction trigger = CreateTrigger();
        // The predecessor stays IsLive after removal: only the index forgets it, so the
        // dead-predecessor guard of RetryPending does not cover a swept observed node.
        CfgInstruction predecessor = CreateObservedNode(new SegmentedAddress(0x200, 0x20));
        _explorer.ExploreCandidates(trigger, [
            new DiscoveryCandidate(target, predecessor, InstructionSuccessorType.Normal, ExploreSource.TableEntry)
        ]);

        // Act: the sweep removes the predecessor, then the bytes hold their loaded value again.
        new SpeculativeReachabilityPruner(ReplacerRegistry).Sweep(predecessor);
        Memory.UInt8[phys] = 0x90;
        _explorer.RetryPending(trigger);

        // Assert
        NodeIndex.HasAddress(target).Should().BeFalse(
            "a candidate whose predecessor a sweep removed must be dropped, so retrying submits nothing");
    }

    [Fact]
    public void RemovedTriggerDropsItsPendingCandidates() {
        // Arrange: trusted bytes inside the image at 0x200:0x50, then the first byte is
        // overwritten so the data-sourced candidate stays pending on its trigger.
        SegmentedAddress target = new(0x200, 0x50);
        uint phys = MemoryUtils.ToPhysicalAddress(target.Segment, target.Offset);
        Memory.UInt8[phys] = 0x90;
        Memory.UInt8[phys + 1] = 0xC3;
        RegisterImage();
        Memory.UInt8[phys] = 0x40;
        CfgInstruction trigger = CreateTrigger();
        _explorer.ExploreCandidates(trigger, [
            new DiscoveryCandidate(target, null, InstructionSuccessorType.Normal, ExploreSource.TableEntry)
        ]);
        NodeIndex.HasAddress(target).Should().BeFalse("changed image bytes are not trusted");

        // Act: remove the trigger, restore the bytes, and retry every pending candidate.
        ReplacerRegistry.RemoveInstruction(trigger);
        Memory.UInt8[phys] = 0x90;
        _explorer.RetryAllPending();

        // Assert
        NodeIndex.HasAddress(target).Should().BeFalse(
            "a candidate pending on a removed trigger must be dropped");
    }

    [Fact]
    public void RemovedPendingCallIsDroppedFromTheDiscoveryReport() {
        // Arrange: a call chain whose outer callee is blocked on its incomplete inner callee.
        CfgInstruction call = ExploreBlockedProofChain();
        SpeculativeDiscoveryReport before = _explorer.CreateDiscoveryReport();
        before.PendingCalls.Should().Be(2, "both the caller and the nested call wait for a return proof");

        // Act
        ReplacerRegistry.RemoveInstruction(call);

        // Assert
        SpeculativeDiscoveryReport after = _explorer.CreateDiscoveryReport();
        after.PendingCalls.Should().Be(1,
            "only the nested call remains after the removed caller leaves the report");
    }

    [Fact]
    public void RemovedBlockedCalleeDropsItsProofBlock() {
        // Arrange: a call chain whose outer callee is blocked on its incomplete inner callee.
        ExploreBlockedProofChain();
        SpeculativeDiscoveryReport before = _explorer.CreateDiscoveryReport();
        before.PendingCalls.Should().Be(2, "both the caller and the nested call wait for a return proof");
        before.Text.Should().Contain("blocked by", "the chain starts with a blocked proof");
        CfgInstruction outerEntry = NodeIndex.GetAtAddress(new SegmentedAddress(0x200, 0x80)).First();

        // Act
        ReplacerRegistry.RemoveInstruction(outerEntry);

        // Assert
        SpeculativeDiscoveryReport after = _explorer.CreateDiscoveryReport();
        after.Text.Should().NotContain("blocked by",
            "removing the blocked callee entry must drop its blocked proof state");
    }

    [Fact]
    public void RemovedProofBlockerDropsTheDependentProofBlock() {
        // Arrange: a call chain whose outer callee is blocked on its incomplete inner callee.
        ExploreBlockedProofChain();
        SpeculativeDiscoveryReport before = _explorer.CreateDiscoveryReport();
        before.PendingCalls.Should().Be(2, "both the caller and the nested call wait for a return proof");
        before.Text.Should().Contain("blocked by", "the chain starts with a blocked proof");
        CfgInstruction innerEntry = NodeIndex.GetAtAddress(new SegmentedAddress(0x200, 0xA0)).First();

        // Act
        ReplacerRegistry.RemoveInstruction(innerEntry);

        // Assert
        SpeculativeDiscoveryReport after = _explorer.CreateDiscoveryReport();
        after.Text.Should().NotContain("blocked by",
            "removing the blocker must drop every proof state blocked on it");
    }

    [Fact]
    public void KeptAnchorResumesACallContinuation() {
        // Arrange: the anchor's walk reaches a direct call whose callee cannot yet prove it
        // returns. Past the call, a CS-relative indirect jump is a dependent of the anchor.
        SegmentedAddress anchorAddress = new(0x200, 0x10);
        SegmentedAddress callee = new(0x200, 0x80);
        SegmentedAddress target = new(0x200, 0x90);
        WriteNop(anchorAddress);
        WriteCallNear(new SegmentedAddress(0x200, 0x11), callee);
        WriteBytes(new SegmentedAddress(0x200, 0x14), 0x2E, 0xFF, 0x26, 0x40, 0x00);
        Memory.UInt16[MemoryUtils.ToPhysicalAddress(0x200, 0x40)] = target.Offset;
        WriteInvalidBytes(callee);
        WriteNop(target);
        WriteRet(new SegmentedAddress(0x200, 0x91));
        RegisterImage();
        CfgInstruction anchor = Parser.ParseInstructionAt(anchorAddress);
        NodeIndex.Insert(anchor);
        State.CS = 0x200;
        _explorer.ExploreFrom(anchor);
        NodeIndex.HasAddress(target).Should().BeFalse(
            "the unproven callee keeps the anchored continuation pending");

        // Act: observe evidence that the callee returns, then execute the anchor again.
        _explorer.RecordCallReturnEvidence(callee, true);
        _explorer.EvaluateAnchorDependents(anchor);

        // Assert
        NodeIndex.HasAddress(target).Should().BeTrue(
            "the pending anchor pair resumes the continuation walk after the proof");
    }

    [Fact]
    public void RemovedAnchorDoesNotResumeACallContinuation() {
        // Arrange: the anchor's walk reaches a direct call whose callee cannot yet prove it
        // returns. Past the call, a CS-relative indirect jump is a dependent of the anchor.
        SegmentedAddress anchorAddress = new(0x200, 0x10);
        SegmentedAddress callee = new(0x200, 0x80);
        SegmentedAddress target = new(0x200, 0x90);
        WriteNop(anchorAddress);
        WriteCallNear(new SegmentedAddress(0x200, 0x11), callee);
        WriteBytes(new SegmentedAddress(0x200, 0x14), 0x2E, 0xFF, 0x26, 0x40, 0x00);
        Memory.UInt16[MemoryUtils.ToPhysicalAddress(0x200, 0x40)] = target.Offset;
        WriteInvalidBytes(callee);
        WriteNop(target);
        WriteRet(new SegmentedAddress(0x200, 0x91));
        RegisterImage();
        CfgInstruction anchor = Parser.ParseInstructionAt(anchorAddress);
        NodeIndex.Insert(anchor);
        State.CS = 0x200;
        _explorer.ExploreFrom(anchor);
        NodeIndex.HasAddress(target).Should().BeFalse(
            "the unproven callee keeps the anchored continuation pending");

        // Act: remove the anchor, then observe evidence that the callee returns.
        ReplacerRegistry.RemoveInstruction(anchor);
        _explorer.RecordCallReturnEvidence(callee, true);
        _explorer.EvaluateAnchorDependents(anchor);

        // Assert
        NodeIndex.HasAddress(target).Should().BeFalse(
            "an anchor pair whose anchor is removed must not resume the continuation walk");
    }

    [Fact]
    public void SweptCalleeEntryDropsItsReturnProof() {
        // Arrange: call at 0x200:0x10 calls a callee at 0x80 that is a lone RET; the explorer
        // proves the callee returns and wires the continuation at 0x13.
        WriteCallNear(new SegmentedAddress(0x200, 0x10), new SegmentedAddress(0x200, 0x80));
        WriteNop(new SegmentedAddress(0x200, 0x13));
        WriteRet(new SegmentedAddress(0x200, 0x14));
        WriteRet(new SegmentedAddress(0x200, 0x80));
        WriteCallNear(new SegmentedAddress(0x200, 0x30), new SegmentedAddress(0x200, 0x80));
        WriteNop(new SegmentedAddress(0x200, 0x33));
        WriteRet(new SegmentedAddress(0x200, 0x34));
        RegisterImage();
        CfgInstruction firstCall = Parser.ParseInstructionAt(new SegmentedAddress(0x200, 0x10));
        NodeIndex.Insert(firstCall);
        _explorer.ExploreFrom(firstCall);
        SegmentedAddress firstContinuation = new(0x200, 0x13);
        NodeIndex.HasAddress(firstContinuation).Should().BeTrue(
            "the callee's speculative subgraph proved it returns");

        // Act: the sweep discards the callee entry and its proof. The callee bytes then decode invalid,
        // so a stale proof is the only way the second call could wire its continuation.
        CfgInstruction calleeEntry = NodeIndex.GetAtAddress(new SegmentedAddress(0x200, 0x80)).First();
        new SpeculativeReachabilityPruner(ReplacerRegistry).Sweep(calleeEntry);
        WriteInvalidBytes(new SegmentedAddress(0x200, 0x80));
        CfgInstruction secondCall = Parser.ParseInstructionAt(new SegmentedAddress(0x200, 0x30));
        NodeIndex.Insert(secondCall);
        _explorer.ExploreFrom(secondCall);

        // Assert
        NodeIndex.HasAddress(new SegmentedAddress(0x200, 0x33)).Should().BeFalse(
            "a proof whose callee entry a sweep removed must not drain new call sites");
    }

    [Fact]
    public void GuessWhoseOwnCodeReachesTrustedInvalidBytesIsSwept() {
        // Arrange: a guess root at 0x50: nop then jnz to bytes that decode invalid and
        // still hold their loaded values.
        SegmentedAddress root = new(0x200, 0x50);
        WriteNop(root);
        WriteInvalidBytes(new SegmentedAddress(0x200, 0x51 + 2 + 8));
        uint sitePhys = MemoryUtils.ToPhysicalAddress(0x200, 0x51);
        Memory.UInt8[sitePhys] = 0x75;
        Memory.Int8[sitePhys + 1] = 8;
        WriteRet(new SegmentedAddress(0x200, 0x53));
        RegisterImage();
        CfgInstruction trigger = CreateTrigger();

        // Act
        _explorer.ExploreCandidates(trigger, [
            new DiscoveryCandidate(root, null, InstructionSuccessorType.Normal, ExploreSource.TableEntry)
        ]);

        // Assert
        NodeIndex.HasAddress(root).Should().BeFalse(
            "a guess whose own code reaches trusted invalid bytes is condemned and swept");
    }

    [Fact]
    public void InvalidCallTargetBelowAGuessDoesNotCondemnIt() {
        // Arrange: a guess root at 0x50 is a call whose callee holds invalid bytes: a
        // call target crosses into code the guess does not own, so it is not evidence.
        SegmentedAddress root = new(0x200, 0x50);
        WriteCallNear(root, new SegmentedAddress(0x200, 0x70));
        WriteInvalidBytes(new SegmentedAddress(0x200, 0x70));
        WriteRet(new SegmentedAddress(0x200, 0x53));
        RegisterImage();
        CfgInstruction trigger = CreateTrigger();

        // Act
        _explorer.ExploreCandidates(trigger, [
            new DiscoveryCandidate(root, null, InstructionSuccessorType.Normal, ExploreSource.TableEntry)
        ]);

        // Assert
        NodeIndex.HasAddress(root).Should().BeTrue(
            "an invalid call target below a guess condemns nothing");
    }

    [Fact]
    public void InvalidCallContinuationBelowAGuessDoesNotCondemnIt() {
        // Arrange: a guess root at 0x50 is a call to a callee that returns; the
        // continuation after the call holds invalid bytes. Call continuations are not
        // evidence either.
        SegmentedAddress root = new(0x200, 0x50);
        WriteCallNear(root, new SegmentedAddress(0x200, 0x70));
        WriteInvalidBytes(new SegmentedAddress(0x200, 0x53));
        WriteRet(new SegmentedAddress(0x200, 0x70));
        RegisterImage();
        CfgInstruction trigger = CreateTrigger();

        // Act
        _explorer.ExploreCandidates(trigger, [
            new DiscoveryCandidate(root, null, InstructionSuccessorType.Normal, ExploreSource.TableEntry)
        ]);

        // Assert
        NodeIndex.HasAddress(root).Should().BeTrue(
            "an invalid call continuation below a guess condemns nothing");
    }

    [Fact]
    public void RejectedGuessIsNotDecodedAgainUntilItsBytesChange() {
        // Arrange: the same invalid-reaching guess, submitted through PushedReturn so
        // changed bytes are not gated on their loaded values.
        SegmentedAddress root = new(0x200, 0x50);
        SegmentedAddress invalid = new(0x200, 0x60);
        WriteNop(root);
        WriteInvalidBytes(invalid);
        uint sitePhys = MemoryUtils.ToPhysicalAddress(0x200, 0x51);
        Memory.UInt8[sitePhys] = 0x75;
        Memory.Int8[sitePhys + 1] = 0x0D;
        WriteRet(new SegmentedAddress(0x200, 0x53));
        RegisterImage();
        CfgInstruction trigger = CreateTrigger();
        DiscoveryCandidate candidate = new(root, null, InstructionSuccessorType.Normal, ExploreSource.PushedReturn);
        _explorer.ExploreCandidates(trigger, [candidate]);
        NodeIndex.HasAddress(root).Should().BeFalse("the first submission was condemned and swept");

        // Act: the same bytes are submitted again while the junk path already decodes validly.
        Memory.UInt8[MemoryUtils.ToPhysicalAddress(invalid.Segment, invalid.Offset)] = 0xC3;
        _explorer.ExploreCandidates(trigger, [candidate]);

        // Assert: a re-submitted guess with unchanged root bytes is skipped entirely.
        NodeIndex.HasAddress(root).Should().BeFalse(
            "a rejected guess is not decoded again while its bytes are unchanged");

        // Act: the root's bytes changed, so its signature differs and it decodes again.
        WriteRet(root);
        _explorer.ExploreCandidates(trigger, [candidate]);

        // Assert
        NodeIndex.HasAddress(root).Should().BeTrue(
            "changed bytes give another signature and decode normally");
    }

    private CfgInstruction ExploreBlockedProofChain() {
        WriteCallNear(new SegmentedAddress(0x200, 0x10), new SegmentedAddress(0x200, 0x80));
        WriteNop(new SegmentedAddress(0x200, 0x13));
        WriteRet(new SegmentedAddress(0x200, 0x14));
        WriteCallNear(new SegmentedAddress(0x200, 0x80), new SegmentedAddress(0x200, 0xA0));
        WriteRet(new SegmentedAddress(0x200, 0x83));
        WriteBytes(new SegmentedAddress(0x200, 0xA0), 0x74, 0x0E);
        WriteRet(new SegmentedAddress(0x200, 0xA2));
        WriteInvalidBytes(new SegmentedAddress(0x200, 0xB0));
        RegisterImage();
        CfgInstruction call = Parser.ParseInstructionAt(new SegmentedAddress(0x200, 0x10));
        NodeIndex.Insert(call);
        _explorer.ExploreFrom(call);
        return call;
    }

    private void WriteInvalidBytes(SegmentedAddress address) {
        uint phys = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset);
        Memory.UInt8[phys] = 0x0F;
        Memory.UInt8[phys + 1] = 0xFF;
    }

    private void SetAllGeneralRegisters(ushort value) {
        for (int i = 0; i < 8; i++) {
            State.GeneralRegisters.UInt16[(uint)i] = value;
        }
    }

    private void WriteBytes(SegmentedAddress address, params byte[] bytes) {
        uint phys = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset);
        for (int i = 0; i < bytes.Length; i++) {
            Memory.UInt8[phys + (uint)i] = bytes[i];
        }
    }

    private CfgInstruction ParseInserted(SegmentedAddress address) {
        CfgInstruction instruction = Parser.ParseInstructionAt(address);
        NodeIndex.Insert(instruction);
        return instruction;
    }

    private void WriteCallNear(SegmentedAddress address, SegmentedAddress target) {
        uint phys = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset);
        short relative = (short)(target.Offset - (address.Offset + 3));
        Memory.UInt8[phys] = 0xE8;
        Memory.UInt8[phys + 1] = (byte)relative;
        Memory.UInt8[phys + 2] = (byte)(relative >> 8);
    }

    [Fact]
    public void ContinuationAfterUnknownCalleeKeepsCs() {
        // Arrange: nop anchor at 0x10, a call near at 0x11 to a callee the return evidence says
        // comes back but whose write scan is unknown (`jmp ax` at 0x80), and a continuation at
        // 0x14 that jumps through a CS-relative cell holding 0x90. Only CS survives the call, so
        // the site registers a cell dependent and the anchor proposes the cell's target.
        SegmentedAddress anchorAddress = new(0x200, 0x10);
        SegmentedAddress callee = new(0x200, 0x80);
        SegmentedAddress siteAddress = new(0x200, 0x14);
        SegmentedAddress target = new(0x200, 0x90);
        WriteNop(anchorAddress);
        WriteCallNear(new SegmentedAddress(0x200, 0x11), callee);
        uint sitePhys = MemoryUtils.ToPhysicalAddress(siteAddress.Segment, siteAddress.Offset);
        Memory.UInt8[sitePhys] = 0x2E;
        Memory.UInt8[sitePhys + 1] = 0xFF;
        Memory.UInt8[sitePhys + 2] = 0x26;
        Memory.UInt16[sitePhys + 3] = 0x40;
        Memory.UInt16[MemoryUtils.ToPhysicalAddress(0x200, 0x40)] = 0x90;
        uint calleePhys = MemoryUtils.ToPhysicalAddress(callee.Segment, callee.Offset);
        Memory.UInt8[calleePhys] = 0xFF;
        Memory.UInt8[calleePhys + 1] = 0xE0;
        WriteNop(target);
        WriteRet(new SegmentedAddress(0x200, 0x91));
        RegisterImage();
        CfgInstruction anchor = Parser.ParseInstructionAt(anchorAddress);
        NodeIndex.Insert(anchor);
        State.CS = 0x200;
        _explorer.RecordCallReturnEvidence(callee, true);

        // Act
        _explorer.ExploreFrom(anchor);
        _explorer.EvaluateAnchorDependents(anchor);

        // Assert
        NodeIndex.HasAddress(target).Should().BeTrue(
            "CS is never cleared by a call: a ret/retf/iret always lands in a known CS");
    }

    [Fact]
    public void DependentEvaluationThatAddsAnotherDependentDoesNotThrow() {
        // Arrange: the indirect call bx at 0x20 is the first dependent of the nop anchor. Its
        // evaluation decodes the continuation missing from the callee proof chain of the direct
        // call at 0x30; proving that chain decodes the continuation at 0x33 under the same anchor,
        // where jmp cx becomes a second dependent while the first evaluation is still active.
        SegmentedAddress anchorAddress = new(0x200, 0x10);
        SegmentedAddress addedDependentTarget = new(0x200, 0x70);
        WriteBytes(anchorAddress, 0x90);
        WriteBytes(new SegmentedAddress(0x200, 0x11), 0x74, 0x0D);
        WriteBytes(new SegmentedAddress(0x200, 0x13), 0xEB, 0x1B);
        WriteBytes(new SegmentedAddress(0x200, 0x20), 0xFF, 0xD3);
        WriteCallNear(new SegmentedAddress(0x200, 0x30), new SegmentedAddress(0x200, 0x40));
        WriteBytes(new SegmentedAddress(0x200, 0x33), 0xFF, 0xE1);
        WriteBytes(new SegmentedAddress(0x200, 0x40), 0xFF, 0xD2);
        WriteBytes(new SegmentedAddress(0x200, 0x42), 0xC3);
        WriteCallNear(new SegmentedAddress(0x200, 0x50), new SegmentedAddress(0x200, 0x60));
        WriteBytes(new SegmentedAddress(0x200, 0x53), 0xC3);
        WriteBytes(new SegmentedAddress(0x200, 0x60), 0xC3);
        WriteNop(addedDependentTarget);
        WriteRet(new SegmentedAddress(0x200, 0x71));
        RegisterImage();
        CfgInstruction xIndirectCall = ParseInserted(new SegmentedAddress(0x200, 0x40));
        ParseInserted(new SegmentedAddress(0x200, 0x42));
        CfgInstruction zCall = ParseInserted(new SegmentedAddress(0x200, 0x50));
        ParseInserted(new SegmentedAddress(0x200, 0x60));
        NodeLinker.Link(InstructionSuccessorType.Normal, xIndirectCall, zCall);
        _explorer.RecordCallReturnEvidence(new SegmentedAddress(0x200, 0x60), true);
        CfgInstruction anchor = Parser.ParseInstructionAt(anchorAddress);
        NodeIndex.Insert(anchor);
        State.BX = 0x53;
        State.CX = addedDependentTarget.Offset;
        _explorer.ExploreFrom(anchor);

        // Act
        _explorer.EvaluateAnchorDependents(anchor);

        // Assert
        NodeIndex.HasAddress(addedDependentTarget).Should().BeTrue(
            "the dependent added during the loop is evaluated in the same pass");
    }

    [Fact]
    public void SiteAcceptsAtMost32DistinctNonStaticTargets() {
        // Arrange: 33 distinct trusted targets reached from the same site, each a RET.
        CfgInstruction site = CreateObservedNode(new SegmentedAddress(0x200, 0x20));
        List<DiscoveryCandidate> candidates = [];
        for (int i = 0; i < 33; i++) {
            SegmentedAddress target = new(0x200, (ushort)(0x80 + i));
            WriteRet(target);
            candidates.Add(new DiscoveryCandidate(target, site, InstructionSuccessorType.Normal, ExploreSource.RegisterValue));
        }
        RegisterImage();

        // Act
        _explorer.ExploreCandidates(CreateTrigger(), candidates);

        // Assert: 32 accepted, the 33rd dropped.
        int decoded = candidates.Count(c => NodeIndex.HasAddress(c.Target));
        decoded.Should().Be(32, "the per-site cap drops targets past 32 distinct ones");
        NodeIndex.HasAddress(candidates[32].Target).Should().BeFalse();
    }


    [Fact]
    public void TableEntryTargetsAreNotCappedPerSite() {
        // Arrange: 40 distinct trusted targets reached from the same site, each a RET.
        CfgInstruction site = CreateObservedNode(new SegmentedAddress(0x200, 0x20));
        List<DiscoveryCandidate> candidates = [];
        for (int i = 0; i < 40; i++) {
            SegmentedAddress target = new(0x200, (ushort)(0x80 + i));
            WriteRet(target);
            candidates.Add(new DiscoveryCandidate(target, site, InstructionSuccessorType.Normal, ExploreSource.TableEntry));
        }
        RegisterImage();

        // Act
        _explorer.ExploreCandidates(CreateTrigger(), candidates);

        // Assert
        int decoded = candidates.Count(c => NodeIndex.HasAddress(c.Target));
        decoded.Should().Be(40, "a proven table explores all its entries");
    }

    [Fact]
    public void CodeBoundedTableTargetsKeepTheCap() {
        // Arrange: 33 distinct trusted targets reached from the same site, each a RET.
        CfgInstruction site = CreateObservedNode(new SegmentedAddress(0x200, 0x20));
        List<DiscoveryCandidate> candidates = [];
        for (int i = 0; i < 33; i++) {
            SegmentedAddress target = new(0x200, (ushort)(0x80 + i));
            WriteRet(target);
            candidates.Add(new DiscoveryCandidate(target, site, InstructionSuccessorType.Normal, ExploreSource.CodeBoundedTable));
        }
        RegisterImage();

        // Act
        _explorer.ExploreCandidates(CreateTrigger(), candidates);

        // Assert
        int decoded = candidates.Count(c => NodeIndex.HasAddress(c.Target));
        decoded.Should().Be(32, "only proven table entries bypass the per-site cap");
        NodeIndex.HasAddress(candidates[32].Target).Should().BeFalse();
    }

    [Fact]
    public void RetractKeepsATargetProposedByAnotherSource() {
        // Arrange: a record list in memory holding two near targets, evaluated for the site.
        // Target 0x50 is later proposed by PointerValue too; target 0x60 stays record-only.
        SegmentedAddress siteAddress = new(0x200, 0x20);
        SegmentedAddress sharedTarget = new(0x200, 0x50);
        SegmentedAddress recordOnlyTarget = new(0x200, 0x60);
        SegmentedAddress observedTarget = new(0x200, 0x70);
        State.SegmentRegisters.UInt16[(uint)SegmentRegisterIndex.DsIndex] = 0x200;
        uint recordsPhysical = MemoryUtils.ToPhysicalAddress(0x200, 0x100);
        Memory.UInt16[recordsPhysical] = 0x50;
        Memory.UInt16[recordsPhysical + 2] = 0x60;
        WriteNop(sharedTarget);
        WriteRet(new SegmentedAddress(0x200, 0x51));
        WriteNop(recordOnlyTarget);
        WriteRet(new SegmentedAddress(0x200, 0x61));
        WriteNop(observedTarget);
        WriteRet(new SegmentedAddress(0x200, 0x71));
        RegisterImage();
        CfgInstruction trigger = CreateTrigger();
        CfgInstruction site = CreateObservedNode(siteAddress);
        RecordArrayRecognizer.RecordArrayShape shape = new((int)SegmentRegisterIndex.DsIndex, 0, false,
            [new RecordArrayRecognizer.RecordList(0x100, 2, 2, 0, 0)]);

        // Act: the records propose both targets; PointerValue proposes the shared one again;
        // then the site observes a target outside the records and the retraction runs.
        _explorer.EvaluateRecordArray(site, shape, trigger);
        _explorer.ExploreCandidates(trigger, [
            new DiscoveryCandidate(sharedTarget, site, InstructionSuccessorType.Normal, ExploreSource.PointerValue)
        ]);
        CfgInstruction observed = CreateObservedNode(observedTarget);
        NodeLinker.Link(InstructionSuccessorType.Normal, site, observed);
        _explorer.RetractContradictedRecordTargets(site);

        // Assert: the record-only target is taken back; the doubly-sourced one stays.
        site.SuccessorsPerAddress.Should().NotContainKey(recordOnlyTarget,
            "a target whose only source is the records is retracted once the observed target contradicts them");
        site.SuccessorsPerAddress.Should().ContainKey(sharedTarget,
            "a target another source also proposed is not the records' alone, so it stays");
    }

    [Fact]
    public void RetractTakesBackALiveTargetTheRecordsWiredButNeverObserved() {
        // Arrange: a record list holding one near target that is already live code. The records
        // wire the edge speculatively while the site itself never executes it.
        SegmentedAddress siteAddress = new(0x200, 0x20);
        SegmentedAddress liveTargetAddress = new(0x200, 0x60);
        SegmentedAddress observedTarget = new(0x200, 0x70);
        State.SegmentRegisters.UInt16[(uint)SegmentRegisterIndex.DsIndex] = 0x200;
        uint recordsPhysical = MemoryUtils.ToPhysicalAddress(0x200, 0x100);
        Memory.UInt16[recordsPhysical] = 0x60;
        WriteRet(new SegmentedAddress(0x200, 0x61));
        WriteNop(observedTarget);
        WriteRet(new SegmentedAddress(0x200, 0x71));
        RegisterImage();
        CfgInstruction trigger = CreateTrigger();
        CfgInstruction site = CreateObservedNode(siteAddress);
        CfgInstruction liveTarget = CreateObservedNode(liveTargetAddress);
        RecordArrayRecognizer.RecordArrayShape shape = new((int)SegmentRegisterIndex.DsIndex, 0, false,
            [new RecordArrayRecognizer.RecordList(0x100, 2, 1, 0, 0)]);

        // Act: the records wire the live target, then the site observes a target outside the
        // records and the retraction runs.
        _explorer.EvaluateRecordArray(site, shape, trigger);
        site.SpeculativelyWiredSuccessors.Should().Contain(liveTarget,
            "an explorer-wired edge to live code is marked as not observed yet");
        CfgInstruction observed = CreateObservedNode(observedTarget);
        NodeLinker.Link(InstructionSuccessorType.Normal, site, observed);
        _explorer.RetractContradictedRecordTargets(site);

        // Assert: the edge is taken back even though the target is live; the node itself stays.
        site.SuccessorsPerAddress.Should().NotContainKey(liveTargetAddress,
            "the edge was never observed, so the retraction takes it back");
        NodeIndex.HasAddress(liveTargetAddress).Should().BeTrue(
            "a live node is never swept by the retraction");
    }

    [Fact]
    public void RetractKeepsALiveTargetTheSiteObservedOnce() {
        // Arrange: same shape as the live-target retraction, but the site really executes the
        // record target once before the contradicting observation.
        SegmentedAddress siteAddress = new(0x200, 0x20);
        SegmentedAddress liveTargetAddress = new(0x200, 0x60);
        SegmentedAddress observedTarget = new(0x200, 0x70);
        State.SegmentRegisters.UInt16[(uint)SegmentRegisterIndex.DsIndex] = 0x200;
        uint recordsPhysical = MemoryUtils.ToPhysicalAddress(0x200, 0x100);
        Memory.UInt16[recordsPhysical] = 0x60;
        WriteRet(new SegmentedAddress(0x200, 0x61));
        WriteNop(observedTarget);
        WriteRet(new SegmentedAddress(0x200, 0x71));
        RegisterImage();
        CfgInstruction trigger = CreateTrigger();
        CfgInstruction site = CreateObservedNode(siteAddress);
        CfgInstruction liveTarget = CreateObservedNode(liveTargetAddress);
        RecordArrayRecognizer.RecordArrayShape shape = new((int)SegmentRegisterIndex.DsIndex, 0, false,
            [new RecordArrayRecognizer.RecordList(0x100, 2, 1, 0, 0)]);

        // Act: the records wire the live target; the site then observes that same edge once
        // (the confirming link drops the speculative mark), then a contradicting target.
        _explorer.EvaluateRecordArray(site, shape, trigger);
        NodeLinker.Link(InstructionSuccessorType.Normal, site, liveTarget);
        site.SpeculativelyWiredSuccessors.Should().NotContain(liveTarget,
            "an observed execution of the edge confirms it and drops the speculative mark");
        CfgInstruction observed = CreateObservedNode(observedTarget);
        NodeLinker.Link(InstructionSuccessorType.Normal, site, observed);
        _explorer.RetractContradictedRecordTargets(site);

        // Assert: the confirmed edge stays.
        site.SuccessorsPerAddress.Should().ContainKey(liveTargetAddress,
            "an edge the site really observed once is confirmed and never retracted");
    }
}
