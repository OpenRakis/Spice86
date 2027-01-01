using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;


using System.Collections.Immutable;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;
using Spice86.Core.Emulator.Devices.Input.Mouse;
using Spice86.Core.Emulator.Devices.Video;
using Spice86.Core.Emulator.InterruptHandlers.Common.Callback;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.InterruptHandlers.Common.MemoryWriter;
using Spice86.Core.Emulator.InterruptHandlers.VGA;
using Spice86.Core.Emulator.InterruptHandlers.VGA.Records;
using Spice86.Core.Emulator.Memory.Indexable;
using Spice86.Core.Emulator.ReverseEngineer;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.Mouse;
using Spice86.Shared.Interfaces;

/// <summary>
///     Driver for the mouse.
/// </summary>
public class MouseDriver : IMouseDriver {
    // The single store of the driver state: buffer layout, press and release counters, callback and screen height.
    private readonly MouseDriverState _driverState;

    private const int VirtualScreenWidth = 640;
    private readonly IGuiMouseEvents? _gui;
    private readonly ILogger _logger;
    private readonly IMouseDevice _mouseDevice;
    private readonly State _state;
    private readonly SharedMouseData _sharedMouseData;
    private readonly RecordedRunFacts _recordedRunFacts;

    private readonly IVgaFunctionality _vgaFunctions;
    private readonly InMemoryAddressSwitcher _userHandlerAddressSwitcher;

    // One entry per driver pass in progress, innermost last: whether that pass called the user routine.
    // The user routine runs with interrupts enabled, so IRQ 12 can re-enter the driver stub while it runs.
    private readonly Stack<bool> _passCalledUserRoutine = new();

    private MouseRegisters? _savedRegisters;
    private bool _userHandlerIsBeingCalled;

    /// <summary>
    ///     Create a new instance of the mouse driver.
    /// </summary>
    /// <param name="state">CPU registers. Used to save/restore registers</param>
    /// <param name="sharedMouseData">Shared properties with the UI for display.</param>
    /// <param name="memory">Memory instance to look into the interrupt vector table</param>
    /// <param name="mouseDevice">The mouse device / hardware</param>
    /// <param name="vgaFunctions">Access to the current resolution</param>
    /// <param name="loggerService">The service used to log messages, such as runtime warnings.</param>
    /// <param name="callTargetRegistry">Registry notified with <c>(call site, target)</c> when
    /// the switchable user-routine call's pointer is written, for CFG speculative linking.</param>
    /// <param name="recordedRunFacts">Records that a user subroutine with a non-zero address was registered.</param>
    /// <param name="gui">Optional GUI mouse events interface for UI integration.</param>
    /// <param name="liveStateSegment">
    ///     The segment of the emulated memory block that holds the live driver state, allocated through the
    ///     emulated DOS memory manager.
    /// </param>
    public MouseDriver(State state, SharedMouseData sharedMouseData,
        IIndexable memory, IMouseDevice mouseDevice,
        IVgaFunctionality vgaFunctions, ILogger loggerService,
        ICallTargetRegistry callTargetRegistry,
        RecordedRunFacts recordedRunFacts,
        ushort liveStateSegment,
        IGuiMouseEvents? gui = null) {
        _driverState = new MouseDriverState(memory, liveStateSegment);
        _state = state;
        _sharedMouseData = sharedMouseData;
        _recordedRunFacts = recordedRunFacts;
        _logger = loggerService;
        _mouseDevice = mouseDevice;
        _gui = gui;
        if (_gui is not null) {
            _gui.MouseButtonUp += OnMouseButtonReleased;
            _gui.MouseButtonDown += OnMouseButtonPressed;
        }
        _vgaFunctions = vgaFunctions;

        _vgaFunctions.VideoModeChanged += OnVideoModeChanged;
        _userHandlerAddressSwitcher = new InMemoryAddressSwitcher(memory, callTargetRegistry);
        Reset();
    }

    private void OnMouseButtonReleased(object? sender, MouseButtonEventArgs e) {
        CountButtonEvent(e.Button, isPress: false);
    }

    private void OnMouseButtonPressed(object? sender, MouseButtonEventArgs e) {
        CountButtonEvent(e.Button, isPress: true);
    }

