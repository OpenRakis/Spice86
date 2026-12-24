namespace Spice86.Tests.Function;

using FluentAssertions;

using Spice86.Core.Emulator.Function;
using Spice86.Shared.Emulator.Memory;

using Xunit;

public class FunctionCallStackTest {
    [Fact]
    public void CurrentReturnsLastPushedCall() {
        FunctionCallStack stack = new();
        FunctionCall firstCall = CreateCall(0x1000, 0x0100, 0x0200);
        FunctionCall secondCall = CreateCall(0x2000, 0x0200, 0x0300);

        stack.Push(firstCall);
        stack.Push(secondCall);

        stack.Current.Should().Be(secondCall);
        stack.Count.Should().Be(2);
    }

    [Fact]
    public void FindReturnMatchReturnsTopMatchFirst() {
        FunctionCallStack stack = new();
        FunctionCall olderCall = CreateCall(0x1000, 0x0100, 0x0200);
        FunctionCall newerCall = CreateCall(0x2000, 0x0200, 0x0200);

        stack.Push(olderCall);
        stack.Push(newerCall);

        FunctionCallStackMatch? match = stack.FindReturnMatch(ReturnAddress(0x0200), StackAddress(0x0200));

        match.Should().NotBeNull();
        match.Value.FunctionCall.Should().Be(newerCall);
        match.Value.IsTop.Should().BeTrue();
    }

    [Fact]
    public void PopThroughRemovesMatchedCallAndNewerCalls() {
        FunctionCallStack stack = new();
        FunctionCall firstCall = CreateCall(0x1000, 0x0100, 0x0101);
        FunctionCall secondCall = CreateCall(0x2000, 0x0200, 0x0201);
        FunctionCall thirdCall = CreateCall(0x3000, 0x0300, 0x0301);

        stack.Push(firstCall);
        stack.Push(secondCall);
        stack.Push(thirdCall);
        FunctionCallStackMatch? match = stack.FindReturnMatch(ReturnAddress(0x0201), StackAddress(0x0200));

        match.Should().NotBeNull();
        FunctionCallStackMatch nonNullMatch = match.Value;
        stack.PopThrough(nonNullMatch);

        stack.Count.Should().Be(1);
        stack.Current.Should().Be(firstCall);
    }

    [Fact]
    public void FindReturnMatchReturnsNullWhenNoExpectedReturnMatches() {
        FunctionCallStack stack = new();
        FunctionCall firstCall = CreateCall(0x1000, 0x0100, 0x0101);
        FunctionCall secondCall = CreateCall(0x2000, 0x0200, 0x0201);

        stack.Push(firstCall);
        stack.Push(secondCall);

        FunctionCallStackMatch? match = stack.FindReturnMatch(ReturnAddress(0x0301), StackAddress(0x0200));

        match.Should().BeNull();
        stack.Count.Should().Be(2);
        stack.Current.Should().Be(secondCall);
    }

    [Fact]
    public void FindReturnMatchSkipsFrameAboveStackAddress() {
        // Two stacks in one segment wait at the same return address. The return happens on the lower
        // stack, so the frame of the higher one is still in place.
        FunctionCallStack stack = new();
        FunctionCall lowerStackCall = CreateCall(0x1000, 0x0100, 0x0200);
        stack.Push(lowerStackCall);
        stack.Push(CreateCall(0x1000, 0x0200, 0x0200));

        FunctionCallStackMatch? match = stack.FindReturnMatch(ReturnAddress(0x0200), StackAddress(0x0100));

        match.Should().NotBeNull();
        match.Value.FunctionCall.Should().Be(lowerStackCall);
    }

    [Theory]
    [InlineData(0x2000, 0x0300, false)]
    [InlineData(0x4000, 0x0100, true)]
    public void FindReturnMatchComparesLinearAddressesAcrossStackSegments(ushort segment, ushort offset, bool expectMatch) {
        // The frame is at 3000:0200. A lower offset in a higher segment is above it.
        FunctionCallStack stack = new();
        stack.Push(CreateCall(0x1000, 0x0200, 0x0200));

        FunctionCallStackMatch? match = stack.FindReturnMatch(ReturnAddress(0x0200), new SegmentedAddress(segment, offset));

        match.HasValue.Should().Be(expectMatch);
    }

