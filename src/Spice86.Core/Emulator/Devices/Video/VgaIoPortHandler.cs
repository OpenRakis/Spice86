using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.Devices.Video;


using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Core.Emulator.Devices.Video.Registers;
using Spice86.Core.Emulator.Devices.Video.Registers.Enums;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Shared.Interfaces;

/// <summary>
///     I/O port handler for the VGA card.
/// </summary>
public class VgaIoPortHandler : DefaultIOPortHandler, IStatefulDevice<VgaRegistersState> {
    private readonly AttributeControllerRegisters _attributeRegisters;
    private readonly CrtControllerRegisters _crtRegisters;
    private readonly DacRegisters _dacRegisters;
    private readonly GeneralRegisters _generalRegisters;
    private readonly GraphicsControllerRegisters _graphicsRegisters;
    private readonly SequencerRegisters _sequencerRegisters;
    private readonly IVideoState _videoState;
    private readonly IEmulatedClock _clock;
    private bool _attributeDataMode;
    private const int SequencerRegisterCount = (int)SequencerRegister.MemoryMode + 1;
    private const int CrtControllerRegisterCount = (int)CrtControllerRegister.LineCompare + 1;
    private const int GraphicsControllerRegisterCount = (int)GraphicsControllerRegister.BitMask + 1;
    private const int AttributeControllerRegisterCount = (int)AttributeControllerRegister.ColorSelect + 1;

    /// <summary>
    ///     Create a new VGA I/O port handler.
    /// </summary>
    /// <param name="state">The CPU registers and flags.</param>
    /// <param name="ioPortDispatcher">The class that is responsible for dispatching ports reads and writes to classes that respond to them.</param>
    /// <param name="loggerService">The logger service implementation.</param>
    /// <param name="videoState">Represents the state of the video card.</param>
    /// <param name="clock">The emulated clock driving the beam independently of rendering.</param>
    /// <param name="failOnUnhandledPort">Whether we throw an exception when an I/O port wasn't handled.</param>
    public VgaIoPortHandler(State state, IOPortDispatcher ioPortDispatcher, ILogger loggerService,
        IVideoState videoState, IEmulatedClock clock, bool failOnUnhandledPort) : base(state, failOnUnhandledPort, loggerService) {

        // Initialize registers.
        _attributeRegisters = videoState.AttributeControllerRegisters;
        _graphicsRegisters = videoState.GraphicsControllerRegisters;
        _sequencerRegisters = videoState.SequencerRegisters;
        _crtRegisters = videoState.CrtControllerRegisters;
        _generalRegisters = videoState.GeneralRegisters;
        _dacRegisters = videoState.DacRegisters;
        _videoState = videoState;
        _clock = clock;
        _videoState.BeamTiming.Refresh(0);
        InitPortHandlers(ioPortDispatcher);
    }

    private static IEnumerable<int> HandledPorts =>
        new SortedSet<int> {
            Ports.AttributeAddress,
            Ports.AttributeData,
            Ports.CrtControllerAddress,
            Ports.CrtControllerAddressAlt,
            Ports.CrtControllerAddressAltMirror1,
            Ports.CrtControllerAddressAltMirror2,
            Ports.CrtControllerData,
            Ports.CrtControllerDataAlt,
            Ports.CrtControllerDataAltMirror1,
            Ports.CrtControllerDataAltMirror2,
            Ports.DacAddressReadIndex,
            Ports.DacAddressWriteIndex,
            Ports.DacData,
            Ports.DacPelMask,
            Ports.DacStateRead,
            Ports.FeatureControlRead,
            Ports.FeatureControlWrite,
            Ports.FeatureControlWriteAlt,
            Ports.GraphicsControllerAddress,
            Ports.GraphicsControllerData,
            Ports.InputStatus0Read,
            Ports.InputStatus1Read,
            Ports.InputStatus1ReadAlt,
            Ports.MiscOutputRead,
            Ports.MiscOutputWrite,
            Ports.SequencerAddress,
            Ports.SequencerData,
            Ports.CgaModeControl,
            Ports.CgaColorSelect
        };

    private void InitPortHandlers(IOPortDispatcher ioPortDispatcher) {
        foreach (int port in HandledPorts) {
            ioPortDispatcher.AddIOPortHandler(port, this);
        }
    }