    private void CountButtonEvent(MouseButton button, bool isPress) {
        MouseButtonCountersState counters = isPress ? _driverState.ButtonPresses : _driverState.ButtonReleases;
        MouseButtonCounterState entry = CounterOf(counters, button);
        MouseButtonCounterState updated = entry with {
            Count = (ushort)(entry.Count + 1),
            LastX = (ushort)_mouseDevice.MouseXRelative,
            LastY = (ushort)_mouseDevice.MouseYRelative
        };
        counters = WithCounter(counters, button, updated);
        if (isPress) {
            _driverState.ButtonPresses = counters;
        } else {
            _driverState.ButtonReleases = counters;
        }
    }

    /// <inheritdoc />
    public int CurrentMinX { get => _sharedMouseData.CurrentMinX; set => _sharedMouseData.CurrentMinX = value; }

    /// <inheritdoc />
    public int CurrentMaxX { get => _sharedMouseData.CurrentMaxX; set => _sharedMouseData.CurrentMaxX = value; }

    /// <inheritdoc />
    public int CurrentMaxY { get => _sharedMouseData.CurrentMaxY; set => _sharedMouseData.CurrentMaxY = value; }

    /// <inheritdoc />
    public int CurrentMinY { get => _sharedMouseData.CurrentMinY; set => _sharedMouseData.CurrentMinY = value; }

    /// <inheritdoc />
    [InterruptService(Memory = ServiceMemoryEffect.ReadWrite)]
    public void BeforeUserHandlerExecution() {
        bool callUserRoutine = CanCallUserRoutine();
        _passCalledUserRoutine.Push(callUserRoutine);
        if (callUserRoutine) {
            PrepareUserRoutineCall();
            EnsureUserRoutineWillBeCalledNextInstruction();
        } else {
            EnsureUserRoutineWillBeNotCalledNextInstruction();
        }
    }

    private bool CanCallUserRoutine() {
        if ((_mouseDevice.LastTrigger & _driverState.UserCallback.TriggerMask) == 0) {
            // No new matching events
            return false;
        }
        if (_driverState.UserCallback.Segment == 0 && _driverState.UserCallback.Offset == 0) {
            // User callback disabled
            return false;
        }

        return !_userHandlerIsBeingCalled;
        // Call already in progress
    }

    private void PrepareUserRoutineCall() {
        _userHandlerIsBeingCalled = true;
        // Re-enable interrupts to allow for higher prio ints to occur (sound)
        _state.InterruptFlag = true;
        // Save registers so that we can restore them later when user routine is done
        SaveRegisters();
        // User handler is going to be called. Save registers, set them to their new values
        SetRegistersToMouseState();
    }

    private void EnsureUserRoutineWillBeCalledNextInstruction() {
        // Address is written to the call instruction that is supposed to be just after this code runs.
        _userHandlerAddressSwitcher.SetAddress(_driverState.UserCallback.Segment, _driverState.UserCallback.Offset);
        if (_logger.IsEnabled(LogLevel.Trace)) {
            _logger.LogTrace("{ClassName} {MethodName}: calling {Segment:X4}:{Offset:X4} with AX={AX:X4}, BX={BX:X4}, CX={CX:X4}, DX={DX:X4}, SI={SI:X4}, DI={DI:X4}",
                nameof(MouseDriver), nameof(BeforeUserHandlerExecution), _driverState.UserCallback.Segment, _driverState.UserCallback.Offset, _state.AX, _state.BX, _state.CX, _state.DX, _state.SI, _state.DI);
        }
    }

    private void EnsureUserRoutineWillBeNotCalledNextInstruction() {
        // User routine needs to be disabled because it is called unconditionally in interrupt handler ASM. Disabling means calling an empty function.
        _userHandlerAddressSwitcher.SetAddressToDefault();
    }

    /// <summary>
    /// The switchable user-routine call: its emitted call site and the target the pointer holds
    /// now, or null before the driver stub is installed.
    /// </summary>
    public SwitchableCall? CurrentCall => _userHandlerAddressSwitcher.CurrentCall;

    /// <inheritdoc />
    public MouseUserCallback GetRegisteredCallback() {
        return _driverState.UserCallback;
    }