    [Fact]
    public void FindStackMatchReturnsTopFrameWithMatchingStackAddress() {
        FunctionCallStack stack = new();
        FunctionCall firstCall = CreateCall(0x1000, 0x0100, 0x0200);
        FunctionCall secondCall = CreateCall(0x2000, 0x0200, 0x0300);

        stack.Push(firstCall);
        stack.Push(secondCall);

        FunctionCallStackMatch? match = stack.FindStackMatch(new SegmentedAddress(0x3000, 0x0200));

        match.Should().NotBeNull();
        match.Value.FunctionCall.Should().Be(secondCall);
        match.Value.IsTop.Should().BeTrue();
    }

    [Fact]
    public void FindStackMatchReturnsDeeperFrameWhenTopStackAddressDiffers() {
        // A live nested frame sits lower on the stack than its caller.
        FunctionCallStack stack = new();
        FunctionCall firstCall = CreateCall(0x1000, 0x0200, 0x0200);
        FunctionCall secondCall = CreateCall(0x2000, 0x0100, 0x0300);

        stack.Push(firstCall);
        stack.Push(secondCall);

        FunctionCallStackMatch? match = stack.FindStackMatch(new SegmentedAddress(0x3000, 0x0200));

        match.Should().NotBeNull();
        match.Value.FunctionCall.Should().Be(firstCall);
        match.Value.IsTop.Should().BeFalse();
    }

    [Fact]
    public void FindStackMatchRejectsStaleFrameShadowedByNewerHigherFrame() {
        // A2 is a stale frame left behind by a stack reset: the newer live frame sits higher on the
        // same stack segment, so the candidate is rejected and the scan finds nothing.
        FunctionCallStack stack = new();
        stack.Push(CreateCall(0x1000, 0x0200, 0x0101));
        stack.Push(CreateCall(0x2000, 0x0100, 0x0201));
        stack.Push(CreateCall(0x3000, 0x0200, 0x0301));

        FunctionCallStackMatch? match = stack.FindStackMatch(new SegmentedAddress(0x3000, 0x0100));

        match.Should().BeNull();
        stack.Count.Should().Be(3);
    }

    [Fact]
    public void FindStackMatchIgnoresNewerFramesOnAnotherStackSegment() {
        // A newer frame on a different SS says nothing about the candidate: it is accepted.
        FunctionCallStack stack = new();
        FunctionCall firstCall = CreateCall(0x1000, 0x0100, 0x0200);
        stack.Push(firstCall);
        stack.Push(new FunctionCall(
            CallType.NEAR16,
            new SegmentedAddress(0xF000, 0x2000),
            ReturnAddress(0x0201),
            new SegmentedAddress(0x4000, 0x0300),
            null));

        FunctionCallStackMatch? match = stack.FindStackMatch(new SegmentedAddress(0x3000, 0x0100));

        match.Should().NotBeNull();
        match.Value.FunctionCall.Should().Be(firstCall);
    }

    [Fact]
    public void FindStackMatchReturnsNullWhenNoFrameMatches() {
        FunctionCallStack stack = new();
        stack.Push(CreateCall(0x1000, 0x0100, 0x0200));
        stack.Push(CreateCall(0x2000, 0x0200, 0x0300));

        FunctionCallStackMatch? match = stack.FindStackMatch(new SegmentedAddress(0x3000, 0x0500));

        match.Should().BeNull();
        stack.Count.Should().Be(2);
    }

    private static FunctionCall CreateCall(ushort entryOffset, ushort stackOffset, ushort expectedReturnOffset) {
        return new FunctionCall(
            CallType.NEAR16,
            new SegmentedAddress(0xF000, entryOffset),
            ReturnAddress(expectedReturnOffset),
            new SegmentedAddress(0x3000, stackOffset),
            null);
    }

    private static SegmentedAddress StackAddress(ushort offset) {
        return new SegmentedAddress(0x3000, offset);
    }

    private static SegmentedAddress ReturnAddress(ushort offset) {
        return new SegmentedAddress(0xF000, offset);
    }
}