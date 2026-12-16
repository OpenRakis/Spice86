namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.Emulator.CPU;
using Spice86.Tests.AsmFixtures;

using Xunit;
using Xunit.Sdk;

/// <summary>Focused checks of the memory-expectation diff contract and validation.</summary>
public sealed class MemoryExpectationsTest {
    /// <summary>One failure aggregates typed entries and unlisted nonzero bytes.</summary>
    [Fact]
    public void CorruptionReportAggregatesTypedAndUnlistedDifferences() {
        MemoryExpectations expectations = new(0x30, segment: 0x50);
        expectations.Byte(4, 0xA3, "write byte");
        expectations.Dword(8, 0x12345678, "write dword");
        expectations.Word(0x18, 0xA321, "write word");
        expectations.SavedFlags(0x20, 0x8000 | 0x0002 | Flags.Carry, "saved flags");
        byte[] actual = new byte[0x30];
        actual[1] = 0x11;
        actual[4] = 0xA4;
        actual[8] = 0x77;
        actual[9] = 0x56;
        actual[10] = 0x34;
        actual[11] = 0x12;
        actual[0x18] = 0x20;
        actual[0x19] = 0xA3;
        actual[0x20] = 0x02;
        actual[0x2F] = 0x22;

        XunitException failure = AssertFailure(expectations, actual);

        failure.Message.Should().Contain("Memory diff for scenario:");
        failure.Message.Should().Contain("write byte: byte at 0050:0004 expected=0xA3 actual=0xA4");
        failure.Message.Should().Contain("write word: word at 0050:0018 expected=0xA321 actual=0xA320");
        failure.Message.Should().Contain("write dword: dword at 0050:0008 expected=0x12345678 actual=0x12345677");
        failure.Message.Should().Contain("saved flags: flags at 0050:0020 expected=0x8003 actual=0x0002 differing=CF unnamed=0x8000");
        failure.Message.Should().Contain("unlisted byte at 0050:0001 expected=0x00 actual=0x11");
        failure.Message.Should().Contain("unlisted byte at 0050:002F expected=0x00 actual=0x22");
    }

    /// <summary>An entry cannot extend beyond the expected memory region.</summary>
    [Fact]
    public void OffsetOverflowIsRejected() {
        MemoryExpectations expectations = new(16);

        Action act = () => expectations.Dword(int.MaxValue - 1, 1, "too far");

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    /// <summary>Overlapping entries are rejected in either insertion order.</summary>
    [Fact]
    public void PartialOverlapIsRejectedInEitherInsertionOrder() {
        MemoryExpectations wordFirst = new(16);
        wordFirst.Word(4, 0x1111, "word first");
        Action overlappingByte = () => wordFirst.Byte(5, 1, "overlapping byte");

        InvalidOperationException byteFailure = overlappingByte.Should().Throw<InvalidOperationException>().Which;
        byteFailure.Message.Should().Contain("word first");
        byteFailure.Message.Should().Contain("overlapping byte");

        MemoryExpectations byteFirst = new(16);
        byteFirst.Byte(5, 1, "byte first");
        Action overlappingWord = () => byteFirst.Word(4, 0x1111, "overlapping word");

        InvalidOperationException wordFailure = overlappingWord.Should().Throw<InvalidOperationException>().Which;
        wordFailure.Message.Should().Contain("byte first");
        wordFailure.Message.Should().Contain("overlapping word");
    }

    /// <summary>The compared memory must have exactly the expected length.</summary>
    [Fact]
    public void ActualLengthMustMatchExactly() {
        MemoryExpectations expectations = new(16, segment: 0x50);
        byte[] actual = new byte[15];

        XunitException failure = AssertFailure(expectations, actual);

        failure.Message.Should().Be("Memory diff for scenario:\n  length expected=16 actual=15");
    }

    /// <summary>Unchanged byte ranges use the shared difference format.</summary>
    [Fact]
    public void AssertBytesAggregatesByteDifferencesWithTheSharedFormat() {
        byte[] expected = [0x10, 0x20, 0x30];
        byte[] actual = [0x10, 0x21, 0x32];

        Action act = () => MemoryExpectations.AssertBytes("scenario", 0xF0000, expected, actual, "BIOS bytes stay unchanged");

        XunitException failure = act.Should().Throw<XunitException>().Which;
        failure.Message.Should().Be("Memory diff for scenario:\n  BIOS bytes stay unchanged: byte at 0xF0001 expected=0x20 actual=0x21\n  BIOS bytes stay unchanged: byte at 0xF0002 expected=0x30 actual=0x32");
    }

    private static XunitException AssertFailure(MemoryExpectations expectations, byte[] actual) {
        Action act = () => expectations.AssertMatches("scenario", actual);
        return act.Should().Throw<XunitException>().Which;
    }
}