    /// <inheritdoc />
    public void RegisterCallback(MouseUserCallback callbackInfo) {
        _driverState.UserCallback = callbackInfo;
        if (!(callbackInfo.Segment == 0 && callbackInfo.Offset == 0)) {
            _recordedRunFacts.RecordMouseUserSubroutine();
        }
    }

    /// <inheritdoc />
    public void ShowMouseCursor() {
        if (_driverState.CursorHiddenCounter != 0) {
            _driverState.CursorHiddenCounter++;
        }
        if (_driverState.CursorHiddenCounter == 0) {
            _gui?.ShowMouseCursor();
        }
    }

    /// <inheritdoc />
    public void HideMouseCursor() {
        if (_driverState.CursorHiddenCounter == 0) {
            _gui?.HideMouseCursor();
        }
        _driverState.CursorHiddenCounter--;
    }

    /// <inheritdoc />
    public void SetCursorPosition(int x, int y) {
        int mouseAreaWidth = CurrentMaxX - CurrentMinX;
        int mouseAreaHeight = CurrentMaxY - CurrentMinY;

        int clampedX = Math.Clamp(x, CurrentMinX, CurrentMaxX);
        int clampedY = Math.Clamp(y, CurrentMinY, CurrentMaxY);

        if (mouseAreaWidth <= 0) {
            _mouseDevice.MouseXRelative = 0.0;
        } else {
            _mouseDevice.MouseXRelative = (double)(clampedX - CurrentMinX) / mouseAreaWidth;
        }

        if (mouseAreaHeight <= 0) {
            _mouseDevice.MouseYRelative = 0.0;
        } else {
            _mouseDevice.MouseYRelative = (double)(clampedY - CurrentMinY) / mouseAreaHeight;
        }

        // This does not do anything in Avalonia, but it could in a different UI.
        if (_gui != null) {
            _gui.MouseX = clampedX;
            _gui.MouseY = clampedY;
        }
    }

    /// <inheritdoc />
    public int ButtonCount => _mouseDevice.ButtonCount;

    /// <inheritdoc />
    public MouseType MouseType => _mouseDevice.MouseType;

    /// <inheritdoc />
    public MouseStatusRecord CurrentMouseStatus {
        get {
            return _sharedMouseData.CurrentMouseStatus;
        }
    }

    /// <inheritdoc />
    public double GetLastReleasedX(MouseButton button) {
        return CounterOf(_driverState.ButtonReleases, button).LastX;
    }

    /// <inheritdoc />
    public double GetLastReleasedY(MouseButton button) {
        return CounterOf(_driverState.ButtonReleases, button).LastY;
    }

    /// <inheritdoc />
    public int GetButtonsReleaseCount(MouseButton button) {
        return ReadAndResetCount(button, isPress: false);
    }

    /// <inheritdoc />
    public int GetButtonPressCount(MouseButton button) {
        return ReadAndResetCount(button, isPress: true);
    }

    private int ReadAndResetCount(MouseButton button, bool isPress) {
        MouseButtonCountersState counters = isPress ? _driverState.ButtonPresses : _driverState.ButtonReleases;
        MouseButtonCounterState entry = CounterOf(counters, button);
        counters = WithCounter(counters, button, entry with { Count = 0 });
        if (isPress) {
            _driverState.ButtonPresses = counters;
        } else {
            _driverState.ButtonReleases = counters;
        }

        return entry.Count;
    }

    private static MouseButtonCounterState CounterOf(MouseButtonCountersState counters, MouseButton button) {
        return button switch {
            MouseButton.Left => counters.Left,
            MouseButton.Right => counters.Right,
            MouseButton.Middle => counters.Middle,
            _ => default
        };
    }

    private static MouseButtonCountersState WithCounter(MouseButtonCountersState counters, MouseButton button,
        MouseButtonCounterState counter) {
        return button switch {
            MouseButton.Left => counters with { Left = counter },
            MouseButton.Right => counters with { Right = counter },
            MouseButton.Middle => counters with { Middle = counter },
            _ => counters
        };
    }

    /// <inheritdoc />
    public double GetLastPressedX(MouseButton button) {
        return CounterOf(_driverState.ButtonPresses, button).LastX;
    }

    /// <inheritdoc />
    public double GetLastPressedY(MouseButton button) {
        return CounterOf(_driverState.ButtonPresses, button).LastY;
    }

