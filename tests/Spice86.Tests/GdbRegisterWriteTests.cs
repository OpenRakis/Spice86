namespace Spice86.Tests;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Gdb;
using Spice86.Shared.Emulator.Memory;

using Xunit;

public sealed class GdbRegisterWriteTests {
    [Theory]
    [InlineData("8=45230100", 0x1000, 0x2345)]
    [InlineData("8=45230200", 0x2234, 0x0005)]
    [InlineData("8=EFFF1000", 0xFFFF, 0xFFFF)]
    public void WriteRegister_TakesThePhysicalAddressForPc(string command, int expectedSegment, int expectedOffset) {
        // Arrange
        State state = new(CpuModel.INTEL_80386) { CS = 0x1000, IP = 0x0100 };
        using GdbIo io = new(0, NullLogger.Instance);
        GdbCommandRegisterHandler handler = new(state, io, NullLogger.Instance);

        // Act
        string response = handler.WriteRegister(command);

        // Assert
        response.Should().Be(io.GenerateResponse("OK"));
        state.IpSegmentedAddress.Should().Be(new SegmentedAddress((ushort)expectedSegment, (ushort)expectedOffset));
    }

    [Theory]
    [InlineData("8=23010100", "A=00100000", 0x1000, 0x0123)]
    [InlineData("A=00100000", "8=23010100", 0x1000, 0x0123)]
    [InlineData("8=23010100", "A=00300000", 0x3000, 0x0003)]
    public void WriteRegister_KeepsPcWhenCsIsWritten(string first, string second, int expectedSegment, int expectedOffset) {
        // Arrange
        State state = new(CpuModel.INTEL_80386) { CS = 0x2000, IP = 0x0456 };
        using GdbIo io = new(0, NullLogger.Instance);
        GdbCommandRegisterHandler handler = new(state, io, NullLogger.Instance);

        // Act
        handler.WriteRegister(first);
        handler.WriteRegister(second);

        // Assert: the last case is a code segment that cannot reach $pc, so IP stays
        state.IpSegmentedAddress.Should().Be(new SegmentedAddress((ushort)expectedSegment, (ushort)expectedOffset));
    }

    [Fact]
    public void WriteAllRegisters_RestoresWhatReadAllRegistersReturned() {
        // Arrange
        State state = new(CpuModel.INTEL_80386) { AX = 0x1234, DS = 0x5678, CS = 0x2001, IP = 0x0100 };
        using GdbIo io = new(0, NullLogger.Instance);
        GdbCommandRegisterHandler handler = new(state, io, NullLogger.Instance);
        string packet = handler.ReadAllRegisters();
        string registers = packet[(packet.IndexOf('$') + 1)..packet.IndexOf('#')];
        state.AX = 0;
        state.DS = 0;
        state.CS = 0x3000;
        state.IP = 0;

        // Act
        string response = handler.WriteAllRegisters(registers);

        // Assert
        response.Should().Be(io.GenerateResponse("OK"));
        state.AX.Should().Be(0x1234);
        state.DS.Should().Be(0x5678);
        state.IpSegmentedAddress.Should().Be(new SegmentedAddress(0x2001, 0x0100));
    }

    [Theory]
    [InlineData("8=F0FF1000")] // $pc one byte above FFFF:FFFF
    [InlineData("8=00001100")]
    [InlineData("8=FFFFFFFF")]
    [InlineData("A=00000100")] // $cs above FFFF
    [InlineData("8=4523010")]
    [InlineData("8=452301000")]
    [InlineData("8=4523010G")]
    [InlineData("8=")]
    [InlineData("8")]
    [InlineData("")]
    [InlineData("G=45230100")]
    [InlineData("0=1234567 ")]
    [InlineData("0= 1234567")]
    [InlineData("0=0x123456")]
    [InlineData("8 =45230100")]
    [InlineData("123456789=45230100")]
    public void WriteRegister_RefusesWhatItCannotWriteAndChangesNothing(string command) {
        AssertRefusedWithoutAnyChange(handler => handler.WriteRegister(command));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(120)]
    [InlineData(124)]
    [InlineData(127)]
    [InlineData(129)]
    public void WriteAllRegisters_RefusesAnIncompletePayloadAndChangesNothing(int digitCount) {
        AssertRefusedWithoutAnyChange(handler => handler.WriteAllRegisters(new string('0', digitCount)));
    }

    [Theory]
    [InlineData("1 ")]
    [InlineData(" 1")]
    [InlineData("0G")]
    public void WriteAllRegisters_RefusesWhatIsNotHexAndChangesNothing(string value) {
        AssertRefusedWithoutAnyChange(handler => handler.WriteAllRegisters(value.PadRight(128, '0')));
    }

    [Theory]
    [InlineData(8, "F0FF1000")]
    [InlineData(8, "FFFFFFFF")]
    [InlineData(10, "00000100")]
    public void WriteAllRegisters_RefusesAnAddressThatCsIpCannotHoldAndChangesNothing(int register, string value) {
        const int digitsPerRegister = 8;
        string registers = new string('0', register * digitsPerRegister) + value;

        AssertRefusedWithoutAnyChange(handler => handler.WriteAllRegisters(registers.PadRight(16 * digitsPerRegister, '0')));
    }

    [Theory]
    [InlineData("FFFFFFFF")]
    [InlineData("80000000")]
    public void UnknownRegisterReadsAsZeroAndIgnoresWrites(string index) {
        // Arrange
        State state = NewState();
        using GdbIo io = new(0, NullLogger.Instance);
        GdbCommandRegisterHandler handler = new(state, io, NullLogger.Instance);
        string before = handler.ReadAllRegisters();

        // Act
        string readResponse = handler.ReadRegister(index);
        string writeResponse = handler.WriteRegister($"{index}=45230100");

        // Assert
        readResponse.Should().Be(io.GenerateResponse("00000000"));
        writeResponse.Should().Be(io.GenerateResponse("OK"));
        handler.ReadAllRegisters().Should().Be(before);
    }

    [Theory]
    [InlineData("G")]
    [InlineData("123456789")]
    public void ReadRegister_AnswersUnsupportedWhenTheIndexIsNotANumberItCanRead(string index) {
        // Arrange
        using GdbIo io = new(0, NullLogger.Instance);
        GdbCommandRegisterHandler handler = new(NewState(), io, NullLogger.Instance);

        // Act
        string response = handler.ReadRegister(index);

        // Assert
        response.Should().Be(io.GenerateUnsupportedResponse());
    }

    private static State NewState() =>
        new(CpuModel.INTEL_80386) { AX = 0x1234, DS = 0x5678, CS = 0x2001, IP = 0x0100 };

    private static void AssertRefusedWithoutAnyChange(Func<GdbCommandRegisterHandler, string> write) {
        // Arrange
        using GdbIo io = new(0, NullLogger.Instance);
        GdbCommandRegisterHandler handler = new(NewState(), io, NullLogger.Instance);
        string before = handler.ReadAllRegisters();

        // Act
        string response = write(handler);

        // Assert
        response.Should().Be(io.GenerateResponse("E01"));
        handler.ReadAllRegisters().Should().Be(before);
    }
}
