namespace Spice86.Tests.Dos;

using FluentAssertions;

using Spice86.Core.Emulator.Devices.Cmos;
using Spice86.Tests.Utility;

using Xunit;

/// <summary>
/// Tests of INT 21h set date (AH=2Bh) and set time (AH=2Dh): a successful set changes what
/// get date (AH=2Ah) and get time (AH=2Ch) return, an invalid set returns 0xFF and changes
/// nothing, and a write to the CMOS date and time registers through ports 0x70/0x71 changes
/// what the DOS services and a CMOS read return. The machine clock is the cycle-based clock
/// of the fixture, so no time passes between the service calls of one test.
/// </summary>
public sealed class DosInt21SetDateTimeTests : IDisposable {
    private static readonly DateTimeOffset ClockStart = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly TempFile _tempFile;
    private readonly DosTestFixture _fixture;

    public DosInt21SetDateTimeTests() {
        _tempFile = new TempFile("Spice86_Int21_SetDateTime_Tests");
        _fixture = new DosTestFixture(_tempFile.Path, ClockStart);
    }

    public void Dispose() {
        _fixture.Dispose();
        _tempFile.Dispose();
    }

    [Fact]
    public void SetDateThenGetDateReturnsNewDateWithDayOfWeek() {
        // Arrange: 2024-03-15 is a Friday, DOS day of week 5 (0 = Sunday).
        _fixture.State.CX = 2024;
        _fixture.State.DH = 3;
        _fixture.State.DL = 15;
        _fixture.State.AH = 0x2B;

        // Act
        _fixture.DosInt21Handler.Run();
        byte setResult = _fixture.State.AL;
        _fixture.State.AH = 0x2A;
        _fixture.DosInt21Handler.Run();

        // Assert
        setResult.Should().Be(0);
        _fixture.State.CX.Should().Be(2024);
        _fixture.State.DH.Should().Be(3);
        _fixture.State.DL.Should().Be(15);
        _fixture.State.AL.Should().Be(5, "2024-03-15 is a Friday");
    }

    [Fact]
    public void SetTimeThenGetTimeReturnsNewTimeWithHundredths() {
        // Arrange
        _fixture.State.CH = 13;
        _fixture.State.CL = 14;
        _fixture.State.DH = 15;
        _fixture.State.DL = 50;
        _fixture.State.AH = 0x2D;

        // Act
        _fixture.DosInt21Handler.Run();
        byte setResult = _fixture.State.AL;
        _fixture.State.AH = 0x2C;
        _fixture.DosInt21Handler.Run();

        // Assert
        setResult.Should().Be(0);
        _fixture.State.CH.Should().Be(13);
        _fixture.State.CL.Should().Be(14);
        _fixture.State.DH.Should().Be(15);
        _fixture.State.DL.Should().Be(50);
    }

    [Fact]
    public void SetTimeThenTimeKeepsAdvancingFromIt() {
        // Arrange
        _fixture.State.CH = 13;
        _fixture.State.CL = 14;
        _fixture.State.DH = 15;
        _fixture.State.DL = 0;
        _fixture.State.AH = 0x2D;
        _fixture.DosInt21Handler.Run();

        // Act: the fixture clock advances one emulated second every 333333 cycles.
        _fixture.State.Cycles += 333333 * 2;
        _fixture.State.AH = 0x2C;
        _fixture.DosInt21Handler.Run();

        // Assert
        _fixture.State.CH.Should().Be(13);
        _fixture.State.CL.Should().Be(14);
        _fixture.State.DH.Should().Be(17);
    }

    [Fact]
    public void SetDateDoesNotChangeElapsedTimeMs() {
        // Arrange
        double elapsedBefore = _fixture.EmulatedClock.ElapsedTimeMs;
        _fixture.State.CX = 2099;
        _fixture.State.DH = 12;
        _fixture.State.DL = 31;
        _fixture.State.AH = 0x2B;

        // Act
        _fixture.DosInt21Handler.Run();

        // Assert: the cycle-based clock does not advance when no instruction runs, so the
        // elapsed time is exactly unchanged by the set.
        _fixture.EmulatedClock.ElapsedTimeMs.Should().Be(elapsedBefore);
    }

    [Fact]
    public void SetDateBefore1980ReturnsFFAndChangesNothing() {
        // Arrange
        _fixture.State.CX = 1979;
        _fixture.State.DH = 1;
        _fixture.State.DL = 1;
        _fixture.State.AH = 0x2B;

        // Act
        _fixture.DosInt21Handler.Run();
        byte setResult = _fixture.State.AL;
        _fixture.State.AH = 0x2A;
        _fixture.DosInt21Handler.Run();

        // Assert
        setResult.Should().Be(0xFF);
        _fixture.State.CX.Should().Be(1980);
        _fixture.State.DH.Should().Be(1);
        _fixture.State.DL.Should().Be(1);
    }

    [Fact]
    public void SetDateWithInvalidDayReturnsFFAndChangesNothing() {
        // Arrange: February 30 does not exist.
        _fixture.State.CX = 2024;
        _fixture.State.DH = 2;
        _fixture.State.DL = 30;
        _fixture.State.AH = 0x2B;

        // Act
        _fixture.DosInt21Handler.Run();
        byte setResult = _fixture.State.AL;
        _fixture.State.AH = 0x2A;
        _fixture.DosInt21Handler.Run();

        // Assert
        setResult.Should().Be(0xFF);
        _fixture.State.CX.Should().Be(1980);
    }

