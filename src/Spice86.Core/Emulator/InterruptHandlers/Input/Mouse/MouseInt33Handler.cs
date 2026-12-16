using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;


using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.Input.Mouse;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.Memory;
using Spice86.Shared.Emulator.Mouse;
using Spice86.Shared.Interfaces;

/// <summary>
///     Interface between the mouse and the emulator.<br />
///     Re-implements int33.<br />
/// </summary>
public class MouseInt33Handler : InterruptHandler {
    private readonly IMouseDriver _mouseDriver;
    private readonly IMouseDevice _mouseDevice;
    private readonly MouseDriverStateStorage _driverStateStorage;

    /// <summary>Returns the pointer position in CX/DX and the button status in BX.
    /// </summary>
    public (ushort x, ushort y, ushort buttonMask) GetMousePositionAndStatus() {
        MouseStatusRecord status = _mouseDriver.CurrentMouseStatus;
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 03 {MethodName}: {MouseStatus}",
                nameof(MouseInt33Handler), VectorNumber, nameof(GetMousePositionAndStatus), status);
        }
        return ((ushort)status.X, (ushort)status.Y, (ushort)status.ButtonFlags);
    }

    /// <summary>
    ///     Create a new instance of the mouse interrupt handler.
    /// </summary>
    /// <param name="memory">The memory bus.</param>
    /// <param name="functionHandlerProvider">Provides current call flow handler to peek call stack.</param>
    /// <param name="stack">The CPU stack.</param>
    /// <param name="state">The CPU state.</param>
    /// <param name="serviceCallEvents">The service call events the handler reports its service calls to.</param>
    /// <param name="loggerService">The logger</param>
    /// <param name="mouseDriver">The mouse driver to handle the actual functionality.</param>
    /// <param name="mouseDevice">The mouse device holding pointer and motion state.</param>
    public MouseInt33Handler(IMemory memory,
        IFunctionHandlerProvider functionHandlerProvider, Stack stack, State state, ServiceCallEvents serviceCallEvents,
        ILogger loggerService, IMouseDriver mouseDriver, IMouseDevice mouseDevice)
        : base(memory, functionHandlerProvider, stack, state, serviceCallEvents, loggerService, ServiceSelector.Ax) {
        _mouseDriver = mouseDriver;
        _mouseDevice = mouseDevice;
        _driverStateStorage = new(state, memory);
    }

    /// <inheritdoc />
    public override byte VectorNumber => 0x33;

    /// <inheritdoc />
    public override void Run() {
        //some games issue mouse commands that can be safely ignored
        //Examples include Lands of Lore (0x53c1), and Knights of Xentar (0xa1)
        switch (State.AX) {
            case 0xa1: // ??? (ignore - game issues this once, and then boots!)
                LoggerService.LogWarning("MOUSE INT33: 0xA1 command ignored!");
                return;
            case 0x70:
                // Mouse Systems - installation check
                LoggerService.LogWarning("MOUSE INT33: 0x70 command ignored!");
                return;
            case 0x72:
                // Mouse Systems 7.01+ - unknown functionality
                // Genius Mouse 9.06+  - unknown functionality
                LoggerService.LogWarning("MOUSE INT33: 0x72 command ignored!");
                return;
            case 0x73:
                // Mouse Systems 7.01+ - get button assignments
                // VBADOS driver       - get driver info
                LoggerService.LogWarning("MOUSE INT33: 0x73 command ignored!");
                return;
            case 0x5301:
                // Logitech CyberMan - get 3D position, orientation, and button status
                LoggerService.LogWarning("MOUSE INT33: 0x5301 command ignored!");
                return;
            case 0x5330:
                // Logitech CyberMan - generate tactile feedback
                LoggerService.LogWarning("MOUSE INT33: 0x5330 command ignored!");
                return;
            case 0x53c0:
                // Logitech CyberMan - exchange event handlers
                LoggerService.LogWarning("MOUSE INT33: 0x53c0 command ignored!");
                return;
            case 0x53c1:
                // Logitech CyberMan - get static device data and driver support status
                LoggerService.LogWarning("MOUSE INT33: 0x53c1 command ignored!");
                return;
            case 0x53c2:
                // Logitech CyberMan - get dynamic device data
                LoggerService.LogWarning("MOUSE INT33: 0x53c2 command ignored!");
                return;
        }
        byte operation = State.AL;
        Run(operation);
    }

    /// <summary>
    /// Returns: <br/>
    ///     BX    Button status: <br/>
    ///         bit 0 = left button down   (BX &amp; 1) == 1 <br/>
    ///         bit 1 = right button down  (BX &amp; 2) == 2 <br/>
    ///         bit 2 = center button down (BX &amp; 4) == 4 <br/>
    ///     CX    X coordinate (horizontal)    divide by 8 for text column <br/>
    ///     DX    Y coordinate (vertical)      divide by 8 for text line <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This returns the current position of the mouse pointer, and the current status of the mouse buttons. <br/> <br/>
    ///
    ///     Rather than constantly polling this function, many programmers prefer to install a mouse event handler via <br/>
    ///     INT 33H 000cH or INT 33H 0018H and maintain global variables for instant access to mouse information.
    ///
    /// Notes: All X,Y coordinates are virtual coordinates and when working with text mode, <br/>
    ///        you must divide each value by 8 to get a character column,row. <br/>
    /// </summary>
    [InterruptService(0x03, Name = nameof(GetMousePositionAndStatus), Reads = CpuValues.Ax, Writes = CpuValues.Bx | CpuValues.Cx | CpuValues.Dx)]
    public void WriteMousePositionAndStatus() {
        (State.CX, State.DX, State.BX) = GetMousePositionAndStatus();
    }

    /// <summary>Returns the release counter of button <paramref name="buttonQuery"/> in BX,
    /// the button flags in AX and the last release position in CX/DX.</summary>
    public (ushort buttonMask, ushort count, ushort x, ushort y) QueryButtonReleasedCounter(ushort buttonQuery) {
        if (!TryGetMouseButtonIndex(buttonQuery, out MouseButton button)) {
            return (0, 0, 0, 0);
        }
        MouseStatusRecord status = _mouseDriver.CurrentMouseStatus;
        return ((ushort)status.ButtonFlags,
            (ushort)_mouseDriver.GetButtonsReleaseCount(button),
            (ushort)_mouseDriver.GetLastReleasedX(button),
            (ushort)_mouseDriver.GetLastReleasedY(button));
    }

    /// <summary>Resets the mouse driver; returns the installed flag in AX and the button
    /// count in BX.</summary>
    public (ushort installed, ushort buttonCount) MouseInstalledFlag() {
        ushort buttonCount = (ushort)_mouseDriver.ButtonCount;
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 00 {MethodName}: driver installed, {ButtonCount} buttons",
                nameof(MouseInt33Handler), VectorNumber, nameof(MouseInstalledFlag), buttonCount);
        }
        _mouseDriver.Reset();
        return (0xFFFF, buttonCount); // installed
    }

    /// <summary>
    ///     Returns: AX    Mouse installed status: 0x0000 = not installed 0xFFFF = installed <br/>
    ///     BX    number of mouse buttons <br/>
    ///     ────────────────────────────────────────────────────────────────── <br/>
    ///     Info: Resets the mouse.  Use this function to determine if mouse support is present.  It performs a hardware and <br/>
    ///     software reset (see INT 33H 0021H for a way to performs just a software reset). <br/>
    ///     For text-mode applications, this function does the following: <br/>
    ///     • Moves the mouse pointer to the center of the screen <br/>
    ///     • Hides the pointer (use INT 33H 0001H to display it). <br/>
    ///     • Clears any "exclusion area" set via INT 33H 0010H. TODO: not implemented <br/>
    ///     • Sets the pointer mask to the default: inverse-attribute of character at pointer (use INT 33H 000aH to change the <br/>
    ///     appearance of the pointer). TODO: not implemented <br/>
    ///     • Sets the range to the height and width of the entire screen <br/>
    ///     (use INT 33H 0007H, and INT 33H 0008H or INT 33H 0010H to limit the mouse pointer display area). <br/>
    ///     • Sets up for pointer drawing on video pg 0 (see INT 33H 001dH). TODO: not implemented <br/>
    ///     • Enables LightPen emulation (see INT 33H 000dH). TODO: not implemented <br/>
    ///     • Sets pointer speed ratio to horizontal: 8 to 8; vertical 8 to 16 and sets the maximum doubling threshold to 64
    ///     mickeys (see INT 33H 001aH).
    /// </summary>
    [InterruptService(0x00, Name = nameof(MouseInstalledFlag), Reads = CpuValues.Ax, Writes = CpuValues.Ax | CpuValues.Bx, Memory = ServiceMemoryEffect.ReadWrite)]
    public void WriteMouseInstalledFlag() {
        (State.AX, State.BX) = MouseInstalledFlag();
    }

    /// <summary>
    /// Returns: none <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This unhides the mouse pointer.  It actually increments an  internal counter used by the mouse support to <br/>
    /// determine when to show the pointer. <br/> <br/>
    ///
    ///         That counter starts as -1 (after an INT 33H 0000H or 0021H reset).  This call increments it to 0. <br/> <br/>
    ///
    /// Whenever the counter is 0, the mouse pointer is displayed and tracked on-screen.  When the counter is 0, subsequent <br/>
    /// Show Pointer calls are ignored.  Calls to INT 33H 0002H (hide pointer) decrement the counter. <br/> <br/>
    ///
    ///         This logic relieves programs of the burden of global tracking of the hidden/displayed state.  A subroutine <br/>
    ///         may always use INT 33H 0001H at the beginning and INT 33H 0002H at the end, without affecting the <br/>
    ///         shown/hidden state of the calling routine. <br/> <br/>
    ///
    ///         This function also resets the "exclusion area" set via INT 33H 0010H. TODO: not implemented
    /// </summary>
    [InterruptService(0x01, Name = nameof(ShowMouseCursor), Reads = CpuValues.Ax)]
    public void ShowMouseCursor() {
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 01 {MethodName}",
                nameof(MouseInt33Handler), VectorNumber, nameof(ShowMouseCursor));
        }
        _mouseDriver.ShowMouseCursor();
    }

    /// <summary>
    /// Returns: none <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This removes the mouse pointer from the screen (if it is currently visible).  It actually decrements an <br/>
    ///     internal pointer- display cursor.  If that counter is 0 before the call, the mouse pointer is removed from the <br/>
    ///     screen. <br/> <br/>
    ///
    ///     Use this function before performing any direct writes to the video display (if doing so will overwrite the mouse
    ///     pointer) and call INT 33H 0001H (show ptr) after writing to the screen.
    /// </summary>
    [InterruptService(0x02, Name = nameof(HideMouseCursor), Reads = CpuValues.Ax)]
    public void HideMouseCursor() {
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 02 {MethodName}",
                nameof(MouseInt33Handler), VectorNumber, nameof(HideMouseCursor));
        }
        _mouseDriver.HideMouseCursor();
    }

    /// <summary>
    /// Expects: BX Button to query (0=left, 1=right, 2=center) <br/>
    /// Returns: <br/>
    ///     AX    Button status: <br/>
    ///         bit 0 = left button down   (BX &amp; 1) == 1 <br/>
    ///         bit 1 = right button down  (BX &amp; 2) == 2 <br/>
    ///         bit 2 = center button down (BX &amp; 4) == 4 <br/>
    ///     BX    Count of times that button was released since last call <br/>
    ///     CX    X coordinate (horizontal)    divide by 8 for text column <br/>
    ///     DX    Y coordinate (vertical)      divide by 8 for text line <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This obtains <br/>
    /// * The current button status. <br/>
    /// * The number of times the specified button (in BX) has been released since the last call to this function.. <br/>
    /// * The X,Y coordinates of the pointer at the time of the most recent release of that button. <br/><br/>
    ///
    /// Notes: All X,Y coordinates are virtual coordinates and when working with text mode, <br/>
    ///        you must divide each value by 8 to get a character column,row. <br/>
    /// </summary>
    [InterruptService(0x6, Reads = CpuValues.Ax | CpuValues.Bx, Writes = CpuValues.Ax | CpuValues.Bx | CpuValues.Cx | CpuValues.Dx)]
    public void QueryButtonReleasedCounter() {
        (State.AX, State.BX, State.CX, State.DX) = QueryButtonReleasedCounter(State.BX);
    }

    private static bool TryGetMouseButtonIndex(ushort bx, out MouseButton button) {
        button = bx switch {
            0 => MouseButton.Left,
            1 => MouseButton.Right,
            2 => MouseButton.Middle,
            _ => MouseButton.None
        };
        return button != MouseButton.None;
    }

    /// <summary>Returns the press counter of button <paramref name="buttonQuery"/> in BX,
    /// the button flags in AX and the last press position in CX/DX.</summary>
    public (ushort buttonMask, ushort count, ushort x, ushort y) QueryButtonPressedCounter(ushort buttonQuery) {
        if (!TryGetMouseButtonIndex(buttonQuery, out MouseButton button)) {
            return (0, 0, 0, 0);
        }

        MouseStatusRecord status = _mouseDriver.CurrentMouseStatus;
        return ((ushort)status.ButtonFlags,
            (ushort)_mouseDriver.GetButtonPressCount(button),
            (ushort)_mouseDriver.GetLastPressedX(button),
            (ushort)_mouseDriver.GetLastPressedY(button));
    }

    /// <summary>
    /// Expects: BX Button to query (0=left, 1=right, 2=center) <br/>
    /// Returns: <br/>
    ///     AX    Button status: <br/>
    ///         bit 0 = left button down   (BX &amp; 1) == 1 <br/>
    ///         bit 1 = right button down  (BX &amp; 2) == 2 <br/>
    ///         bit 2 = center button down (BX &amp; 4) == 4 <br/>
    ///     BX    Count of times that button was pressed since last call <br/>
    ///     CX    X coordinate (horizontal)    divide by 8 for text column <br/>
    ///     DX    Y coordinate (vertical)      divide by 8 for text line <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This obtains <br/>
    /// * The current button status. <br/>
    /// * The number of times the specified button (in BX) has been pressed since the last call to this function.. <br/>
    /// * The X,Y coordinates of the pointer at the time of the most recent press of that button. <br/><br/>
    ///
    ///     You might use this to check for double-clicks, or periodically to
    ///     check for the press of a particular button(e.g., if the right-button means to cancel). <br/><br/>
    ///
    /// Notes: All X,Y coordinates are virtual coordinates and when working with text mode, <br/>
    ///        you must divide each value by 8 to get a character column,row. <br/>
    /// </summary>
    [InterruptService(0x0005, Reads = CpuValues.Ax | CpuValues.Bx, Writes = CpuValues.Ax | CpuValues.Bx | CpuValues.Cx | CpuValues.Dx)]
    private void QueryButtonPressedCounter() {
        (State.AX, State.BX, State.CX, State.DX) = QueryButtonPressedCounter(State.BX);
    }

    /// <summary>Sets the driver's internal pointer coordinates.</summary>
    public void SetMouseCursorPosition(ushort x, ushort y) {
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 04 {MethodName}: x = {MouseX}, y = {MouseY}",
                nameof(MouseInt33Handler), VectorNumber, nameof(SetMouseCursorPosition), x, y);
        }
        _mouseDriver.SetCursorPosition(x, y);
    }

    /// <summary>
    ///     CX    X coordinate (horizontal)    multiply text column by 8 <br/>
    ///     DX    Y coordinate (vertical)      multiply text line by 8 <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This sets the driver's internal pointer coordinates. <br/> <br/>
    ///
    ///     The pointer moves there, even if it is currently hidden (see INT 33H 0002H) or if X,Y is in the exclusion
    ///     area (see INT 33H 0010H). <br/> <br/>
    ///
    ///     If X,Y is outside the range set by INT 33H 0007H and INT 33H 0008H, <br/>
    ///     then the pointer is "pinned" within the range rectangle (it will be set to the nearest valid limit).
    ///
    ///     It is rare to need to move the pointer; the best policy is to let the user do the driving. <br/> <br/>
    ///
    /// Notes: All X,Y coordinates are virtual coordinates and when working with text mode, you must divide each value by 8
    ///     to get a character column,row.
    /// </summary>
    [InterruptService(0x04, Reads = CpuValues.Ax | CpuValues.Cx | CpuValues.Dx)]
    public void SetMouseCursorPosition() {
        SetMouseCursorPosition(State.CX, State.DX);
    }

    /// <summary>Sets the horizontal pointer range; reversed endpoints are exchanged.
    /// </summary>
    public void SetMouseHorizontalMinMaxPosition(ushort minX, ushort maxX) {
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 07 {MethodName}: min = {Min}, max = {Max}",
                nameof(MouseInt33Handler), VectorNumber, nameof(SetMouseHorizontalMinMaxPosition), minX, maxX);
        }
        _mouseDriver.CurrentMinX = Math.Min(minX, maxX);
        _mouseDriver.CurrentMaxX = Math.Max(minX, maxX);
    }

    /// <summary>
    ///     CX    minimum X coordinate (horizontal pixel position) <br/>
    ///     DX    maximum X coordinate (horizontal pixel position) <br/>
    /// Returns: none <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This sets a horizontal range out of which the mouse pointer will not be able to move.  Attempts by the user <br/>
    ///     (or the program via INT 33H 0004H) to move to the left of CX or the right of DX will cause the pointer to <br/>
    ///     remain at the minimum or maximum value in the range. <br/> <br/>
    ///
    ///     Use INT 33H 0008H to limit motion on the vertical axis. <br/> <br/>
    ///     Reversed endpoints are exchanged to keep the range ordered. <br/> <br/>
    ///
    /// Notes: All X,Y coordinates are virtual coordinates and when working with text mode, you must divide each value by
    ///     8 to get a character column,row.
    /// </summary>
    [InterruptService(0x07, Reads = CpuValues.Ax | CpuValues.Cx | CpuValues.Dx)]
    public void SetMouseHorizontalMinMaxPosition() {
        SetMouseHorizontalMinMaxPosition(State.CX, State.DX);
    }

    /// <summary>Sets the vertical pointer range; reversed endpoints are exchanged.
    /// </summary>
    public void SetMouseVerticalMinMaxPosition(ushort minY, ushort maxY) {
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 08 {MethodName}: min Y = {MinY}, max Y = {MaxY}",
                nameof(MouseInt33Handler), VectorNumber, nameof(SetMouseVerticalMinMaxPosition), minY, maxY);
        }
        _mouseDriver.CurrentMinY = Math.Min(minY, maxY);
        _mouseDriver.CurrentMaxY = Math.Max(minY, maxY);
    }

    /// <summary>
    ///     CX    minimum Y coordinate (vertical pixel position) <br/>
    ///     DX    maximum Y coordinate (vertical pixel position) <br/>
    /// Returns: none <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This sets a vertical range out of which the mouse pointer will  not be able to move.  Attempts by the user <br/>
    ///     (or the program via INT 33H 0004H) to move above CX or below DX will cause the pointer to remain at the <br/>
    ///     minimum or maximum value in the range. <br/> <br/>
    ///
    ///     Use INT 33H 0007H to limit motion on the horizontal axis. <br/> <br/>
    ///     Reversed endpoints are exchanged to keep the range ordered. <br/> <br/>
    ///
    /// Notes: All X,Y coordinates are virtual coordinates and when working with text mode, you must divide each value by
    ///     8 to get a character column,row.
    /// </summary>
    [InterruptService(0x08, Reads = CpuValues.Ax | CpuValues.Cx | CpuValues.Dx)]
    public void SetMouseVerticalMinMaxPosition() {
        SetMouseVerticalMinMaxPosition(State.CX, State.DX);
    }

    /// <summary>Installs the event subroutine at
    /// <paramref name="segment"/>:<paramref name="offset"/> for
    /// <paramref name="eventMask"/>.</summary>
    public void SetMouseUserDefinedSubroutine(ushort segment, ushort offset, MouseEventMask eventMask) {
        MouseUserCallback callbackInfo = new(eventMask, segment, offset);
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 0C {MethodName}: {@CallbackInfo}",
                nameof(MouseInt33Handler), VectorNumber, nameof(SetMouseUserDefinedSubroutine), callbackInfo);
        }
        _mouseDriver.RegisterCallback(callbackInfo);
    }

    /// <summary>
    ///     CX    event mask (events which you want sent to your handler) <br/>
    ///         bit 0 = mouse movement           (CX | 01H) <br/>
    ///         bit 1 = left button pressed      (CX | 02H) <br/>
    ///         bit 2 = left button released     (CX | 04H) <br/>
    ///         bit 3 = right button pressed     (CX | 08H) <br/>
    ///         bit 4 = right button released    (CX | 10H) <br/>
    ///         bit 5 = center button pressed    (CX | 20H) <br/>
    ///         bit 6 = center button released   (CX | 40H) <br/>
    ///         All events:      CX = 007fH <br/>
    ///         Disable handler: CX = 0000H <br/>
    ///         ES:DX address of your event handler code <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Returns: none <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This installs a custom mouse event handler.  Specify which events you want to monitor via bit-codes in CX, <br/>
    ///     and pass the address of your handler in ES:DX.  When any of the specified events occur, the code at ES:DX will <br/>
    ///     get control via a far CALL. <br/> <br/>
    ///
    ///     On entry to your handler: <br/>
    ///         AX contains a bit mask identifying which event has occurred (it is encoded in the same format as described
    ///             for CX, above). <br/> <br/>
    ///
    ///         BX contains the mouse button status: <br/>
    ///             bit 0 = left button    (BX &amp; 1) == 1 <br/>
    ///             bit 1 = right button   (BX &amp; 2) == 2 <br/>
    ///             bit 2 = center button  (BX &amp; 4) == 4 <br/> <br/>
    ///
    ///         CX horizontal position (in text mode, divide by 8 for character column) <br/>
    ///         DX vertical position (in text mode, divide by 8 for character line) <br/> <br/>
    ///
    ///         SI distance of last horizontal motion (mickeys: &lt;0=left; >0=right) <br/>
    ///         DI distance of last vertical motion (mickeys: &lt;0=upward, >0=down) <br/> <br/>
    ///
    ///         DS mouse driver data segment <br/>
    ///             You will need to set up DS to access your own variables. <br/>
    ///             You need not save/restore CPU registers, since, the driver does this for you. <br/> <br/>
    ///
    ///     Exit your custom handler via a FAR RETurn (not an IRET). <br/>
    ///
    ///     To enable or disable selected events for your handler, use this function again, passing a modified mask in CX. <br/>
    ///     To disable all events for the handler, call this function again passing a value of 0000H in CX. <br/> <br/>
    ///
    /// Warning: You must disable your custom event handler (call with CX=0) before exiting to DOS.  For TSRs, you must <br/>
    ///     enable each time you pop up and disable each time you pop down.
    ///
    /// Notes: You may prefer to use the more-flexible INT 33H 0014H (exchange handlers) or INT 33H 0018H (install
    ///     mouse+key handler).
    /// </summary>
    [InterruptService(0x0C, Reads = CpuValues.Ax | CpuValues.Cx | CpuValues.Dx | CpuValues.Es, Memory = ServiceMemoryEffect.Write)]
    public void SetMouseUserDefinedSubroutine() {
        SetMouseUserDefinedSubroutine(State.ES, State.DX, (MouseEventMask)State.CX);
    }

    /// <summary>Sets the mickey-to-pixel ratio; zero ratios are ignored.</summary>
    public void SetMouseMickeyPixelRatio(ushort horizontal, ushort vertical) {
        if (horizontal == 0 || vertical == 0) {
            return;
        }

        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 0F {MethodName}: horizontal = {XRatio} mickeys per 8 pixels, vertical = {YRatio} mickeys per 8 pixels",
                nameof(MouseInt33Handler), VectorNumber, nameof(SetMouseMickeyPixelRatio), horizontal, vertical);
        }

        _mouseDriver.HorizontalMickeysPerPixel = (ushort)(horizontal >> 3);
        _mouseDriver.VerticalMickeysPerPixel = (ushort)(vertical >> 3);
    }

    /// <summary>
    ///     CX    desired horizontal mickeys per 8 pixels <br/>
    ///     DX    desired vertical mickeys per 8 pixels <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Returns: none <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This sets the base speed at which the pointer moves around the screen, compared to the distance actually
    ///     moved by the mouse. <br/> <br/>
    ///
    ///     The mickey-to-pixel ratio is used to convert distance values, such as INT 33H 000bH and values obtained in SI
    ///     and DI by custom event handlers (see INT 33H 000cH), to pixels or character cells. <br/> <br/>
    ///
    ///     The pointer may actually move much farther/faster than the base speed specified in this call.  When the mouse
    ///     is moved quickly, the mouse support automatically doubles the ratio (moving the pointer exponentially more
    ///     quickly).  See INT 33H 0013H. <br/> <br/>
    ///
    ///     1 mickey = 1/200th of an inch = 0.005 inch. <br/> <br/>
    ///
    ///     Note that the values for CX and DX are in character cells (8-pixel units).  The default settings are CX=8 and
    ///     DX=16.  This means that the pointer moves twice as fast horizontally as it does vertically.  It also means that
    ///     a slow, steady 1-inch mouse motion moves the pointer by 25 characters horizontally or 12 vertical lines. The
    ///     calculation goes as follows: <br/> <br/>
    ///
    ///         desiredCharsPerInch = 200 / CX <br/>
    ///         ...so... <br/>
    ///         CX = 200 / desiredCharsPerInch  (thus, CX=8 moves 25 chars) <br/> <br/>
    ///
    ///         For graphics mode (i.e., pixel measurements) use: <br/> <br/>
    ///
    ///         CX = 25 / desiredPixelsPerInch   (thus, CX=8 moves 200 pixels)
    /// </summary>
    [InterruptService(0x0F, Reads = CpuValues.Ax | CpuValues.Cx | CpuValues.Dx)]
    public void SetMouseMickeyPixelRatio() {
        SetMouseMickeyPixelRatio(State.CX, State.DX);
    }

    /// <summary>Sets the double-speed threshold in mickeys per second.</summary>
    public void SetMouseDoubleSpeedThreshold(ushort threshold) {
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 13 {MethodName}: doubleSpeedThreshold = {Threshold} mickeys per second",
                nameof(MouseInt33Handler), VectorNumber, nameof(SetMouseDoubleSpeedThreshold), threshold);
        }
        _mouseDriver.DoubleSpeedThreshold = threshold;
    }

    /// <summary>
    ///    DX    desired double-speed threshold (mickeys per second)
    /// </summary>
    [InterruptService(0x13, Reads = CpuValues.Ax | CpuValues.Dx)]
    public void SetMouseDoubleSpeedThreshold() {
        SetMouseDoubleSpeedThreshold(State.DX);
    }

    [InterruptService(0x15, Reads = CpuValues.Ax, Writes = CpuValues.Bx)]
    private void GetDriverStateBufferSize() {
        State.BX = MouseDriverStateStorage.Size;
    }

    [InterruptService(0x16, Reads = CpuValues.Ax | CpuValues.Es | CpuValues.Dx, Memory = ServiceMemoryEffect.Write)]
    private void SaveDriverState() {
        MouseDriverState state = _mouseDriver.CaptureState();
        MouseDeviceState mouse = _mouseDevice.CaptureState();
        _driverStateStorage.ButtonPresses = state.ButtonPresses;
        _driverStateStorage.ButtonReleases = state.ButtonReleases;
        _driverStateStorage.CursorHiddenCounter = state.CursorHiddenCounter;
        _driverStateStorage.UserCallback = state.UserCallback;
        _driverStateStorage.ScreenHeight = (ushort)state.ScreenHeight;
        _driverStateStorage.MinX = (ushort)state.MinX;
        _driverStateStorage.MaxX = (ushort)state.MaxX;
        _driverStateStorage.MinY = (ushort)state.MinY;
        _driverStateStorage.MaxY = (ushort)state.MaxY;
        _driverStateStorage.MouseXRelative = (ushort)mouse.MouseXRelative;
        _driverStateStorage.MouseYRelative = (ushort)mouse.MouseYRelative;
        _driverStateStorage.PreviousMouseXRelative = (ushort)mouse.PreviousMouseXRelative;
        _driverStateStorage.PreviousMouseYRelative = (ushort)mouse.PreviousMouseYRelative;
        _driverStateStorage.DeltaX = (short)mouse.DeltaX;
        _driverStateStorage.DeltaY = (short)mouse.DeltaY;
        _driverStateStorage.DoubleSpeedThreshold = (ushort)mouse.DoubleSpeedThreshold;
        _driverStateStorage.HorizontalMickeysPerPixel = (ushort)mouse.HorizontalMickeysPerPixel;
        _driverStateStorage.VerticalMickeysPerPixel = (ushort)mouse.VerticalMickeysPerPixel;
    }

    [InterruptService(0x17, Reads = CpuValues.Ax | CpuValues.Es | CpuValues.Dx, Memory = ServiceMemoryEffect.Read)]
    private void RestoreDriverState() {
        MouseDriverState current = _mouseDriver.CaptureState();
        _mouseDriver.RestoreState(current with {
            ButtonPresses = _driverStateStorage.ButtonPresses,
            ButtonReleases = _driverStateStorage.ButtonReleases,
            CursorHiddenCounter = _driverStateStorage.CursorHiddenCounter,
            UserCallback = _driverStateStorage.UserCallback,
            ScreenHeight = _driverStateStorage.ScreenHeight,
            MinX = _driverStateStorage.MinX,
            MaxX = _driverStateStorage.MaxX,
            MinY = _driverStateStorage.MinY,
            MaxY = _driverStateStorage.MaxY
        });
        MouseDeviceState mouse = _mouseDevice.CaptureState();
        _mouseDevice.RestoreState(mouse with {
            MouseXRelative = _driverStateStorage.MouseXRelative,
            MouseYRelative = _driverStateStorage.MouseYRelative,
            PreviousMouseXRelative = _driverStateStorage.PreviousMouseXRelative,
            PreviousMouseYRelative = _driverStateStorage.PreviousMouseYRelative,
            DeltaX = _driverStateStorage.DeltaX,
            DeltaY = _driverStateStorage.DeltaY,
            DoubleSpeedThreshold = _driverStateStorage.DoubleSpeedThreshold,
            HorizontalMickeysPerPixel = _driverStateStorage.HorizontalMickeysPerPixel,
            VerticalMickeysPerPixel = _driverStateStorage.VerticalMickeysPerPixel
        });
    }

    /// <summary>Sets the interrupt rate of an InPort mouse.</summary>
    public void SetInterruptRate(ushort rateCode) {
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 1C {MethodName}: called with rate {Rate} ",
                nameof(MouseInt33Handler), VectorNumber, nameof(SetInterruptRate), rateCode);
        }
        if (_mouseDriver.MouseType == MouseType.InPort) {
            // Set interrupt rate of InPort mouse.
        }
    }

    /// <summary>Returns the mickeys-per-pixel ratios in BX/CX and the double-speed
    /// threshold in DX.</summary>
    public (ushort horizontalSensitivity, ushort verticalSensitivity, ushort threshold) GetMouseSensitivity() {
        int horizontal = _mouseDriver.HorizontalMickeysPerPixel;
        int vertical = _mouseDriver.VerticalMickeysPerPixel;
        int threshold = _mouseDriver.DoubleSpeedThreshold;
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 1B {MethodName}: horizontal = {XRatio} mickeys per pixel, vertical = {YRatio} mickeys per pixel, doubleSpeedThreshold = {Threshold} mickeys per second",
                nameof(MouseInt33Handler), VectorNumber, nameof(GetMouseSensitivity), horizontal, vertical, threshold);
        }
        return ((ushort)horizontal, (ushort)vertical, (ushort)threshold);
    }

    [InterruptService(0x1B, Name = nameof(GetMouseSensitivity), Reads = CpuValues.Ax, Writes = CpuValues.Bx | CpuValues.Cx | CpuValues.Dx)]
    private void WriteMouseSensitivity() {
        (State.BX, State.CX, State.DX) = GetMouseSensitivity();
    }

    /// <summary>Sets the mickeys-per-pixel ratios and the double-speed threshold.
    /// </summary>
    public void SetMouseSensitivity(ushort horizontal, ushort vertical, ushort threshold) {
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 1A {MethodName}: horizontal = {XRatio} mickeys per pixel, vertical = {YRatio} mickeys per pixel, doubleSpeedThreshold = {Threshold} mickeys per second",
                nameof(MouseInt33Handler), VectorNumber, nameof(SetMouseSensitivity), horizontal, vertical, threshold);
        }
        _mouseDriver.HorizontalMickeysPerPixel = horizontal;
        _mouseDriver.VerticalMickeysPerPixel = vertical;
        _mouseDriver.DoubleSpeedThreshold = threshold;
    }

    [InterruptService(0x1A, Reads = CpuValues.Ax | CpuValues.Bx | CpuValues.Cx | CpuValues.Dx)]
    private void SetMouseSensitivity() {
        SetMouseSensitivity(State.BX, State.CX, State.DX);
    }

    /// <summary>Installs the event subroutine at
    /// <paramref name="segment"/>:<paramref name="offset"/> for
    /// <paramref name="eventMask"/>; returns the previous mask in CX and address in
    /// ES:DX.</summary>
    public (ushort previousTriggerMask, ushort previousOffset, ushort previousSegment) SwapMouseUserDefinedSubroutine(
        ushort eventMask, ushort segment, ushort offset) {
        MouseUserCallback newCallback = new((MouseEventMask)eventMask, segment, offset);
        MouseUserCallback oldCallback = _mouseDriver.GetRegisteredCallback();
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 14 {MethodName}: old: {@OldCallback}, new: {@NewCallback}",
                nameof(MouseInt33Handler), VectorNumber, nameof(SwapMouseUserDefinedSubroutine), oldCallback, newCallback);
        }
        _mouseDriver.RegisterCallback(newCallback);
        return ((ushort)oldCallback.TriggerMask, oldCallback.Offset, oldCallback.Segment);
    }

    /// <summary>
    ///     CX    event mask (events which you want sent to your handler) <br/>
    ///         bit 0 = mouse movement           (CX | 01H) <br/>
    ///         bit 1 = left button pressed      (CX | 02H) <br/>
    ///         bit 2 = left button released     (CX | 04H) <br/>
    ///         bit 3 = right button pressed     (CX | 08H) <br/>
    ///         bit 4 = right button released    (CX | 10H) <br/>
    ///         bit 5 = center button pressed    (CX | 20H) <br/>
    ///         bit 6 = center button released   (CX | 40H) <br/>
    ///         All events:      CX = 007fH <br/>
    ///     ES:DX address of your event handler code <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Returns: <br/>
    ///     CX    event mask of previous event handler <br/>
    ///     ES:DX address of the previously-installed event handler code <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This function works like INT 33H 000cH (which see for details). The only difference is that upon return, you <br/>
    ///     obtain the address and event mask of the previously-installed event handler. <br/> <br/>
    ///
    ///     This provides a way to install an event handler temporarily; that is, you can install one while performing a <br/>
    ///     certain subroutine, then restore the previous one when you exit that subroutine. <br/> <br/>
    ///
    ///     This also provides a way to chain event handlers.  Install a handler for all events, and if you get an event <br/>
    ///     which you don't really care about, pass it on to the previously-installed handler (assuming its event mask <br/>
    ///     shows that it expects the event). <br/> <br/>
    ///
    /// Notes: INT 33H 0018H provides a flexible means for installing up to three specialized-event handlers.
    /// </summary>
    [InterruptService(0x14, Reads = CpuValues.Ax | CpuValues.Cx | CpuValues.Dx | CpuValues.Es, Writes = CpuValues.Cx | CpuValues.Dx | CpuValues.Es, Memory = ServiceMemoryEffect.Write)]
    public void SwapMouseUserDefinedSubroutine() {
        (State.CX, State.DX, State.ES) =
            SwapMouseUserDefinedSubroutine(State.CX, State.ES, State.DX);
    }

    /// <summary>
    ///     BX    interrupt rate code: <br/>
    ///         1=none; <br/>
    ///         2=30 per sec, <br/>
    ///         4=50 per sec <br/>
    ///         8=100 per sec; <br/>
    ///         16=200 per second <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Returns: none <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: This sets the rate at which the mouse hardware will interrupt with updated mouse positions and status. <br/> <br/>
    ///
    ///     This call is only meaningful for the Inport mouse.  Use INT 33H 0024H to see if an Inport mouse is installed. <br/> <br/>
    ///
    ///     Increasing the number of interrupts per second provides more accuracy for the mouse, but makes the foreground
    ///     application slow down.
    /// </summary>
    [InterruptService(0x1C, Reads = CpuValues.Ax | CpuValues.Bx)]
    public void SetInterruptRate() {
        SetInterruptRate(State.BX);
    }

    /// <summary>Returns the driver version in BX and the mouse type/IRQ in CX; AX is
    /// 0xFFFF with BX/CX preserved when no mouse is installed, preserved with BX=0x805
    /// and the type byte in CH otherwise.</summary>
    public (ushort? status, ushort? typeAndIrq, ushort? version) ReadSoftwareVersionAndMouseType() {
        ushort? ax;
        ushort? cx;
        ushort? bx;
        if (_mouseDriver.MouseType == MouseType.None) {
            ax = 0xFFFF;
            cx = null;
            bx = null;
        } else {
            ax = null;
            bx = 0x805; //Version 8.05
            byte ch = _mouseDriver.MouseType switch {
                MouseType.Bus => 0x01,
                MouseType.Serial => 0x02,
                MouseType.InPort => 0x03,
                MouseType.Ps2 or MouseType.Ps2Wheel => 0x04,
                _ => 0x00
            };
            cx = (ushort)(ch << 8); /* CL: 0=PS/2, 2=IRQ2, 3=IRQ3,...,7=IRQ7,...,0Fh=IRQ15 */
        }
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 24 {MethodName}: reporting version {Major}.{Minor}, mouse type {MouseType} and irq {Irq}",
                nameof(MouseInt33Handler), VectorNumber, nameof(ReadSoftwareVersionAndMouseType), bx >> 8, bx & 0xFF, _mouseDriver.MouseType, cx & 0xFF);
        }
        return (ax, cx, bx);
    }

    /// <summary>
    /// Returns: <br/>
    ///     BH    major version number <br/>
    ///     BL    minor version number (i.e., left of decimal) <br/>
    ///     CH    mouse type: <br/>
    ///         1 = bus mouse <br/>
    ///         2 = serial mouse <br/>
    ///         3 = Inport mouse <br/>
    ///         4 = PS/2 mouse <br/>
    ///         5 = HP mouse <br/>
    ///     CL    IRQ number: <br/>
    ///         0 = PS/2 <br/>
    ///         2,3,4,5, or 7 = PC IRQ number <br/>
    /// ────────────────────────────────────────────────────────────────── <br/>
    /// Info: If you need to use new functions of a recent version of the mouse support, <br/>
    /// use this function and inspect the return values in BH and BL. <br/> <br/>
    ///
    ///     The value in CH can be used to see if calls to INT 33H 001cH are meaningful.
    /// </summary>
    [InterruptService(0x24, Name = nameof(ReadSoftwareVersionAndMouseType), Reads = CpuValues.Ax, Writes = CpuValues.Ax | CpuValues.Bx | CpuValues.Cx)]
    public void WriteSoftwareVersionAndMouseType() {
        (ushort? ax, ushort? cx, ushort? bx) = ReadSoftwareVersionAndMouseType();
        if (ax is { } axValue) {
            State.AX = axValue;
        }
        if (bx is { } bxValue) {
            State.BX = bxValue;
        }
        if (cx is { } cxValue) {
            State.CX = cxValue;
        }
    }


    /// <summary>Software-resets the mouse driver; returns the installed flag in AX and the
    /// button count in BX.</summary>
    public (ushort status, ushort buttonCount) Reset() {
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 21 {MethodName}: Resetting mouse", nameof(MouseInt33Handler), VectorNumber, nameof(Reset));
        }
        _mouseDriver.Reset();
        return (0xFFFF, (ushort)_mouseDriver.ButtonCount);
    }

    [InterruptService(0x21, Name = nameof(Reset), Reads = CpuValues.Ax, Writes = CpuValues.Ax | CpuValues.Bx, Memory = ServiceMemoryEffect.ReadWrite)]
    private void WriteMouseReset() {
        (State.AX, State.BX) = Reset();
    }

    /// <summary>Returns the mickey motion since the last call and resets the counters.
    /// </summary>
    public (short x, short y) GetMotionDistance() {
        short x = _mouseDriver.GetDeltaXMickeys();
        short y = _mouseDriver.GetDeltaYMickeys();
        if (LoggerService.IsEnabled(LogLevel.Trace)) {
            LoggerService.LogTrace("{ClassName} INT {Int:X2} 0B {MethodName}: x = {X} mickeys, y = {Y} mickeys",
                nameof(MouseInt33Handler), VectorNumber, nameof(GetMotionDistance), x, y);
        }

        // Reset mickey counters after reading, similar to CuteMouse driver.
        // This prevents mouse drift when games repeatedly call INT 33h function 0x0B.
        // Games that were affected (for example): Day of the Tentacle, Cruise for a Corpse, Monkey Island 2, ...
        _mouseDriver.ResetDeltaMickeys();
        return (x, y);
    }

    [InterruptService(0x0B, Name = nameof(GetMotionDistance), Reads = CpuValues.Ax, Writes = CpuValues.Cx | CpuValues.Dx)]
    private void WriteMotionDistance() {
        (short x, short y) = GetMotionDistance();
        State.CX = (ushort)x;
        State.DX = (ushort)y;
    }
}
