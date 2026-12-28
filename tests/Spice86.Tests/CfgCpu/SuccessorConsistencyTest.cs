namespace Spice86.Tests.CfgCpu;

using FluentAssertions;

using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction.SelfModifying;
using Spice86.Shared.Emulator.Memory;

using Xunit;

/// <summary>
/// Exercises each successor-edge mutation path in <see cref="Spice86.Core.Emulator.CPU.CfgCpu.Linker.NodeLinker"/>
/// and asserts the node's successor bookkeeping stays internally consistent afterwards (see
/// <see cref="SuccessorConsistency"/>). These guard the drift surface where the per-type and
/// speculative-provenance sets must move in lockstep with <see cref="ICfgNode.Successors"/>.
/// </summary>
public sealed class SuccessorConsistencyTest : SpeculativeTestBase {
    private static readonly SegmentedAddress A = new(0, 0x100);
    private static readonly SegmentedAddress B = new(0, 0x200);
    private static readonly SegmentedAddress C = new(0, 0x300);

    [Fact]
    public void NewObservedEdgeIsConsistent() {
        CfgInstruction from = CreateObservedNode(A);
        CfgInstruction to = CreateObservedNode(B);

        NodeLinker.Link(InstructionSuccessorType.Normal, from, to);

        from.Successors.Should().Contain(to);
        SuccessorConsistency.AssertConsistent(from);
        SuccessorConsistency.AssertConsistent(to);
    }

    [Fact]
    public void EdgeToSpeculativeTargetRecordsProvenanceAndIsConsistent() {
        CfgInstruction from = CreateObservedNode(A);
        CfgInstruction speculativeTo = CreateSpeculativeNode(B);

        NodeLinker.Link(InstructionSuccessorType.Normal, from, speculativeTo);

        from.SpeculativelyWiredSuccessors.Should().Contain(speculativeTo);
        SuccessorConsistency.AssertConsistent(from);
    }

    [Fact]
    public void NewCallToReturnEdgeIsConsistent() {
        CfgInstruction from = CreateObservedNode(A);
        CfgInstruction to = CreateObservedNode(B);

        NodeLinker.Link(InstructionSuccessorType.CallToReturn, from, to);

        from.SuccessorsPerType[InstructionSuccessorType.CallToReturn].Should().Contain(to);
        SuccessorConsistency.AssertConsistent(from);
    }

    [Fact]
    public void ObservedRetraversalRetypesSpeculativeEdgeAndDropsProvenance() {
        CfgInstruction from = CreateObservedNode(A);
        CfgInstruction target = CreateSpeculativeNode(B);
        // Explorer wires a speculative Normal guess.
        NodeLinker.Link(InstructionSuccessorType.Normal, from, target);
        from.SpeculativelyWiredSuccessors.Should().Contain(target);

        // The target is later observed and re-reached via a different edge type.
        target.SetSpeculative(false);
        NodeLinker.Link(InstructionSuccessorType.CallToReturn, from, target);

        from.SuccessorsPerType[InstructionSuccessorType.CallToReturn].Should().Contain(target);
        from.SuccessorsPerType[InstructionSuccessorType.Normal].Should().NotContain(target);
        from.SpeculativelyWiredSuccessors.Should().BeEmpty();
        SuccessorConsistency.AssertConsistent(from);
    }

    [Theory]
    [InlineData(InstructionSuccessorType.Normal, InstructionSuccessorType.CallToReturn)]
    [InlineData(InstructionSuccessorType.CallToReturn, InstructionSuccessorType.Normal)]
    public void EdgeToInstructionAfterCallKeepsEveryObservedType(InstructionSuccessorType first, InstructionSuccessorType second) {
        // Arrange
        CfgInstruction from = CreateObservedInto(A);
        CfgInstruction to = CreateObservedNode(from.NextInMemoryAddress32.ToSegmentedAddress());

        // Act
        NodeLinker.Link(first, from, to);
        NodeLinker.Link(second, from, to);

        // Assert
        from.Successors.Should().Equal(to);
        from.SuccessorsPerType[first].Should().Equal(to);
        from.SuccessorsPerType[second].Should().Equal(to);
        SuccessorConsistency.AssertConsistent(from);
    }

    [Fact]
    public void EdgeToInstructionAfterCallKeepsFirstTypeWhenOnlyReturnsReachIt() {
        // Arrange
        CfgInstruction from = CreateObservedInto(A);
        CfgInstruction to = CreateObservedNode(from.NextInMemoryAddress32.ToSegmentedAddress());

        // Act
        NodeLinker.Link(InstructionSuccessorType.CallToReturn, from, to);
        NodeLinker.Link(InstructionSuccessorType.CallToMisalignedReturn, from, to);

        // Assert
        from.SuccessorsPerType.Keys.Should().Equal(InstructionSuccessorType.CallToReturn);
        SuccessorConsistency.AssertConsistent(from);
    }