    [Fact]
    public void SetTimeWithInvalidHourReturnsFFAndChangesNothing() {
        // Arrange
        _fixture.State.CH = 24;
        _fixture.State.CL = 0;
        _fixture.State.DH = 0;
        _fixture.State.DL = 0;
        _fixture.State.AH = 0x2D;

        // Act
        _fixture.DosInt21Handler.Run();
        byte setResult = _fixture.State.AL;
        _fixture.State.AH = 0x2C;
        _fixture.DosInt21Handler.Run();

        // Assert
        setResult.Should().Be(0xFF);
        _fixture.State.CH.Should().Be(0);
        _fixture.State.CL.Should().Be(0);
    }

    [Fact]
    public void CmosWriteInBcdModeChangesDosTimeDateAndCmosRead() {
        // Arrange: the RTC starts in BCD mode. Write 45 seconds, 30 minutes, 12 hours,
        // day 17, month 6, year 93, century 20 as BCD values through the ports.
        WriteCmos(CmosRegisterAddresses.Seconds, 0x45);
        WriteCmos(CmosRegisterAddresses.Minutes, 0x30);
        WriteCmos(CmosRegisterAddresses.Hours, 0x12);
        WriteCmos(CmosRegisterAddresses.DayOfMonth, 0x17);
        WriteCmos(CmosRegisterAddresses.Month, 0x06);
        WriteCmos(CmosRegisterAddresses.Year, 0x93);
        WriteCmos(CmosRegisterAddresses.Century, 0x20);

        // Act
        _fixture.State.AH = 0x2C;
        _fixture.DosInt21Handler.Run();
        byte hour = _fixture.State.CH;
        byte minute = _fixture.State.CL;
        byte second = _fixture.State.DH;
        _fixture.State.AH = 0x2A;
        _fixture.DosInt21Handler.Run();

        // Assert
        hour.Should().Be(12);
        minute.Should().Be(30);
        second.Should().Be(45);
        _fixture.State.CX.Should().Be(2093);
        _fixture.State.DH.Should().Be(6);
        _fixture.State.DL.Should().Be(17);
        ReadCmos(CmosRegisterAddresses.Seconds).Should().Be(0x45);
        ReadCmos(CmosRegisterAddresses.Year).Should().Be(0x93);
    }

    [Fact]
    public void CmosWriteInBinaryModeChangesDosTimeDateAndCmosRead() {
        // Arrange: Status Register B bit 2 selects the binary data mode.
        byte statusB = ReadCmos(CmosRegisterAddresses.StatusRegisterB);
        WriteCmos(CmosRegisterAddresses.StatusRegisterB, (byte)(statusB | 0x04));
        WriteCmos(CmosRegisterAddresses.Seconds, 45);
        WriteCmos(CmosRegisterAddresses.Minutes, 30);
        WriteCmos(CmosRegisterAddresses.Hours, 12);
        WriteCmos(CmosRegisterAddresses.DayOfMonth, 17);
        WriteCmos(CmosRegisterAddresses.Month, 6);
        WriteCmos(CmosRegisterAddresses.Year, 93);
        WriteCmos(CmosRegisterAddresses.Century, 20);

        // Act
        _fixture.State.AH = 0x2C;
        _fixture.DosInt21Handler.Run();
        byte hour = _fixture.State.CH;
        byte second = _fixture.State.DH;
        _fixture.State.AH = 0x2A;
        _fixture.DosInt21Handler.Run();

        // Assert
        hour.Should().Be(12);
        second.Should().Be(45);
        _fixture.State.CX.Should().Be(2093);
        _fixture.State.DL.Should().Be(17);
        ReadCmos(CmosRegisterAddresses.Seconds).Should().Be(45);
    }

    [Fact]
    public void InvalidCmosWriteChangesNothing() {
        // Arrange: in BCD mode 0x60 encodes minute 60, which does not exist.
        byte secondsBefore = ReadCmos(CmosRegisterAddresses.Seconds);

        // Act
        WriteCmos(CmosRegisterAddresses.Minutes, 0x60);

        // Assert
        ReadCmos(CmosRegisterAddresses.Minutes).Should().Be(0, "the clock started at midnight and minute 60 was rejected");
        ReadCmos(CmosRegisterAddresses.Seconds).Should().Be(secondsBefore);
    }

    [Fact]
    public void InvalidBcdCmosWriteChangesNothing() {
        // Arrange: 0x2F is not a valid BCD value (low nibble 0xF > 9).
        // Act
        WriteCmos(CmosRegisterAddresses.Seconds, 0x2F);

        // Assert
        ReadCmos(CmosRegisterAddresses.Seconds).Should().Be(0, "the clock started at midnight and the invalid BCD write was rejected");
    }

    private void WriteCmos(byte register, byte value) {
        _fixture.IoPortDispatcher.WriteByte(CmosPorts.Address, register);
        _fixture.IoPortDispatcher.WriteByte(CmosPorts.Data, value);
    }

    private byte ReadCmos(byte register) {
        _fixture.IoPortDispatcher.WriteByte(CmosPorts.Address, register);
        return _fixture.IoPortDispatcher.ReadByte(CmosPorts.Data);
    }
}
