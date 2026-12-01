namespace Spice86.Tests.Emulator.Devices.Sound;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Audio.Filters;
using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.Devices.Sound.Midi;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;

using Xunit;

/// <summary>
/// The MPU-401 ports as the Sound Blaster Series Hardware Programming Guide describes them: commands go to
/// port 331h. In UART mode, the bytes that a program writes to port 330h are MIDI data.
/// </summary>
[Trait("Category", "Sound")]
public sealed class Mpu401PortTests : IDisposable {
    private const ushort DataPort = 0x330;
    private const ushort CommandPort = 0x331;
    private const byte Reset = 0xFF;
    private const byte EnterUartMode = 0x3F;

    private readonly PauseHandler _pauseHandler;
    private readonly SoftwareMixer _mixer;
    private readonly IOPortDispatcher _ports;
    private readonly Midi _midi;

    public Mpu401PortTests() {
        ILogger logger = Substitute.For<ILogger>();
        State state = new(CpuModel.INTEL_80386);
        _ports = new IOPortDispatcher(new AddressReadWriteBreakpoints(), state, logger,
            failOnUnhandledPort: false);
        _pauseHandler = new PauseHandler(logger);
        _mixer = new SoftwareMixer(AudioEngine.Dummy, _pauseHandler);
        Configuration configuration = new() { AudioEngine = AudioEngine.Dummy };
        _midi = new Midi(configuration, _mixer, state, _ports, mt32RomsPath: null,
            failOnUnhandledPort: false, logger);
    }

    public void Dispose() {
        _midi.Dispose();
        _mixer.Dispose();
        _pauseHandler.Dispose();
    }

    [Fact]
    public void CommandsOnTheCommandPortSwitchTheMode() {
        // Act
        _ports.WriteByte(CommandPort, EnterUartMode);
        GeneralMidiState afterEnter = _midi.State;
        _ports.WriteByte(CommandPort, Reset);

        // Assert
        afterEnter.Should().Be(GeneralMidiState.UartMode);
        _midi.State.Should().Be(GeneralMidiState.NormalMode);
    }

    [Fact]
    public void MidiDataOnTheDataPortIsNotAcknowledged() {
        // Arrange
        _ports.WriteByte(CommandPort, EnterUartMode);
        _ports.ReadByte(DataPort).Should().Be(0xFE);

        // Act
        _ports.WriteByte(DataPort, 0x90);

        // Assert: bit 7 is set when there is nothing to read
        (_ports.ReadByte(CommandPort) & 0x80).Should().Be(0x80);
        _midi.State.Should().Be(GeneralMidiState.UartMode);
    }

    /// <summary>Known wrong behaviour. In UART mode, a byte on the data port is MIDI data, so FFh must be
    /// sent on and the interface must stay in UART mode. Today it resets the interface. When this is fixed,
    /// expect UartMode.</summary>
    [Fact]
    [Trait("KnownBug", "#2567")]
    public void AnFfByteOnTheDataPortResetsTheInterface() {
        // Arrange
        _ports.WriteByte(CommandPort, EnterUartMode);

        // Act
        _ports.WriteByte(DataPort, Reset);

        // Assert
        _midi.State.Should().Be(GeneralMidiState.NormalMode);
    }

    /// <summary>Known wrong behaviour. Commands go to port 331h only, so 3Fh on the data port must not
    /// change the mode. Today it enters UART mode and is not sent on as MIDI data, which loses the notes and
    /// values that are 3Fh. When this is fixed, expect NormalMode.</summary>
    [Fact]
    [Trait("KnownBug", "#2567")]
    public void A3FhByteOnTheDataPortEntersUartMode() {
        // Arrange
        _ports.WriteByte(CommandPort, Reset);

        // Act
        _ports.WriteByte(DataPort, EnterUartMode);

        // Assert
        _midi.State.Should().Be(GeneralMidiState.UartMode);
    }
}