    /// <inheritdoc />
    public int HorizontalMickeysPerPixel {
        get => _mouseDevice.HorizontalMickeysPerPixel;
        set => _mouseDevice.HorizontalMickeysPerPixel = value;
    }

    /// <inheritdoc />
    public int VerticalMickeysPerPixel {
        get => _mouseDevice.VerticalMickeysPerPixel;
        set => _mouseDevice.VerticalMickeysPerPixel = value;
    }

    /// <inheritdoc />
    public int DoubleSpeedThreshold {
        get => _mouseDevice.DoubleSpeedThreshold;
        set => _mouseDevice.DoubleSpeedThreshold = value;
    }

    /// <inheritdoc />
    [InterruptService]
    public void AfterUserHandlerExecution() {
        // A pass that did not call the user routine saved nothing. When it is nested inside the pass that
        // did, the saved registers and the in-progress flag belong to that outer pass and must stay intact.
        if (!_passCalledUserRoutine.TryPop(out bool calledUserRoutine) || !calledUserRoutine) {
            return;
        }
        RestoreRegisters();
        _userHandlerIsBeingCalled = false;
    }

    /// <inheritdoc />
    public short GetDeltaXMickeys() {
        double deltaXPixels = _mouseDevice.DeltaX * VirtualScreenWidth;
        double deltaXMickeys = _mouseDevice.HorizontalMickeysPerPixel * deltaXPixels;
        return (short)deltaXMickeys;
    }

    /// <inheritdoc />
    public short GetDeltaYMickeys() {
        double deltaYPixels = _mouseDevice.DeltaY * _driverState.ScreenHeight;
        double deltaYMickeys = _mouseDevice.VerticalMickeysPerPixel * deltaYPixels;
        return (short)deltaYMickeys;
    }

    /// <inheritdoc />
    public void ResetDeltaMickeys() {
        _mouseDevice.ResetDeltas();
    }

    /// <inheritdoc />
    public void Reset() {
        _driverState.ScreenHeight = (ushort)_vgaFunctions.GetCurrentMode().Height;
        _driverState.CursorHiddenCounter = -1;
        _gui?.HideMouseCursor();
        CurrentMinX = 0;
        CurrentMinY = 0;
        CurrentMaxX = VirtualScreenWidth - 1;
        CurrentMaxY = _driverState.ScreenHeight - 1;
        SetCursorPosition(VirtualScreenWidth / 2, _driverState.ScreenHeight / 2);
        HorizontalMickeysPerPixel = 8;
        VerticalMickeysPerPixel = 16;
        DoubleSpeedThreshold = 64;

        _driverState.ButtonPresses = default;
        _driverState.ButtonReleases = default;
    }

    private void OnVideoModeChanged(object? sender, VideoModeChangedEventArgs e) {
        Reset();
    }

    private void SetRegistersToMouseState() {
        // Set mouse info
        MouseStatusRecord status = CurrentMouseStatus;
        _state.AX = (ushort)_mouseDevice.LastTrigger;
        _state.BX = (ushort)status.ButtonFlags;
        _state.CX = (ushort)status.X;
        _state.DX = (ushort)status.Y;
        _state.SI = (ushort)GetDeltaXMickeys();
        _state.DI = (ushort)GetDeltaYMickeys();
    }

    private void SaveRegisters() {
        _savedRegisters = new MouseRegisters(_state.ES, _state.DS, _state.DI,
        _state.SI, _state.BP, _state.SP, _state.BX, _state.DX,
        _state.CX, _state.AX);
    }

    private void RestoreRegisters() {
        if (_savedRegisters is not { } savedRegisters) {
            return;
        }
        _state.ES = savedRegisters.Es;
        _state.DS = savedRegisters.Ds;
        _state.DI = savedRegisters.Di;
        _state.SI = savedRegisters.Si;
        _state.BP = savedRegisters.Bp;
        _state.SP = savedRegisters.Sp;
        _state.BX = savedRegisters.Bx;
        _state.DX = savedRegisters.Dx;
        _state.CX = savedRegisters.Cx;
        _state.AX = savedRegisters.Ax;
        // Make sure we cant restore them twice.
        // This could happen when a program disables the mouse via event mask. In this case, save would not be called and we would create a mess by restoring old values unrelated to the call.
        _savedRegisters = null;
    }