    /// <inheritdoc />
    public override byte ReadByte(ushort port) {
        byte value;
        switch (port) {
            case Ports.DacStateRead:
                value = _dacRegisters.State;
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read DAC State: {Value:X2}", port, value);
                }
                break;
            case Ports.DacAddressWriteIndex:
                value = _dacRegisters.IndexRegisterWriteMode;
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read DAC Write Index: {Value:X2}", port, value);
                }
                break;
            case Ports.DacData:
                value = _dacRegisters.DataRegister;
                if (_loggerService.IsEnabled(LogLevel.Trace)) {
                    _loggerService.LogTrace("[{Port:X4}] Read DAC Data Register: {Value:X2}", port, value);
                }
                break;
            case Ports.DacPelMask:
                value = _dacRegisters.PixelMask;
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read DAC Pel Mask: {Value:X2}", port, value);
                }
                break;
            case Ports.GraphicsControllerAddress:
                value = (byte)_graphicsRegisters.AddressRegister;
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read current Graphics register: {Value:X2} {Register}", port, value, _graphicsRegisters.AddressRegister);
                }
                break;
            case Ports.GraphicsControllerData:
                value = _graphicsRegisters.ReadRegister(_graphicsRegisters.AddressRegister);
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read from Graphics register {Register}: {Value:X2} {Explained}", port, _graphicsRegisters.AddressRegister, value, _graphicsRegisters.AddressRegister.Explain(value));
                }
                break;
            case Ports.SequencerAddress:
                value = (byte)_sequencerRegisters.Address;
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read current _sequencerRegister: {Value:X2} {Register}", port, value, _sequencerRegisters.Address);
                }
                break;
            case Ports.SequencerData:
                value = _sequencerRegisters.ReadRegister(_sequencerRegisters.Address);
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read from Sequencer register {Register}: {Value:X2} {Explained}", port, _sequencerRegisters.Address, value, _sequencerRegisters.Address.Explain(value));
                }
                break;
            case Ports.AttributeAddress:
                value = (byte)_attributeRegisters.AddressRegister;
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read _attributeRegister: {Value:X2} {Register}", port, value, _attributeRegisters.AddressRegister);
                }
                break;
            case Ports.AttributeData:
                value = _attributeRegisters.ReadRegister(_attributeRegisters.AddressRegister);
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read from Attribute register {Register}: {Value:X2}", port, _attributeRegisters.AddressRegister, value);
                }
                break;
            case Ports.CrtControllerAddress or Ports.CrtControllerAddressAlt or Ports.CrtControllerAddressAltMirror1 or Ports.CrtControllerAddressAltMirror2:
                value = (byte)_crtRegisters.AddressRegister;
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read CrtRegisterAddress: {Value:X2} {Register}", port, value, _crtRegisters.AddressRegister);
                }
                break;
            case Ports.CrtControllerData or Ports.CrtControllerDataAlt or Ports.CrtControllerDataAltMirror1 or Ports.CrtControllerDataAltMirror2:
                value = _crtRegisters.ReadRegister(_crtRegisters.AddressRegister);
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read from CRT register {Register}: {Value:X2} {Explained}", port, _crtRegisters.AddressRegister, value, _crtRegisters.AddressRegister.Explain(value));
                }
                break;
            case Ports.InputStatus1Read or Ports.InputStatus1ReadAlt:
                _attributeDataMode = false; // Reset the attribute data mode for port 0x03C0 to "Index"
                value = ReadBeamStatus();
                if (_loggerService.IsEnabled(LogLevel.Trace)) {
                    _loggerService.LogTrace("[{Port:X4}] Read byte from port InputStatus1Read: {Value:X2} {Binary}", port, value, Convert.ToString(value, 2).PadLeft(8, '0'));
                }
                break;
            case Ports.InputStatus0Read:
                value = _generalRegisters.InputStatusRegister0.Value;
                if (_loggerService.IsEnabled(LogLevel.Trace)) {
                    _loggerService.LogTrace("[{Port:X4}] Read from InputStatus0Read: {Value:X2} {@FullValue}", port, value, value);
                }
                break;
            case Ports.MiscOutputRead:
                value = _generalRegisters.MiscellaneousOutput.Value;
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read MiscOutput: {Value:X2} {@Explained}", port, value, value);
                }
                break;
            case Ports.CgaModeControl or Ports.CgaColorSelect:
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Read write-only CGA register", port);
                }
                value = 0xFF;
                break;
            default:
                value = base.ReadByte(port);
                break;
        }

        return value;
    }

    private byte ReadBeamStatus() {
        return _videoState.BeamTiming.ReadStatus(_clock.ElapsedTimeMs);
    }

    /// <inheritdoc />
    public override ushort ReadWord(ushort port) {
        byte value = ReadByte(port);

        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("Returning byte {Byte} for ReadWord() on port {Port}", value, port);
        }

        return value;
    }

    /// <inheritdoc />
    public override uint ReadDWord(ushort port) {
        byte value = ReadByte(port);

        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("Returning byte {Byte} for ReadDWord() on port {Port}", value, port);
        }

        return value;
    }

    /// <inheritdoc />
    public override void WriteByte(ushort port, byte value) {
        WritePort(port, value);
    }

    /// <summary>
    ///     Writes the DAC palette entry <paramref name="index"/> with its three components, as the port
    ///     sequence <c>out 0x3C8, index; out 0x3C9, red; out 0x3C9, green; out 0x3C9, blue</c> does: the
    ///     DAC write index advances past the entry like it does after three data writes.
    /// </summary>
    /// <param name="index">The palette index to start writing at.</param>
    /// <param name="red">The red component (6-bit).</param>
    /// <param name="green">The green component (6-bit).</param>
    /// <param name="blue">The blue component (6-bit).</param>
    [PortSequenceStep(0, (ushort)Ports.DacAddressWriteIndex, PortDirection.Out, nameof(index))]
    [PortSequenceStep(1, (ushort)Ports.DacData, PortDirection.Out, nameof(red))]
    [PortSequenceStep(2, (ushort)Ports.DacData, PortDirection.Out, nameof(green))]
    [PortSequenceStep(3, (ushort)Ports.DacData, PortDirection.Out, nameof(blue))]
    public void SetPaletteEntry(byte index, byte red, byte green, byte blue) {
        WritePort(Ports.DacAddressWriteIndex, index);
        WritePort(Ports.DacData, red);
        WritePort(Ports.DacData, green);
        WritePort(Ports.DacData, blue);
    }

    /// <summary>
    ///     Writes sequencer register <paramref name="index"/> with <paramref name="value"/>, as the
    ///     port pair <c>out 0x3C4, index; out 0x3C5, value</c> does: the sequencer address register
    ///     keeps <paramref name="index"/> selected.
    /// </summary>
    /// <param name="index">The sequencer register index.</param>
    /// <param name="value">The value to write.</param>
    [PortSequenceStep(0, (ushort)Ports.SequencerAddress, PortDirection.Out, nameof(index))]
    [PortSequenceStep(1, (ushort)Ports.SequencerData, PortDirection.Out, nameof(value))]
    public void WriteSequencerRegister(byte index, byte value) {
        WritePort(Ports.SequencerAddress, index);
        WritePort(Ports.SequencerData, value);
    }

    /// <summary>
    ///     Writes graphics controller register <paramref name="index"/> with <paramref name="value"/>,
    ///     as the port pair <c>out 0x3CE, index; out 0x3CF, value</c> does: the graphics controller
    ///     address register keeps <paramref name="index"/> selected.
    /// </summary>
    /// <param name="index">The graphics controller register index.</param>
    /// <param name="value">The value to write.</param>
    [PortSequenceStep(0, (ushort)Ports.GraphicsControllerAddress, PortDirection.Out, nameof(index))]
    [PortSequenceStep(1, (ushort)Ports.GraphicsControllerData, PortDirection.Out, nameof(value))]
    public void WriteGraphicsControllerRegister(byte index, byte value) {
        WritePort(Ports.GraphicsControllerAddress, index);
        WritePort(Ports.GraphicsControllerData, value);
    }

    private void WritePort(ushort port, byte value) {
        _videoState.IsRenderingDirty = true;
        switch (port) {
            case Ports.DacAddressReadIndex:
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Write to DacAddressReadIndex: {Value}", port, value);
                }
                _dacRegisters.IndexRegisterReadMode = value;
                break;

            case Ports.DacAddressWriteIndex:
                if (_loggerService.IsEnabled(LogLevel.Trace)) {
                    _loggerService.LogTrace("[{Port:X4}] Write to DacAddressWriteIndex: {Value}", port, value);
                }
                _dacRegisters.IndexRegisterWriteMode = value;
                break;

            case Ports.DacData:
                if (_loggerService.IsEnabled(LogLevel.Trace)) {
                    _loggerService.LogTrace("[{Port:X4}] Write to DacData: {Value:X2}", port, value);
                }
                _dacRegisters.DataRegister = value;
                if (_dacRegisters.TripletJustCompleted) {
                    _dacRegisters.RebuildAttributeMap(_attributeRegisters);
                }
                break;

            case Ports.DacPelMask:
                if (_loggerService.IsEnabled(LogLevel.Trace)) {
                    _loggerService.LogTrace("[{Port:X4}] Write to DacPelMask: {Value:X2}", port, value);
                }
                _dacRegisters.PixelMask = value;  // setter calls RebuildAllPaletteMap internally
                _dacRegisters.RebuildAttributeMap(_attributeRegisters);
                break;

            case Ports.GraphicsControllerAddress:
                _graphicsRegisters.AddressRegister = (GraphicsControllerRegister)value;
                if (_loggerService.IsEnabled(LogLevel.Trace)) {
                    _loggerService.LogTrace("[{Port:X4}] Write to GraphicsControllerAddress: {Value:X2} {Register}", port, value, _graphicsRegisters.AddressRegister);
                }
                break;

            case Ports.GraphicsControllerData:
                if (_graphicsRegisters.AddressRegister is GraphicsControllerRegister.ReadMapSelect or GraphicsControllerRegister.BitMask or GraphicsControllerRegister.GraphicsMode or GraphicsControllerRegister.EnableSetReset or GraphicsControllerRegister.SetReset) {
                    if (_loggerService.IsEnabled(LogLevel.Trace)) {
                        _loggerService.LogTrace("[{Port:X4}] Write to Graphics register {Register}: {Value:X2} {Explained}", port, _graphicsRegisters.AddressRegister, value, _graphicsRegisters.AddressRegister.Explain(value));
                    }
                } else if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Write to Graphics register {Register}: {Value:X2} {Explained}", port, _graphicsRegisters.AddressRegister, value, _graphicsRegisters.AddressRegister.Explain(value));
                }
                _graphicsRegisters.Write(_graphicsRegisters.AddressRegister, value);
                break;

            case Ports.SequencerAddress:
                _sequencerRegisters.Address = (SequencerRegister)value;
                if (_loggerService.IsEnabled(LogLevel.Trace)) {
                    _loggerService.LogTrace("[{Port:X4}] Write to SequencerAddress: {Value:X2} {Register}", port, value, _sequencerRegisters.Address);
                }
                break;

            case Ports.SequencerData:
                if (_sequencerRegisters.Address == SequencerRegister.PlaneMask) {
                    if (_loggerService.IsEnabled(LogLevel.Trace)) {
                        _loggerService.LogTrace("[{Port:X4}] Write to Sequencer register {Register}: {Value:X2} {Explained}", port, _sequencerRegisters.Address, value, _sequencerRegisters.Address.Explain(value));
                    }
                } else if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Write to Sequencer register {Register}: {Value:X2} {Explained}", port, _sequencerRegisters.Address, value, _sequencerRegisters.Address.Explain(value));
                }
                _sequencerRegisters.WriteRegister(_sequencerRegisters.Address, value);
                if (_sequencerRegisters.Address == SequencerRegister.ClockingMode) {
                    _videoState.BeamTiming.Refresh(_clock.ElapsedTimeMs);
                }
                break;

            case Ports.AttributeAddress:
                if (!_attributeDataMode) {
                    _attributeRegisters.AddressRegister = (AttributeControllerRegister)(value & 0b11111);
                    if (_loggerService.IsEnabled(LogLevel.Trace)) {
                        _loggerService.LogTrace("[{Port:X4}] Write to AttributeAddress: {Value:X2} {Register}", port, value, _attributeRegisters.AddressRegister);
                    }
                } else {
                    if (_loggerService.IsEnabled(LogLevel.Debug)) {
                        _loggerService.LogDebug("[{Port:X4}] Write to Attribute register {Register}: {Value:X2} {Binary}", port, _attributeRegisters.AddressRegister, value, Convert.ToString(value, 2).PadLeft(8, '0'));
                    }
                    _attributeRegisters.WriteRegister(_attributeRegisters.AddressRegister, value);
                    _dacRegisters.RebuildAttributeMap(_attributeRegisters);
                }

                _attributeDataMode = !_attributeDataMode;
                break;

            case Ports.AttributeData:
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Write to Attribute register {Register}: {Value:X2} {Binary}", port, _attributeRegisters.AddressRegister, value, Convert.ToString(value, 2).PadLeft(8, '0'));
                }
                _attributeRegisters.WriteRegister(_attributeRegisters.AddressRegister, value);
                _dacRegisters.RebuildAttributeMap(_attributeRegisters);
                break;

            case Ports.CrtControllerAddress or Ports.CrtControllerAddressAlt or Ports.CrtControllerAddressAltMirror1 or Ports.CrtControllerAddressAltMirror2:
                _crtRegisters.AddressRegister = (CrtControllerRegister)value;
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Write to CrtControllerAddress: {Value:X2} {Register}", port, value, _crtRegisters.AddressRegister);
                }
                break;

            case Ports.CrtControllerData or Ports.CrtControllerDataAlt or Ports.CrtControllerDataAltMirror1 or Ports.CrtControllerDataAltMirror2:
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Write to CRT register {Register}: {Value:X2} {Explained}", port, _crtRegisters.AddressRegister, value, _crtRegisters.AddressRegister.Explain(value));
                }
                if (_crtRegisters.AddressRegister == CrtControllerRegister.StartAddressHigh && value != _crtRegisters.ScreenStartAddressHigh) {
                    _loggerService.LogTrace("Setting Video display to 0x{Value:X4}", (_graphicsRegisters.MiscellaneousGraphicsRegister.BaseAddress + _crtRegisters.ScreenStartAddress) >> 4);
                }
                _crtRegisters.WriteRegister(_crtRegisters.AddressRegister, value);
                _videoState.BeamTiming.Refresh(_clock.ElapsedTimeMs);
                break;
            case Ports.MiscOutputWrite:
                _generalRegisters.MiscellaneousOutput.Value = value;
                _videoState.BeamTiming.Refresh(_clock.ElapsedTimeMs);
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Write to MiscOutputWrite: {Value:X2} {@Explained}", port, value, _generalRegisters.MiscellaneousOutput);
                }
                break;
            case Ports.CgaModeControl:
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Write to CgaModeControl: {Value:X2}", port, value);
                }
                _generalRegisters.CgaModeControl = value;
                UpdateCgaPalette();
                break;
            case Ports.CgaColorSelect:
                if (_loggerService.IsEnabled(LogLevel.Debug)) {
                    _loggerService.LogDebug("[{Port:X4}] Write to CgaColorSelect: {Value:X2}", port, value);
                }
                _generalRegisters.CgaColorSelect = value;
                UpdateCgaPalette();
                break;
            default:
                base.WriteByte(port, value);
                break;
        }
    }

    /// <summary>
    ///     Captures the registers of every VGA register file, the DAC, the selected index of each file and the
    ///     attribute controller's address and data toggle.
    /// </summary>
    /// <returns>The state of the registers.</returns>
    public VgaRegistersState CaptureState() {
        byte[] sequencer = ReadRegisterFile(SequencerRegisterCount,
            i => _sequencerRegisters.ReadRegister((SequencerRegister)i));
        byte[] crtController = ReadRegisterFile(CrtControllerRegisterCount,
            i => _crtRegisters.ReadRegister((CrtControllerRegister)i));
        byte[] graphicsController = ReadRegisterFile(GraphicsControllerRegisterCount,
            i => _graphicsRegisters.ReadRegister((GraphicsControllerRegister)i));
        byte[] attributeController = ReadRegisterFile(AttributeControllerRegisterCount,
            i => _attributeRegisters.ReadRegister((AttributeControllerRegister)i));
        return new VgaRegistersState(
            (byte)_sequencerRegisters.Address, sequencer,
            (byte)_crtRegisters.AddressRegister, crtController,
            (byte)_graphicsRegisters.AddressRegister, graphicsController,
            (byte)_attributeRegisters.AddressRegister, attributeController,
            _attributeDataMode,
            _generalRegisters.MiscellaneousOutput.Value,
            _generalRegisters.InputStatusRegister0.Value,
            _generalRegisters.InputStatusRegister1.Value,
            _generalRegisters.CgaBitsPerPixel,
            _generalRegisters.CgaModeControl,
            _generalRegisters.CgaColorSelect,
            _videoState.SuperVgaRegisters.IsLinear256ColorMode,
            _videoState.SuperVgaRegisters.WindowBank,
            _dacRegisters.CaptureState());
    }

    /// <summary>
    ///     Puts the registers back in a captured state.
    /// </summary>
    /// <remarks>
    ///     The CRT controller registers 0 to 7 are written whatever the write protect bit was before the call.
    ///     The colour maps the renderer reads are rebuilt, the next frame is drawn again, and the beam timing is
    ///     computed again from the restored registers at the clock's current time.
    /// </remarks>
    /// <param name="state">State captured by <see cref="CaptureState" />.</param>
    public void RestoreState(VgaRegistersState state) {
        WriteRegisterFile(state.Sequencer,
            (i, value) => _sequencerRegisters.WriteRegister((SequencerRegister)i, value));
        _sequencerRegisters.Address = (SequencerRegister)state.SequencerAddress;
        // Clears the write protect bit so registers 0 to 7 take their values; the loop then writes the
        // captured bit back with register 11h.
        _crtRegisters.VerticalSyncEndRegister.Value = 0;
        WriteRegisterFile(state.CrtController,
            (i, value) => _crtRegisters.WriteRegister((CrtControllerRegister)i, value));
        _crtRegisters.AddressRegister = (CrtControllerRegister)state.CrtControllerAddress;
        WriteRegisterFile(state.GraphicsController,
            (i, value) => _graphicsRegisters.Write((GraphicsControllerRegister)i, value));
        _graphicsRegisters.AddressRegister = (GraphicsControllerRegister)state.GraphicsControllerAddress;
        WriteRegisterFile(state.AttributeController,
            (i, value) => _attributeRegisters.WriteRegister((AttributeControllerRegister)i, value));
        _attributeRegisters.AddressRegister = (AttributeControllerRegister)state.AttributeControllerAddress;
        _attributeDataMode = state.IsAttributeDataNext;
        _generalRegisters.MiscellaneousOutput.Value = state.MiscellaneousOutput;
        _generalRegisters.InputStatusRegister0.Value = state.InputStatus0;
        _generalRegisters.InputStatusRegister1.Value = state.InputStatus1;
        _generalRegisters.CgaBitsPerPixel = state.CgaBitsPerPixel;
        _generalRegisters.CgaModeControl = state.CgaModeControl;
        _generalRegisters.CgaColorSelect = state.CgaColorSelect;
        _videoState.SuperVgaRegisters.IsLinear256ColorMode = state.IsLinear256ColorMode;
        _videoState.SuperVgaRegisters.WindowBank = state.WindowBank;
        _dacRegisters.RestoreState(state.Dac);
        _dacRegisters.RebuildAttributeMap(_attributeRegisters);
        _videoState.IsRenderingDirty = true;
        _videoState.BeamTiming.Refresh(_clock.ElapsedTimeMs);
    }

    private static byte[] ReadRegisterFile(int count, Func<int, byte> read) {
        byte[] values = new byte[count];
        for (int i = 0; i < count; i++) {
            values[i] = read(i);
        }
        return values;
    }

    private static void WriteRegisterFile(ReadOnlyMemory<byte> values, Action<int, byte> write) {
        ReadOnlySpan<byte> span = values.Span;
        for (int i = 0; i < span.Length; i++) {
            write(i, span[i]);
        }
    }

    private void UpdateCgaPalette() {
        if (_generalRegisters.CgaBitsPerPixel == 0) {
            return;
        }

        byte colorSelect = _generalRegisters.CgaColorSelect;
        byte[] palette = _attributeRegisters.InternalPalette;
        if (_generalRegisters.CgaBitsPerPixel == 1) {
            palette[0] = 0;
            palette[1] = ToVgaAttribute(colorSelect);
        } else {
            palette[0] = ToVgaAttribute(colorSelect);
            int intensity = (colorSelect & 0x10) >> 1;
            bool monochrome = (_generalRegisters.CgaModeControl & 0x04) != 0;
            int paletteSelect = (colorSelect & 0x20) >> 5;
            for (int i = 1; i < 4; i++) {
                int color = i * 2 + paletteSelect;
                if (monochrome) {
                    color = i * 2 + (i & 1);
                }
                palette[i] = ToVgaAttribute((byte)(color | intensity));
            }
        }
        _attributeRegisters.OverscanColor = palette[0];
        _dacRegisters.RebuildAttributeMap(_attributeRegisters);
    }

    private static byte ToVgaAttribute(byte color) {
        return (byte)((color & 0x07) | ((color & 0x08) << 1));
    }

    /// <summary>
    ///     Special shortcut for VGA controller to select a register and write a value in a single call.
    /// </summary>
    public override void WriteWord(ushort port, ushort value) {
        WriteByte(port, (byte)(value & 0xFF));
        WriteByte((ushort)(port + 1), (byte)(value >> 8));
    }
}
