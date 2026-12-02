using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.Devices.Input.Keyboard;


using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.DeviceScheduler;
using Spice86.Shared.Emulator.Keyboard;

using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

/// <summary>
/// Emulates a PS/2 keyboard device, handling key events, scancode translation, and communication with a keyboard
/// controller.
/// </summary>
[DebuggerDisplay("PS2Keyboard Set={_codeSet} Scanning={_isScanning} Buf={_keyboardFrameBuffer.Count}/{BufferSizeInScancodes} Overflowed={_bufferOverflowed} Repeat={_repeat.Key} WaitMs={_repeat.WaitMs}")]
public partial class PS2Keyboard {
    private readonly Intel8042Controller _controller;
    private readonly ILogger _loggerService;
    private readonly KeyboardScancodeConverter _scancodeConverter = new();
    private readonly DeviceScheduler _scheduler;
    private readonly IKeyboardInputEvents? _gui;
    private readonly EventHandler _typematicTickHandler;
    private readonly EventHandler _ledsAllOnExpireHandler;

    /// <summary>
    /// Internal keyboard scancode buffer
    /// </summary>
    private const int BufferSizeInScancodes = 8;
    // Buffer of keyboard frames to be sent to the controller. Holds the frames until controler is ready to receive them.
    private readonly Queue<List<byte>> _keyboardFrameBuffer = new(BufferSizeInScancodes);
    private bool _bufferOverflowed = false;
    private RepeatData _repeat = new() { Key = PcKeyboardKey.None, WaitMs = 0, PauseMs = 500, RateMs = 33 };
    private readonly Dictionary<byte, Set3CodeInfoEntry> _set3CodeInfo = new();

    /// <summary>
    /// Keys the device currently believes are held down. A host key-up can be lost (window lost focus,
    /// input dropped while paused, frame-buffer overflow) and the guest only ever clears a modifier on its
    /// BREAK scancode, so this set is the bookkeeping that lets the device reconcile and release what it
    /// still thinks is down.
    /// </summary>
    private readonly HashSet<PcKeyboardKey> _pressedKeys = new();

    /// <summary>
    /// State of keyboard LEDs, as requested via keyboard controller
    /// </summary>
    private byte _ledState = 0;
    /// <summary>
    /// If true, all LEDs are on due to keyboard reset (managed by separate PIC event handler)
    /// </summary>
    private bool _ledsAllOn = false;
    /// <summary>
    /// If false, keyboard does not push keycodes to the controller
    /// </summary>
    private bool _isScanning = true;

    /// <summary>
    /// The current CodeSet in use.
    /// </summary>
    private byte _codeSet = 1;

    /// <summary>
    /// Command currently being executed, waiting for parameter
    /// </summary>
    private KeyboardCommand _currentCommand = KeyboardCommand.None;

    /// <summary>
    /// Initializes a new instance of the <see cref="PS2Keyboard"/> class.
    /// </summary>
    /// <param name="controller">The keyboard controller.</param>
    /// <param name="scheduler">The event scheduler.</param>
    /// <param name="loggerService">The logger service implementation.</param>
    /// <param name="gui">Optional GUI interface for keyboard events.</param>
    public PS2Keyboard(Intel8042Controller controller,
        DeviceScheduler scheduler, ILogger loggerService,
        IKeyboardInputEvents? gui = null) {
        _controller = controller;
        _loggerService = loggerService;
        _scheduler = scheduler;

        // Initialize handler references
        _typematicTickHandler = TypematicTickHandler;
        _ledsAllOnExpireHandler = LedsAllOnExpireHandler;

        // Schedule first 1ms periodic service (typematic + LED timeout)
        _scheduler.AddEvent(_typematicTickHandler, 0.001);

        KeyboardReset(isStartup: true);
        SetCodeSet(1);

        _gui = gui;
        if (_gui is not null) {
            _gui.KeyDown += OnKeyEvent;
            _gui.KeyUp += OnKeyEvent;
            _gui.AllKeysReleased += OnAllKeysReleased;
        }
    }

    private void OnAllKeysReleased(object? sender, EventArgs e) => ReleaseAllKeys();

    private void WarnResend() {
        if (_loggerService.IsEnabled(LogLevel.Warning)) {
            _loggerService.LogWarning("KEYBOARD: Resend command not implemented");
        }
    }

    private void WarnUnknownCommand(KeyboardCommand command) {
        if (_loggerService.IsEnabled(LogLevel.Warning)) {
            _loggerService.LogWarning("KEYBOARD: Unknown command 0x{Command:X2}", (byte)command);
        }
    }

