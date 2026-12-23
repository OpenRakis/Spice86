namespace Spice86.Tests;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Gdb;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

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
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(60)]
    [InlineData(62)]
    public void WriteAllRegisters_RefusesAnIncompletePayloadAndChangesNothing(int byteCount) {
        // Arrange
        State state = new(CpuModel.INTEL_80386) { AX = 0x1234, DS = 0x5678, CS = 0x2001, IP = 0x0100 };
        using GdbIo io = new(0, NullLogger.Instance);
        GdbCommandRegisterHandler handler = new(state, io, NullLogger.Instance);
        string before = handler.ReadAllRegisters();

        // Act
        string response = handler.WriteAllRegisters(string.Concat(Enumerable.Repeat("11", byteCount)));

        // Assert
        response.Should().Be(io.GenerateResponse("E01"));
        handler.ReadAllRegisters().Should().Be(before);
    }
}
