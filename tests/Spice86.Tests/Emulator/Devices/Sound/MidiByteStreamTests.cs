namespace Spice86.Tests.Emulator.Devices.Sound;

using FluentAssertions;

using Spice86.Core.Emulator.Devices.Sound.Midi;

using Xunit;

/// <summary>
/// How the byte stream that a program sends becomes the MIDI messages that the synthesizer plays.
/// A short message holds its status byte in bits 0 to 7 and its data bytes above.
/// </summary>
[Trait("Category", "Sound")]
public sealed class MidiByteStreamTests {
    [Theory]
    [InlineData(new byte[] { 0x90, 0x3C, 0x40 }, 0x403C90u)]
    [InlineData(new byte[] { 0x81, 0x3C, 0x00 }, 0x003C81u)]
    [InlineData(new byte[] { 0xA2, 0x3C, 0x10 }, 0x103CA2u)]
    [InlineData(new byte[] { 0xB3, 0x07, 0x7F }, 0x7F07B3u)]
    [InlineData(new byte[] { 0xC4, 0x05 }, 0x0005C4u)]
    [InlineData(new byte[] { 0xD5, 0x22 }, 0x0022D5u)]
    [InlineData(new byte[] { 0xE6, 0x00, 0x40 }, 0x4000E6u)]
    public void AChannelMessageIsPlayedOnceWhenItIsComplete(byte[] bytes, uint expected) {
        // Arrange
        using RecordingMidiDevice device = new();

        // Act
        device.Send(bytes[..^1]);
        int playedBeforeLastByte = device.ShortMessages.Count;
        device.Send(bytes[^1]);

        // Assert
        playedBeforeLastByte.Should().Be(0);
        device.ShortMessages.Should().Equal(expected);
    }

    [Fact]
    public void ASysexLongerThanTheInitialBufferIsPlayedWhole() {
        // Arrange
        using RecordingMidiDevice device = new();
        byte[] sysex = new byte[300];
        for (int i = 0; i < sysex.Length; i++) {
            sysex[i] = (byte)(i & 0x7F);
        }
        sysex[0] = 0xF0;
        sysex[^1] = 0xF7;

        // Act
        device.Send(sysex);
        device.Send(0x90, 0x3C, 0x40);

        // Assert
        device.SysexMessages.Should().ContainSingle().Which.Should().Equal(sysex);
        device.ShortMessages.Should().Equal(0x403C90u);
    }

    /// <summary>Known wrong behaviour. With running status, two more data bytes are a second note on
    /// (0x413E90), so the messages must be 0x403C90 and 0x413E90. Today each of these data bytes plays the
    /// first note again. Replace the expected messages when this is fixed.</summary>
    [Fact]
    [Trait("KnownBug", "#2565")]
    public void RunningStatusDataBytesRepeatThePreviousMessage() {
        // Arrange
        using RecordingMidiDevice device = new();

        // Act
        device.Send(0x90, 0x3C, 0x40, 0x3E, 0x41);

        // Assert
        device.ShortMessages.Should().Equal(0x403C90u, 0x403C90u, 0x403C90u);
    }

    /// <summary>Known wrong behaviour. A real-time byte does not change the message around it, so the note on
    /// (0x403C90) must be played. Today the clock byte discards the note's status, the note is lost, and its
    /// remaining byte plays the clock again. When this is fixed, replace this with an assertion that the
    /// note is played.</summary>
    [Fact]
    [Trait("KnownBug", "#2566")]
    public void ARealTimeByteInsideAMessageLosesTheMessage() {
        // Arrange
        using RecordingMidiDevice device = new();

        // Act
        device.Send(0x90, 0x3C, 0xF8, 0x40);

        // Assert
        device.ShortMessages.Should().NotContain(0x403C90u);
    }

    /// <summary>Known wrong behaviour. A real-time byte is not part of the system exclusive message around
    /// it, so the message must be F0 41 10 F7. Today the byte is kept as its data. Replace the expected bytes
    /// when this is fixed.</summary>
    [Fact]
    [Trait("KnownBug", "#2566")]
    public void ARealTimeByteInsideASysexBecomesItsData() {
        // Arrange
        using RecordingMidiDevice device = new();

        // Act
        device.Send(0xF0, 0x41, 0xF8, 0x10, 0xF7);

        // Assert
        device.SysexMessages.Should().ContainSingle().Which.Should().Equal(0xF0, 0x41, 0xF8, 0x10, 0xF7);
    }

    private sealed class RecordingMidiDevice : MidiDevice {
        public List<uint> ShortMessages { get; } = [];
        public List<byte[]> SysexMessages { get; } = [];

        public void Send(params byte[] bytes) {
            foreach (byte value in bytes) {
                SendByte(value);
            }
        }

        protected override void PlayShortMessage(uint message) => ShortMessages.Add(message);

        protected override void PlaySysex(ReadOnlySpan<byte> data) => SysexMessages.Add(data.ToArray());
    }
}
