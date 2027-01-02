namespace Spice86.Tests;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;
using Spice86.Core.Emulator.Devices.ExternalInput;
using Spice86.Core.Emulator.Devices.Input.Mouse;
using Spice86.Core.Emulator.Devices.Video;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.InterruptHandlers.Common.Callback;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.InterruptHandlers.Common.MemoryWriter;
using Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;
using Spice86.Core.Emulator.InterruptHandlers.VGA.Enums;
using Spice86.Core.Emulator.InterruptHandlers.VGA.Records;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.Mmu;
using Spice86.Core.Emulator.ReverseEngineer;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Core.Emulator.VM.DeviceScheduler;
using Spice86.Core.Emulator.VM.Input.Recording;

using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.Mouse;
using Spice86.Shared.Interfaces;

using Xunit;

public sealed class MouseDriverTests {

    private readonly State _state = new(CpuModel.INTEL_80286);
    private readonly SharedMouseData _sharedMouseData = new();
    private readonly RecordedRunFacts _recordedRunFacts = new();
    private readonly InputEventHub _inputEventHub;
    private readonly MouseDriver _driver;
    private readonly MouseInt33Handler _handler;
    private readonly IVgaFunctionality _video;
    private readonly Memory _memory;

    public MouseDriverTests() {
        _memory = new Memory(new(), new Ram(A20Gate.EndOfHighMemoryArea), new A20Gate(false), new RealModeMmu386(), false);
        IOPortDispatcher ports = new(new(), _state, NullLogger.Instance, false);
        DualPic pic = new(ports, _state, NullLogger.Instance, false);
        CyclesClock clock = new(_state, 1000, null, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        _inputEventHub = new(clock, _state, new Spice86.Core.Emulator.VM.Input.Recording.InputRecording(isEnabled: false), new InputReplay([]));
        DeviceScheduler scheduler = new(clock, NullLogger.Instance, "Mouse driver test");
        Mouse mouse = new(_state, _sharedMouseData, pic, MouseType.Ps2, NullLogger.Instance, false, clock, scheduler, _inputEventHub);
        IVgaFunctionality video = Substitute.For<IVgaFunctionality>();
        video.GetCurrentMode().Returns(new VgaMode(MemoryModel.Packed, 320, 200, 8, 8, 8, 0xA000, 1.0));
        _video = video;
        _driver = new MouseDriver(_state, _sharedMouseData, _memory, mouse, video, NullLogger.Instance,
            ICallTargetRegistry.None, _recordedRunFacts, new MouseDriverState(_memory, MemoryMap.DriverStateSegment));
        _driver.WriteAssemblyInRam(new MemoryAsmWriter(_memory, new(MemoryMap.DriverStubSegment, 0),
            new CallbackHandler(_state, NullLogger.Instance)));
        IFunctionHandlerProvider functionHandlerProvider = Substitute.For<IFunctionHandlerProvider>();
        functionHandlerProvider.FunctionHandlerInUse.Returns(
            new FunctionHandler(_memory, _state, new FunctionCatalogue(), false, NullLogger.Instance));
        _handler = new MouseInt33Handler(_memory, functionHandlerProvider,
            new Stack(_memory, _state), _state, new ServiceCallEvents(new HashSet<byte>()), NullLogger.Instance, _driver, mouse);
    }

    [Theory]
    [InlineData(10, 638, 5, 195, 0, 0, 10, 5)]
    [InlineData(10, 638, 5, 195, 333, 129, 333, 129)]
    [InlineData(10, 638, 5, 195, 639, 199, 638, 195)]
    [InlineData(638, 10, 195, 5, 0, 0, 10, 5)]
    [InlineData(638, 10, 195, 5, 333, 129, 333, 129)]
    [InlineData(638, 10, 195, 5, 639, 199, 638, 195)]
    [InlineData(638, 10, 5, 195, 10, 5, 10, 5)]
    [InlineData(10, 638, 195, 5, 638, 195, 638, 195)]
    [InlineData(42, 42, 17, 17, 0, 0, 42, 17)]
    [InlineData(42, 42, 17, 17, 639, 199, 42, 17)]
    public void SetPosition_ClampsToRangeRegardlessOfEndpointOrder(
        ushort firstX, ushort secondX, ushort firstY, ushort secondY,
        ushort x, ushort y, ushort expectedX, ushort expectedY) {
        // Arrange
        SetRanges(firstX, secondX, firstY, secondY);

        // Act
        _state.CX = x;
        _state.DX = y;
        _handler.SetMouseCursorPosition();
        _handler.WriteMousePositionAndStatus();

        // Assert
        _state.CX.Should().Be(expectedX);
        _state.DX.Should().Be(expectedY);
        _driver.CurrentMinX.Should().Be(Math.Min(firstX, secondX));
        _driver.CurrentMaxX.Should().Be(Math.Max(firstX, secondX));
        _driver.CurrentMinY.Should().Be(Math.Min(firstY, secondY));
        _driver.CurrentMaxY.Should().Be(Math.Max(firstY, secondY));
        _sharedMouseData.MouseXRelative.Should().BeInRange(0.0, 1.0);
        _sharedMouseData.MouseYRelative.Should().BeInRange(0.0, 1.0);
    }

    [Fact]
    public void Reset_RestoresFullScreenRangeBeforeCenteringCursor() {
        // Arrange
        SetRanges(10, 20, 5, 15);

        // Act
        _handler.MouseInstalledFlag();

        // Assert
        _driver.CurrentMinX.Should().Be(0);
        _driver.CurrentMaxX.Should().Be(639);
        _driver.CurrentMinY.Should().Be(0);
        _driver.CurrentMaxY.Should().Be(199);
        _sharedMouseData.MouseXRelative.Should().Be(320.0 / 639);
        _sharedMouseData.MouseYRelative.Should().Be(100.0 / 199);
    }

    [Fact]
    public void MouseUserSubroutineRegistered_StaysTrueOnceANonZeroSubroutineIsRegistered() {
        // Arrange / Assert: a fresh driver reports false.
        _recordedRunFacts.MouseUserSubroutineRegistered.Should().BeFalse();

        // Act / Assert: registering a non-zero subroutine sets it.
        _driver.RegisterCallback(new MouseUserCallback(MouseEventMask.Movement, 0x1234, 0x5678));
        _recordedRunFacts.MouseUserSubroutineRegistered.Should().BeTrue();

        // Act / Assert: registering a zero subroutine afterwards keeps it true.
        _driver.RegisterCallback(new MouseUserCallback(MouseEventMask.Movement, 0, 0));
        _recordedRunFacts.MouseUserSubroutineRegistered.Should().BeTrue();
    }

    [Fact]
    public void UserRoutineRegisteredAtSegmentZeroOffsetIsCalledOnMatchingEvent() {
        // Arrange: a mouse reporting a movement event, a driver bound to it with its stub
        // written in RAM, and the int 33h handler registering a routine at 0x1234:0x0000.
        IMouseDevice mouse = Substitute.For<IMouseDevice>();
        mouse.LastTrigger.Returns(MouseEventMask.Movement);
        IVgaFunctionality video = Substitute.For<IVgaFunctionality>();
        video.GetCurrentMode().Returns(new VgaMode(MemoryModel.Packed, 320, 200, 8, 8, 8, 0xA000, 1.0));
        Memory memory = new(new(), new Ram(A20Gate.EndOfHighMemoryArea), new A20Gate(false),
            new RealModeMmu386(), false);
        MouseDriver driver = new(_state, _sharedMouseData, memory, mouse, video, NullLogger.Instance,
            ICallTargetRegistry.None, _recordedRunFacts, new MouseDriverState(memory, MemoryMap.DriverStateSegment));
        MouseInt33Handler handler = new(memory, Substitute.For<IFunctionHandlerProvider>(),
            new Stack(memory, _state), _state, new ServiceCallEvents(new HashSet<byte>()), NullLogger.Instance, driver, mouse);
        MemoryAsmWriter asmWriter = new(memory, new SegmentedAddress(0xC000, 0),
            new CallbackHandler(_state, NullLogger.Instance));
        SegmentedAddress driverAddress = driver.WriteAssemblyInRam(asmWriter);
        _state.CX = (ushort)MouseEventMask.Movement;
        _state.ES = 0x1234;
        _state.DX = 0;
        handler.SetMouseUserDefinedSubroutine();

        // Act: a movement event fires, so the driver points the far call of its stub at the
        // registered routine.
        driver.BeforeUserHandlerExecution();

        // Assert: the stub is "far ret (default); callback; call far CS:[disp16]; callback; far ret;
        // pointer" starting at driverAddress-1, so the switchable far pointer the call reads sits at
        // driverAddress+14. A routine registered at 0x1234:0x0000 is enabled (only 0:0 disables), so
        // the pointer must hold it.
        memory.SegmentedAddress16[driverAddress.Linear + 14].Should()
            .Be(new SegmentedAddress(0x1234, 0), "the routine at 0x1234:0x0000 is called");
        _recordedRunFacts.MouseUserSubroutineRegistered.Should().BeTrue();
    }

    [Fact]
    public void SavedDriverStateRoundTripsWhenTheBufferCrossesTheSegmentBoundary() {
        // Arrange: a buffer at ES:FFF0h crosses the 64 KiB segment boundary.
        SetRanges(10, 638, 5, 195);
        _state.ES = 0x1000;
        _state.DX = 0xFFF0;
        _memory.UInt8[0x2000, 0x0000] = 0x5A;

        // Act: save the driver state, change the ranges, then restore them.
        _state.AX = 0x0116;
        _handler.Run();

        // Assert: the save wraps inside ES, like the 16-bit DI register of CuteMouse's savestate_16.
        // The MinX word at buffer offset 0x76 lands at 1000:0066h, and no byte reaches 0x20000.
        _memory.UInt16[0x1000, 0x0066].Should().Be((ushort)10);
        _memory.UInt8[0x2000, 0x0000].Should().Be((byte)0x5A);

        SetRanges(0, 639, 0, 199);
        _state.DX = 0xFFF0;
        _state.AX = 0x0117;
        _handler.Run();

        // Assert
        _driver.CurrentMinX.Should().Be(10);
        _driver.CurrentMaxX.Should().Be(638);
        _driver.CurrentMinY.Should().Be(5);
        _driver.CurrentMaxY.Should().Be(195);
    }

    [Fact]
    public void NestedDriverPassLeavesTheRunningUserRoutineRegistersAlone() {
        // Arrange
        EnterUserRoutine();

        // Act: IRQ 12 re-enters the driver stub while the user routine runs. That pass must not call
        // the routine again, so it has nothing to restore.
        _driver.BeforeUserHandlerExecution();
        _driver.AfterUserHandlerExecution();

        // Assert
        _state.SP.Should().Be(MemoryMap.UserRoutineSp, "the nested pass must not move the user routine's stack");
        _state.AX.Should().Be(MemoryMap.UserRoutineAx, "the nested pass must not overwrite the user routine's registers");
    }

    [Fact]
    public void OuterDriverPassRestoresInterruptedRegistersAfterANestedPass() {
        // Arrange
        EnterUserRoutine();
        _driver.BeforeUserHandlerExecution();
        _driver.AfterUserHandlerExecution();
        _state.SP = MemoryMap.UserRoutineSp;
        _state.AX = MemoryMap.UserRoutineAx;

        // Act: the user routine returns to the outer pass.
        _driver.AfterUserHandlerExecution();

        // Assert
        _state.SP.Should().Be(MemoryMap.InterruptedSp, "the outer pass restores the stack of the interrupted program");
        _state.AX.Should().Be(MemoryMap.InterruptedAx, "the outer pass restores the registers of the interrupted program");
    }

    [Fact]
    public void GetDriverStateBufferSizeReturnsTheCuteMouseSaveAreaSize() {
        // Act
        _state.AX = 0x0015;
        _handler.Run();

        // Assert: CuteMouse's szSaveArea is 0xAC bytes.
        _state.BX.Should().Be(0xAC);
    }

    [Fact]
    public void SavedDriverStatePinsTheCuteMouseSaveAreaLayout() {
        // Arrange: a standalone driver with a GUI that fires button events, driven through int 33h.
        IGuiMouseEvents gui = Substitute.For<IGuiMouseEvents>();
        IMouseDevice mouse = Substitute.For<IMouseDevice>();
        mouse.MouseXRelative.Returns(0.5);
        mouse.MouseYRelative.Returns(0.5);
        IVgaFunctionality video = Substitute.For<IVgaFunctionality>();
        video.GetCurrentMode().Returns(new VgaMode(MemoryModel.Packed, 320, 200, 8, 8, 8, 0xA000, 1.0));
        Memory memory = new(new(), new Ram(A20Gate.EndOfHighMemoryArea), new A20Gate(false),
            new RealModeMmu386(), false);
        MouseDriver driver = new(_state, _sharedMouseData, memory, mouse, video, NullLogger.Instance,
            ICallTargetRegistry.None, _recordedRunFacts, new MouseDriverState(memory, MemoryMap.DriverStateSegment), gui);
        IFunctionHandlerProvider functionHandlerProvider = Substitute.For<IFunctionHandlerProvider>();
        functionHandlerProvider.FunctionHandlerInUse.Returns(
            new FunctionHandler(memory, _state, new FunctionCatalogue(), false, NullLogger.Instance));
        MouseInt33Handler handler = new(memory, functionHandlerProvider,
            new Stack(memory, _state), _state, new ServiceCallEvents(new HashSet<byte>()), NullLogger.Instance,
            driver, mouse);

        // Act: install the driver, hide the cursor once, constrain the range, position the cursor,
        // register a user callback, press the left button, then save the state to ES:DX.
        _state.AX = 0x0000;
        handler.Run();
        _state.AX = 0x0002;
        handler.Run();
        _state.CX = 0;
        _state.DX = 100;
        _state.AX = 0x0007;
        handler.Run();
        _state.CX = 0;
        _state.DX = 50;
        _state.AX = 0x0008;
        handler.Run();
        _state.CX = 100;
        _state.DX = 25;
        _state.AX = 0x0004;
        handler.Run();
        driver.RegisterCallback(new MouseUserCallback(MouseEventMask.Movement, 0x1234, 0x5678));
        gui.MouseButtonDown += Raise.Event<EventHandler<MouseButtonEventArgs>>(gui,
            new MouseButtonEventArgs(MouseButton.Left, true));
        gui.MouseButtonUp += Raise.Event<EventHandler<MouseButtonEventArgs>>(gui,
            new MouseButtonEventArgs(MouseButton.Left, false));
        _state.ES = 0x3000;
        _state.DX = 0x100;
        _state.AX = 0x0116;
        handler.Run();

        // Assert: the guest buffer matches the CuteMouse szSaveArea layout. The offsets below are the
        // CuteMouse reference values (ctmouse.asm szSaveArea and its BUTTLASTSTATE entries), not the
        // production constants, so a changed constant cannot move the writer and the assertion together.
        const uint cuteMouseNoCursorCnt = 0x54;
        const uint cuteMouseMaxX = 0x56;
        const uint cuteMouseMaxY = 0x58;
        const uint cuteMousePosX = 0x62;
        const uint cuteMousePosY = 0x64;
        const uint cuteMouseUserCallbackRoutine = 0x6A;
        const uint cuteMouseUserCallbackSegment = 0x6C;
        const uint cuteMouseCallMask = 0x7B;
        const uint cuteMouseMinX = 0x76;
        const uint cuteMouseMinY = 0x78;
        const uint cuteMouseButtonPresses = 0x80;
        const uint cuteMouseButtonReleases = 0x92;
        const uint leftButtonEntry = 0x00; // BUTTLASTSTATE { count, lastrow, lastcol }, 6 bytes each
        const uint lastRowInEntry = 0x02;
        const uint lastColInEntry = 0x04;
        const ushort bufferStart = 0x100; // the ES:DX the save was addressed at

        memory.UInt8[0x3000, (ushort)(bufferStart + cuteMouseNoCursorCnt)].Should().Be(2, "one hide of the cursor was counted");
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMousePosX)].Should().Be((ushort)100);
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMousePosY)].Should().Be((ushort)25);
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMouseMaxX)].Should().Be((ushort)100);
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMouseMaxY)].Should().Be((ushort)50);
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMouseMinX)].Should().Be((ushort)0);
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMouseMinY)].Should().Be((ushort)0);
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMouseUserCallbackRoutine)].Should().Be((ushort)0x5678);
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMouseUserCallbackSegment)].Should().Be((ushort)0x1234);
        memory.UInt8[0x3000, (ushort)(bufferStart + cuteMouseCallMask)].Should().Be((byte)MouseEventMask.Movement);
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMouseButtonPresses + leftButtonEntry)].Should()
            .Be((ushort)1, "the left button press was counted");
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMouseButtonReleases + leftButtonEntry)].Should()
            .Be((ushort)1, "the left button release was counted");
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMouseButtonPresses + leftButtonEntry + lastColInEntry)].Should()
            .Be((ushort)100, "the last position is the cursor pixel coordinates, as CuteMouse stores in lastcol");
        memory.UInt16[0x3000, (ushort)(bufferStart + cuteMouseButtonPresses + leftButtonEntry + lastRowInEntry)].Should()
            .Be((ushort)25, "the last position is the cursor pixel coordinates, as CuteMouse stores in lastrow");
    }

    [Fact]
    public void UncountedMouseButtonEvent_ThroughHub_IsIgnoredAndEmulationContinues() {
        // Arrange: a driver wired to the input event hub as its GUI mouse event source.
        Memory memory = new(new(), new Ram(A20Gate.EndOfHighMemoryArea), new A20Gate(false),
            new RealModeMmu386(), false);
        IMouseDevice mouse = Substitute.For<IMouseDevice>();
        IVgaFunctionality video = Substitute.For<IVgaFunctionality>();
        video.GetCurrentMode().Returns(new VgaMode(MemoryModel.Packed, 320, 200, 8, 8, 8, 0xA000, 1.0));
        MouseDriver driver = new(_state, _sharedMouseData, memory, mouse, video, NullLogger.Instance,
            ICallTargetRegistry.None, _recordedRunFacts, new MouseDriverState(memory, MemoryMap.DriverStateSegment), _inputEventHub);

        // Act: an uncounted button event passes through the hub, then a counted one.
        _inputEventHub.PostMouseButtonEvent(new MouseButtonEventArgs(MouseButton.XButton1, true));
        _inputEventHub.PostMouseButtonEvent(new MouseButtonEventArgs(MouseButton.XButton1, false));
        _inputEventHub.ProcessAllPendingInputEvents();
        _inputEventHub.PostMouseButtonEvent(new MouseButtonEventArgs(MouseButton.Left, true));
        _inputEventHub.ProcessAllPendingInputEvents();

        // Assert: the XButton1 events were ignored and the left press was still counted.
        driver.GetButtonPressCount(MouseButton.Left).Should().Be(1,
            "the emulation kept running after the uncounted XButton1 events");
    }

    [Fact]
    public void RestoreState_RestoresTheScreenHeightUsedForDeltaYMickeys() {
        // Arrange: reset for a 200-pixel mode and capture, then reset for a 100-pixel mode and back.
        MouseDriverState snapshot = _driver.CaptureState();
        _video.GetCurrentMode().Returns(new VgaMode(MemoryModel.Packed, 320, 100, 8, 8, 8, 0xA000, 1.0));
        _driver.Reset();
        _driver.RestoreState(snapshot);

        // Act: move the cursor by one vertical unit through the hub.
        _inputEventHub.PostMouseMoveEvent(new MouseMoveEventArgs(0.5, 1.0));
        _inputEventHub.ProcessAllPendingInputEvents();

        // Assert: the restored 200-pixel screen height is used, not the current mode's 100.
        _driver.GetDeltaYMickeys().Should().Be((short)(16 * 200));
    }

    private void EnterUserRoutine() {
        _driver.RegisterCallback(new MouseUserCallback(MouseEventMask.Movement, MemoryMap.UserRoutineSegment, MemoryMap.UserRoutineOffset));
        _inputEventHub.PostMouseMoveEvent(new MouseMoveEventArgs(0.5, 0.5));
        _inputEventHub.ProcessAllPendingInputEvents();
        _state.SP = MemoryMap.InterruptedSp;
        _state.AX = MemoryMap.InterruptedAx;
        _driver.BeforeUserHandlerExecution();
        _state.SP = MemoryMap.UserRoutineSp;
        _state.AX = MemoryMap.UserRoutineAx;
    }

    private void SetRanges(ushort firstX, ushort secondX, ushort firstY, ushort secondY) {
        _state.CX = firstX;
        _state.DX = secondX;
        _handler.SetMouseHorizontalMinMaxPosition();
        _state.CX.Should().Be(firstX);
        _state.DX.Should().Be(secondX);

        _state.CX = firstY;
        _state.DX = secondY;
        _handler.SetMouseVerticalMinMaxPosition();
        _state.CX.Should().Be(firstY);
        _state.DX.Should().Be(secondY);
    }
}