    private void WarnUnknownScancodeSet() {
        if (_loggerService.IsEnabled(LogLevel.Warning)) {
            _loggerService.LogWarning("KEYBOARD: Guest requested unknown scancode set");
        }
    }

    /// <summary>
    /// Attempts to transfer the next buffered keyboard frame to the controller if one is available and the controller
    /// is ready.
    /// </summary>
    /// <remarks>If the buffer is empty or the controller is not ready to receive a keyboard frame, this
    /// method performs no action.</remarks>
    private void TransferNextBufferedFrameIfReady() {
        if (_keyboardFrameBuffer.Count == 0 || !_controller.IsReadyForKbdFrame) {
            return;
        }

        _controller.AddKeyboardFrame(_keyboardFrameBuffer.Dequeue());
    }

    private void EnqueueScanCodeFrame(List<byte>? scanCode) {
        // Ignore unsupported keys, drop everything if buffer overflowed
        if (scanCode is null or { Count: 0 } || _bufferOverflowed) {
            return;
        }

        // If buffer got overflowed, drop everything until
        // the controllers queue gets free for the keyboard
        if (_keyboardFrameBuffer.Count == BufferSizeInScancodes) {
            _keyboardFrameBuffer.Clear();
            _bufferOverflowed = true;
            // A discarded key-up would otherwise latch that key (and its modifier bits) in the guest forever.
            // Reconcile the held-key set so no key is believed to be down any more.
            _pressedKeys.Clear();
            _repeat.Key = PcKeyboardKey.None;
            _repeat.WaitMs = 0;
            return;
        }

        // We can safely add a scancode to the buffer
        _keyboardFrameBuffer.Enqueue([.. scanCode]);

        // If possible, transfer the scancode to keyboard controller
        TransferNextBufferedFrameIfReady();
    }

    private void TypematicTickHandler(uint _) {
        if (_repeat.WaitMs > 0) {
            _repeat.WaitMs--;
        }

        if (_repeat.Key == PcKeyboardKey.None) {
            return;
        }

        // Check if buffers are free
        if (_keyboardFrameBuffer.Count > 0 || !_controller.IsReadyForKbdFrame) {
            _repeat.WaitMs = 1;
            return;
        }

        // Simulate key press
        EnqueueKeyEvent(_repeat.Key, isPressed: true);
    }

    private void LedsAllOnExpireHandler(uint _) {
        _ledsAllOn = false;
        MaybeNotifyLedState();
    }

    private void TypematicUpdate(PcKeyboardKey keyType, bool isPressed) {
        if (keyType is PcKeyboardKey.Pause or PcKeyboardKey.PrintScreen) {
            // Key is excluded from being repeated
        } else if (isPressed) {
            _repeat.WaitMs = _repeat.Key == keyType ? _repeat.RateMs : _repeat.PauseMs;
            _repeat.Key = keyType;
        } else if (_repeat.Key == keyType) {
            // Currently repeated key being released
            _repeat.Key = PcKeyboardKey.None;
            _repeat.WaitMs = 0;
        }
    }

    private void TypematicUpdateSet3(PcKeyboardKey keyType, List<byte>? scanCode, bool isPressed) {
        // Ignore keys not supported in set 3
        if (scanCode is null or { Count: 0 }) {
            return;
        }

        // Ignore keys for which typematic behavior was disabled
        byte code = scanCode[^1]; // last byte
        if (!GetSet3CodeInfo(code).IsEnabledTypematic) {
            return;
        }

        // For all the other keys, follow usual behavior
        TypematicUpdate(keyType, isPressed);
    }