    /// <summary>
    ///     Captures the state of the mouse driver.
    /// </summary>
    /// <returns>The state of the driver.</returns>
    public MouseDriverState CaptureState() {
        MouseDriverState snapshot = new();
        snapshot.CopyBufferFrom(_driverState);
        snapshot.MinX = (ushort)CurrentMinX;
        snapshot.MaxX = (ushort)CurrentMaxX;
        snapshot.MinY = (ushort)CurrentMinY;
        snapshot.MaxY = (ushort)CurrentMaxY;
        // ToArray lists a stack from the top, which is the innermost pass.
        bool[] passesInProgress = _passCalledUserRoutine.ToArray();
        Array.Reverse(passesInProgress);
        snapshot.SavedRegisters = _savedRegisters;
        snapshot.IsUserRoutineRunning = _userHandlerIsBeingCalled;
        snapshot.PassesInProgress = ImmutableArray.Create(passesInProgress);
        return snapshot;
    }

    /// <summary>
    ///     Puts the mouse driver back in a captured state.
    /// </summary>
    /// <remarks>
    ///     When the cursor visibility differs from the one before the call, the GUI is told to show or hide the
    ///     cursor. Reversed range endpoints are exchanged to keep the range ordered, and a non-zero restored
    ///     callback is recorded as a registered user subroutine.
    /// </remarks>
    /// <param name="state">State captured by <see cref="CaptureState" />.</param>
    public void RestoreState(MouseDriverState state) {
        bool wasCursorShown = _driverState.CursorHiddenCounter == 0;
        _driverState.CopyBufferFrom(state);
        RegisterCallback(state.UserCallback);
        CurrentMinX = Math.Min(state.MinX, state.MaxX);
        CurrentMaxX = Math.Max(state.MinX, state.MaxX);
        CurrentMinY = Math.Min(state.MinY, state.MaxY);
        CurrentMaxY = Math.Max(state.MinY, state.MaxY);
        _userHandlerIsBeingCalled = state.IsUserRoutineRunning;
        _savedRegisters = state.SavedRegisters;
        _passCalledUserRoutine.Clear();
        foreach (bool calledUserRoutine in state.PassesInProgress) {
            _passCalledUserRoutine.Push(calledUserRoutine);
        }

        bool isCursorShown = _driverState.CursorHiddenCounter == 0;
        if (isCursorShown && !wasCursorShown) {
            _gui?.ShowMouseCursor();
        } else if (!isCursorShown && wasCursorShown) {
            _gui?.HideMouseCursor();
        }
    }

    /// <inheritdoc />
    public SegmentedAddress WriteAssemblyInRam(MemoryAsmWriter memoryAsmWriter) {
        // Mouse driver implementation:
        //  - Create a FAR ret which is the default user handler (called when program does not provide anything else)
        //  - Create a callback (0xFE) that will call the BeforeUserHandlerExecution method
        //  - Create a memory-indirect Far call CS:[disp16] reading a switchable pointer
        //  - Create a callback (0xFF) that does the cleanup with AfterUserHandlerExecution
        //  - Create a FAR ret
        //  - Create the 4-byte far pointer the call reads, after the FAR ret so it is never executed

        // Write ASM
        // Default user handler: nothing, just a far ret.
        _userHandlerAddressSwitcher.DefaultAddress = memoryAsmWriter.CurrentAddress;
        memoryAsmWriter.WriteFarRet();

        SegmentedAddress driverAddress = memoryAsmWriter.CurrentAddress;
        memoryAsmWriter.RegisterAndWriteCallback(CallbackNumbers.MouseBeforeUserHandler, BeforeUserHandlerExecution);
        // Far call through the switchable pointer, can be changed via _inMemoryAddressSwitcher
        memoryAsmWriter.WriteCsIndirectFarCallToSwitcherDefaultAddress(_userHandlerAddressSwitcher);
        memoryAsmWriter.RegisterAndWriteCallback(CallbackNumbers.MouseAfterUserHandler, AfterUserHandlerExecution);
        // Far ret to return to caller
        memoryAsmWriter.WriteFarRet();
        // The far pointer the call reads; sits after the FAR ret, outside any instruction path
        memoryAsmWriter.WriteSwitcherPointer(_userHandlerAddressSwitcher);
        return driverAddress;
    }
}