    [Fact]
    public void ReplacingACallKeepsItsEdgeOpenForTheReturnType() {
        // Arrange: the call reached the instruction after it directly, then a new instruction replaces the call.
        CfgInstruction replaced = CreateObservedInto(A);
        CfgInstruction to = CreateObservedNode(replaced.NextInMemoryAddress32.ToSegmentedAddress());
        NodeLinker.Link(InstructionSuccessorType.Normal, replaced, to);
        CfgInstruction replacement = Parser.ParseInstructionAt(A);

        // Act
        NodeLinker.ReplaceInstruction(replaced, replacement);
        NodeLinker.Link(InstructionSuccessorType.CallToReturn, replacement, to);

        // Assert
        replacement.SuccessorsPerType[InstructionSuccessorType.Normal].Should().Equal(to);
        replacement.SuccessorsPerType[InstructionSuccessorType.CallToReturn].Should().Equal(to);
        SuccessorConsistency.AssertConsistent(replacement);
    }

    [Fact]
    public void EdgeToSelectorAfterCallKeepsEveryObservedType() {
        // Arrange: the interrupt returned to one variant of the code after the into.
        CfgInstruction from = CreateObservedInto(A);
        SegmentedAddress next = from.NextInMemoryAddress32.ToSegmentedAddress();
        CfgInstruction variantA = WriteNopAndParse(next);
        WriteRet(next);
        CfgInstruction variantB = Parser.ParseInstructionAt(next);
        NodeLinker.Link(InstructionSuccessorType.CallToReturn, from, variantA);

        // Act: another type reaches the other variant, then a third type reaches the first variant again.
        ICfgNode selector = NodeLinker.Link(InstructionSuccessorType.Normal, from, variantB);
        NodeLinker.Link(InstructionSuccessorType.CallToMisalignedReturn, from, variantA);

        // Assert
        selector.Should().BeOfType<SelectorNode>();
        from.SuccessorsPerType[InstructionSuccessorType.CallToReturn].Should().Equal(selector);
        from.SuccessorsPerType[InstructionSuccessorType.Normal].Should().Equal(selector);
        from.SuccessorsPerType[InstructionSuccessorType.CallToMisalignedReturn].Should().Equal(selector);
        SuccessorConsistency.AssertConsistent(from);
    }

    [Fact]
    public void RemoveEdgeClearsAllMetadataAndIsConsistent() {
        CfgInstruction from = CreateObservedNode(A);
        CfgInstruction to = CreateSpeculativeNode(B);
        NodeLinker.Link(InstructionSuccessorType.Normal, from, to);

        NodeLinker.RemoveEdge(from, to);

        from.Successors.Should().NotContain(to);
        from.SpeculativelyWiredSuccessors.Should().NotContain(to);
        from.SuccessorsPerType.Values.SelectMany(bucket => bucket).Should().NotContain(to);
        to.Predecessors.Should().NotContain(from);
        SuccessorConsistency.AssertConsistent(from);
    }

    [Fact]
    public void ReplacingSpeculativelyWiredSuccessorMigratesProvenanceToNewTarget() {
        CfgInstruction predecessor = CreateObservedNode(A);
        CfgInstruction speculativeTarget = CreateSpeculativeNode(B);
        NodeLinker.Link(InstructionSuccessorType.Normal, predecessor, speculativeTarget);
        predecessor.SpeculativelyWiredSuccessors.Should().Contain(speculativeTarget);

        CfgInstruction observedTarget = CreateObservedNode(B);
        NodeLinker.ReplaceInstruction(speculativeTarget, observedTarget);

        predecessor.Successors.Should().Contain(observedTarget);
        predecessor.SpeculativelyWiredSuccessors.Should().NotContain(speculativeTarget);
        predecessor.SpeculativelyWiredSuccessors.Should().Contain(observedTarget);
        SuccessorConsistency.AssertConsistent(predecessor);
        SuccessorConsistency.AssertConsistent(observedTarget);
    }

    [Fact]
    public void SelectorNodeBetweenVariantsIsConsistent() {
        CfgInstruction predecessor = CreateObservedNode(A);
        // Two distinct signatures parsed at the same address (NOP then RET), giving two variants.
        WriteNop(B);
        CfgInstruction variantA = WriteNopAndParse(B);
        NodeIndex.Insert(variantA);
        WriteRet(B);
        CfgInstruction variantB = Parser.ParseInstructionAt(B);
        NodeIndex.Insert(variantB);

        NodeLinker.Link(InstructionSuccessorType.Normal, predecessor, variantA);
        SelectorNode selector = NodeLinker.CreateSelectorNodeBetween(variantA, variantB);

        selector.Successors.Should().Contain(variantA);
        selector.Successors.Should().Contain(variantB);
        SuccessorConsistency.AssertConsistent(selector);
        SuccessorConsistency.AssertConsistent(predecessor);
    }

    private CfgInstruction CreateObservedInto(SegmentedAddress address) {
        const byte intoOpcode = 0xCE;
        Memory.UInt8[address.Segment, address.Offset] = intoOpcode;
        return Parser.ParseInstructionAt(address);
    }

    [Fact]
    public void ConsistencyCheckRejectsTypedSuccessorNotInSuccessorSet() {
        CfgInstruction node = CreateObservedNode(A);
        CfgInstruction orphan = CreateObservedNode(B);
        node.SuccessorsPerType[InstructionSuccessorType.Normal] = new HashSet<ICfgNode> { orphan };

        Action assert = () => SuccessorConsistency.AssertConsistent(node);

        assert.Should().Throw<Xunit.Sdk.XunitException>();
    }
}