    private void MaybeNotifyLedState() {
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("KEYBOARD: LED state: {LedState:X2}", LedState);
        }
    }

    private void ClearBuffer() {
        _keyboardFrameBuffer.Clear();
        _bufferOverflowed = false;

        _repeat.Key = PcKeyboardKey.None;
        _repeat.WaitMs = 0;
    }

    private bool SetCodeSet(byte requestedSet) {
        if (requestedSet is < 1 or > 3) {
            WarnUnknownScancodeSet();
            return false;
        }

        byte oldSet = _codeSet;
        _codeSet = requestedSet;

        if (_codeSet != oldSet && _loggerService.IsEnabled(LogLevel.Information)) {
            _loggerService.LogInformation("KEYBOARD: Using scancode set #{CodeSet}", _codeSet);
        }

        ClearBuffer();
        return true;
    }

    private void SetTypeRate(byte value) {
        int[] pauseTableInMs = { 250, 500, 750, 1000 };
        int[] keyRateInMs = {
             33,  37,  42,  46,  50,  54,  58,  63,
             67,  75,  83,  92, 100, 109, 118, 125,
            133, 149, 167, 182, 200, 217, 233, 250,
            270, 303, 333, 370, 400, 435, 476, 500
        };

        int pauseIdx = (value & 0b0110_0000) >> 5;
        int rateIdx = (value & 0b0001_1111);

        _repeat.PauseMs = pauseTableInMs[pauseIdx];
        _repeat.RateMs = keyRateInMs[rateIdx];
    }

    private void SetDefaults() {
        _repeat.Key = PcKeyboardKey.None;
        _repeat.PauseMs = 500;
        _repeat.RateMs = 33;
        _repeat.WaitMs = 0;

        foreach (Set3CodeInfoEntry entry in _set3CodeInfo.Values) {
            entry.IsEnabledMake = true;
            entry.IsEnabledBreak = true;
            entry.IsEnabledTypematic = true;
        }

        SetCodeSet(1);
    }

    private void KeyboardReset(bool isStartup = false) {
        SetDefaults();
        ClearBuffer();

        _isScanning = true;

        // Flash all the LEDs
        _scheduler.RemoveEvents(_ledsAllOnExpireHandler);
        _ledState = 0;
        _ledsAllOn = !isStartup;
        if (_ledsAllOn) {
            const double ExpireTimeMs = 666.0;
            _scheduler.AddEvent(_ledsAllOnExpireHandler, ExpireTimeMs);
        }
        MaybeNotifyLedState();
    }

    private void ExecuteCommand(KeyboardCommand command) {
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("KEYBOARD: Command 0x{Command:X2}", (byte)command);
        }

        switch (command) {
            //
            // Commands requiring a parameter
            //
            case KeyboardCommand.SetLeds:          // 0xed
            case KeyboardCommand.SetTypeRate:      // 0xf3
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                _currentCommand = command;
                break;
            case KeyboardCommand.CodeSet:          // 0xf0
            case KeyboardCommand.Set3KeyTypematic: // 0xfb
            case KeyboardCommand.Set3KeyMakeBreak: // 0xfc
            case KeyboardCommand.Set3KeyMakeOnly:  // 0xfd
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                ClearBuffer();
                _currentCommand = command;
                break;
            //
            // No-parameter commands
            //
            case KeyboardCommand.Echo: // 0xee
                // Diagnostic echo, responds without acknowledge
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Echo);
                break;
            case KeyboardCommand.Identify: // 0xf2
                // Returns keyboard ID
                // - 0xab, 0x83: typical for multifunction PS/2 keyboards
                // - 0xab, 0x84: many short, space saver keyboards
                // - 0xab, 0x86: many 122-key keyboards
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.IdentifyPrefix);
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.IdentifyMf2);
                break;
            case KeyboardCommand.ClearEnable: // 0xf4
                // Clear internal buffer, enable scanning
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                ClearBuffer();
                _isScanning = true;
                break;
            case KeyboardCommand.DefaultDisable: // 0xf5
                // Restore defaults, disable scanning
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                ClearBuffer();
                SetDefaults();
                _isScanning = false;
                break;
            case KeyboardCommand.ResetEnable: // 0xf6
                // Restore defaults, enable scanning
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                ClearBuffer();
                SetDefaults();
                _isScanning = true;
                break;
            case KeyboardCommand.Set3AllTypematic: // 0xf7
                // Set scanning type for all the keys,
                // relevant for scancode set 3 only
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                ClearBuffer();
                foreach (Set3CodeInfoEntry entry in _set3CodeInfo.Values) {
                    entry.IsEnabledTypematic = true;
                    entry.IsEnabledMake = false;
                    entry.IsEnabledBreak = false;
                }
                break;
            case KeyboardCommand.Set3AllMakeBreak: // 0xf8
                // Set scanning type for all the keys,
                // relevant for scancode set 3 only
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                ClearBuffer();
                foreach (Set3CodeInfoEntry entry in _set3CodeInfo.Values) {
                    entry.IsEnabledTypematic = false;
                    entry.IsEnabledMake = true;
                    entry.IsEnabledBreak = true;
                }
                break;
            case KeyboardCommand.Set3AllMakeOnly: // 0xf9
                // Set scanning type for all the keys,
                // relevant for scancode set 3 only
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                ClearBuffer();
                foreach (Set3CodeInfoEntry entry in _set3CodeInfo.Values) {
                    entry.IsEnabledTypematic = false;
                    entry.IsEnabledMake = true;
                    entry.IsEnabledBreak = false;
                }
                break;
            case KeyboardCommand.Set3AllTypeMakeBreak: // 0xfa
                // Set scanning type for all the keys,
                // relevant for scancode set 3 only
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                ClearBuffer();
                foreach (Set3CodeInfoEntry entry in _set3CodeInfo.Values) {
                    entry.IsEnabledTypematic = true;
                    entry.IsEnabledMake = true;
                    entry.IsEnabledBreak = true;
                }
                break;
            case KeyboardCommand.Resend: // 0xfe
                // Resend byte, should normally be used on transmission
                // errors - not implemented, as the emulation can
                // also send whole multi-byte scancode at once
                WarnResend();
                // We have to respond, or else the 'In Extremis' game intro
                // (sends 0xfe and 0xaa commands) hangs with a black screen
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                break;
            case KeyboardCommand.Reset: // 0xff
                // Full keyboard reset and self test
                // 0xaa: passed; 0xfc/0xfd: failed
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                KeyboardReset();
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.BatOk);
                break;
            //
            // Unknown commands
            //
            default:
                WarnUnknownCommand(command);
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Resend);
                break;
        }
    }

    private void ExecuteCommand(KeyboardCommand command, byte param) {
        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("KEYBOARD: Command 0x{Command:X2}, parameter 0x{Param:X2}", (byte)command, param);
        }

        switch (command) {
            case KeyboardCommand.SetLeds: // 0xed
                // Set keyboard LEDs according to bitfield
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                _ledState = param;
                MaybeNotifyLedState();
                break;
            case KeyboardCommand.CodeSet: // 0xf0
                // Query or change the scancode set
                if (param != 0) {
                    // Change scancode set
                    if (SetCodeSet(param)) {
                        _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                    } else {
                        _currentCommand = command;
                        _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Resend);
                    }
                } else {
                    // Query current scancode set
                    _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                    _controller.AddKeyboardByte(_codeSet);
                }
                break;
            case KeyboardCommand.SetTypeRate: // 0xf3
                // Sets typematic rate/delay
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                SetTypeRate(param);
                break;
            case KeyboardCommand.Set3KeyTypematic: // 0xfb
                // Set scanning type for the given key,
                // relevant for scancode set 3 only
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                ClearBuffer();
                GetSet3CodeInfo(param).IsEnabledTypematic = true;
                GetSet3CodeInfo(param).IsEnabledMake = false;
                GetSet3CodeInfo(param).IsEnabledBreak = false;
                break;
            case KeyboardCommand.Set3KeyMakeBreak: // 0xfc
                // Set scanning type for the given key,
                // relevant for scancode set 3 only
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                ClearBuffer();
                GetSet3CodeInfo(param).IsEnabledTypematic = false;
                GetSet3CodeInfo(param).IsEnabledMake = true;
                GetSet3CodeInfo(param).IsEnabledBreak = true;
                break;
            case KeyboardCommand.Set3KeyMakeOnly: // 0xfd
                // Set scanning type for the given key,
                // relevant for scancode set 3 only
                _controller.AddKeyboardByte((byte)WellKnownKeyboardResponses.Ack);
                ClearBuffer();
                GetSet3CodeInfo(param).IsEnabledTypematic = false;
                GetSet3CodeInfo(param).IsEnabledMake = true;
                GetSet3CodeInfo(param).IsEnabledBreak = false;
                break;
            default:
                // If we are here, than either this function
                // was wrongly called or it is incomplete
                break;
        }
    }

    private Set3CodeInfoEntry GetSet3CodeInfo(byte scancode) {
        if (!_set3CodeInfo.TryGetValue(scancode, out Set3CodeInfoEntry? entry)) {
            entry = new Set3CodeInfoEntry();
            _set3CodeInfo[scancode] = entry;
        }
        return entry;
    }

    /// <summary>
    /// Handles keyboard key events from the UI.
    /// </summary>
    /// <param name="sender">The sender of the event.</param>
    /// <param name="e">The keyboard event arguments.</param>
    public void OnKeyEvent(object? sender, KeyboardEventArgs e) {
        PcKeyboardKey keyType = _scancodeConverter.ConvertToKbdKey(e.Key);
        EnqueueKeyEvent(keyType, e.IsPressed);
    }

    /// <summary>
    /// Handles writes to the keyboard port from the controller.
    /// </summary>
    /// <param name="value">The value written to the port.</param>
    public void PortWrite(byte value) {
        // Highest bit set usually means a command
        bool isCommand = (value & 0x80) != 0 &&
            _currentCommand != KeyboardCommand.Set3KeyTypematic &&
            _currentCommand != KeyboardCommand.Set3KeyMakeBreak &&
            _currentCommand != KeyboardCommand.Set3KeyMakeOnly;

        if (isCommand) {
            // Terminate previous command
            _currentCommand = KeyboardCommand.None;
        }

        KeyboardCommand command = _currentCommand;
        if (command != KeyboardCommand.None) {
            // Continue execution of previous command
            _currentCommand = KeyboardCommand.None;
            ExecuteCommand(command, value);
        } else if (isCommand) {
            ExecuteCommand((KeyboardCommand)value);
        }
    }

    /// <summary>
    /// Called when the controller is ready to accept keyboard frames.
    /// </summary>
    internal void NotifyReadyForFrame() {
        // Since INT9H (IRQ1 hardware handler) dequeued some items,
        // clear the buffer overflow flag, do not ignore keys any more
        _bufferOverflowed = false;
        TransferNextBufferedFrameIfReady();
    }

    /// <summary>
    /// Releases every key the device still believes is down, emitting a proper BREAK frame for each one,
    /// and stops any in-flight typematic repeat.
    /// </summary>
    /// <remarks>
    /// Call this when the host's key state can no longer be trusted: the window lost activation, the
    /// emulator was paused, or the keyboard frame buffer overflowed and discarded a key-up. The guest only
    /// clears a modifier on its BREAK scancode, so a lost key-up otherwise latches it forever (e.g. Alt
    /// left in <c>KB_FLAG</c>), silently changing how every other key is translated. This method is safe to
    /// call on the emulator thread only; marshal cross-thread calls onto the emulator thread first.
    /// </remarks>
    public void ReleaseAllKeys() {
        if (_pressedKeys.Count == 0) {
            _repeat.Key = PcKeyboardKey.None;
            _repeat.WaitMs = 0;
            return;
        }

        // Emit a BREAK frame for each held key in a deterministic order so the guest sees a stable sequence.
        List<PcKeyboardKey> heldKeys = _pressedKeys.OrderBy(key => key).ToList();
        foreach (PcKeyboardKey key in heldKeys) {
            EnqueueScanCodeFrame(GetReleaseScanCode(key));
        }

        _pressedKeys.Clear();
        _repeat.Key = PcKeyboardKey.None;
        _repeat.WaitMs = 0;
    }

    private List<byte> GetReleaseScanCode(PcKeyboardKey keyType) {
        return _codeSet switch {
            1 => _scancodeConverter.GetScanCode1(keyType, isPressed: false),
            2 => _scancodeConverter.GetScanCode2(keyType, isPressed: false),
            3 => _scancodeConverter.GetScanCode3(keyType, isPressed: false),
            _ => _scancodeConverter.GetScanCode1(keyType, isPressed: false),
        };
    }

    /// <summary>
    /// Adds a key event to be processed by the keyboard.
    /// </summary>
    /// <param name="keyType">The key type.</param>
    /// <param name="isPressed">Whether the key is pressed or released.</param>
    public void EnqueueKeyEvent(PcKeyboardKey keyType, bool isPressed) {
        if (!_isScanning) {
            return;
        }

        if (keyType is PcKeyboardKey.None or PcKeyboardKey.Pause or PcKeyboardKey.PrintScreen) {
            // Keys that are not tracked as held: Pause has no BREAK frame, PrintScreen is a momentary
            // key-chord, and None is an unsupported key. Keeping them out of the held-key set means a
            // later release-all does not try to emit a BREAK scancode that does not exist.
        } else if (isPressed) {
            _pressedKeys.Add(keyType);
        } else {
            _pressedKeys.Remove(keyType);
        }

        List<byte> scanCode = new();

        switch (_codeSet) {
            case 1:
                scanCode = _scancodeConverter.GetScanCode1(keyType, isPressed);
                TypematicUpdate(keyType, isPressed);
                break;
            case 2:
                scanCode = _scancodeConverter.GetScanCode2(keyType, isPressed);
                TypematicUpdate(keyType, isPressed);
                break;
            case 3:
                scanCode = _scancodeConverter.GetScanCode3(keyType, isPressed);
                TypematicUpdateSet3(keyType, scanCode, isPressed);
                break;
            default:
                break;
        }

        EnqueueScanCodeFrame(scanCode);
    }

    /// <summary>
    /// Gets the current LED state.
    /// </summary>
    /// <returns>The LED state byte.</returns>
    public byte LedState =>
        // We support only 3 leds
        (byte)((_ledsAllOn ? 0xff : _ledState) & 0b0000_0111);
}

