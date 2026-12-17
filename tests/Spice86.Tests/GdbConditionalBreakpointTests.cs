namespace Spice86.Tests;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Gdb;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Core.Emulator.VM.Input.Recording;
using Spice86.Shared.Emulator.VM.Breakpoint;
using Spice86.Tests.Fixtures;

using Xunit;

/// <summary>
/// Tests for GDB conditional breakpoints.
/// </summary>
public class GdbConditionalBreakpointTests : IDisposable {
    private readonly BreakpointTestFixture _fixture;
    private readonly InputEventHub _hub;
    private readonly InputRecording _recording;
    private State State => _fixture.State;
    private Memory Memory => _fixture.Memory;
    private EmulatorBreakpointsManager BreakpointsManager => _fixture.BreakpointsManager;
    
    public GdbConditionalBreakpointTests() {
        _fixture = new BreakpointTestFixture();
        _fixture.LoggerService.IsEnabled(LogLevel.Debug).Returns(true);
        _recording = new InputRecording(isEnabled: true);
        _hub = new(Substitute.For<IEmulatedClock>(), State, _recording, new InputReplay([]));
    }
    
    public void Dispose() {
        _fixture.Dispose();
        GC.SuppressFinalize(this);
    }
    
    /// <summary>
    /// Creates a GDB command breakpoint handler for testing.
    /// </summary>
    private GdbCommandBreakpointHandler CreateGdbHandler(GdbIo gdbIo) {
        return new GdbCommandBreakpointHandler(
            BreakpointsManager, _fixture.PauseHandler, gdbIo, _fixture.LoggerService, State, Memory, _hub);
    }
    
    [Fact]
    public void TestGdbConditionalBreakpointParsing() {
        using GdbIo gdbIo = new GdbIo(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler gdbBreakpointHandler = CreateGdbHandler(gdbIo);
        
        // Test parsing a conditional breakpoint command
        // Format: type,address,kind;X:condition
        // Type 0 = execution breakpoint, address 0x1000, kind 1, condition: ax == 0x100
        string command = "0,1000,1;X:ax==0x100";
        
        BreakPoint? breakpoint = gdbBreakpointHandler.ParseBreakPoint(command);
        
        breakpoint.Should().NotBeNull();
        breakpoint.Should().BeOfType<AddressBreakPoint>();
        
        AddressBreakPoint addressBreakpoint = (AddressBreakPoint)breakpoint!;
        addressBreakpoint.Address.Should().Be(0x1000);
        addressBreakpoint.BreakPointType.Should().Be(BreakPointType.CPU_EXECUTION_ADDRESS);
        addressBreakpoint.ConditionExpression.Should().Be("ax==0x100");
    }
    
    [Fact]
    public void TestGdbConditionalBreakpointExecution() {
        using GdbIo gdbIo = new GdbIo(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler gdbBreakpointHandler = CreateGdbHandler(gdbIo);
        
        // Set AX to 0x100
        State.AX = 0x100;
        
        // Create a conditional memory read breakpoint at 0x200 that only triggers when ax == 0x100
        string command = "3,200,1;X:ax==0x100";
        AddressBreakPoint? breakpoint = gdbBreakpointHandler.ParseBreakPoint(command) as AddressBreakPoint;
        
        breakpoint.Should().NotBeNull();
        
        // Create a new breakpoint with a tracking action using the fixture helper
        int triggerCount = 0;
        AddressBreakPoint testBreakpoint = _fixture.CreateConditionalBreakpoint(
            breakpoint!.BreakPointType,
            breakpoint.Address,
            (_, _) => triggerCount++,
            "ax==0x100");
        
        BreakpointsManager.ToggleBreakPoint(testBreakpoint, true);
        
        // This should trigger the breakpoint
        _ = Memory.UInt8[0x200];
        triggerCount.Should().Be(1);
        
        // Change AX so condition fails
        State.AX = 0x200;
        
        // This should not trigger the breakpoint
        _ = Memory.UInt8[0x200];
        triggerCount.Should().Be(1);
        
        BreakpointsManager.ToggleBreakPoint(testBreakpoint, false);
    }
    
    [Fact]
    public void TestGdbConditionalBreakpointWithMemoryAccess() {
        using GdbIo gdbIo = new GdbIo(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler gdbBreakpointHandler = CreateGdbHandler(gdbIo);
        
        // Set up test data
        Memory.UInt8[0x300] = 0x42;
        
        // Create a conditional memory write breakpoint
        string command = "2,300,1;X:ax==0x42";
        AddressBreakPoint? breakpoint = gdbBreakpointHandler.ParseBreakPoint(command) as AddressBreakPoint;
        
        breakpoint.Should().NotBeNull();
        
        // Create a new breakpoint with a tracking action using the fixture helper
        int triggerCount = 0;
        AddressBreakPoint testBreakpoint = _fixture.CreateConditionalBreakpoint(
            breakpoint!.BreakPointType,
            breakpoint.Address,
            (_, _) => triggerCount++,
            "ax==0x42");
        
        BreakpointsManager.ToggleBreakPoint(testBreakpoint, true);
        
        // Set ax to trigger condition
        State.AX = 0x42;
        
        // This should trigger (ax == 0x42)
        Memory.UInt8[0x300] = 0x50;
        triggerCount.Should().Be(1);
        
        // Change ax so condition fails
        State.AX = 0x43;
        
        // This should not trigger (condition no longer met)
        Memory.UInt8[0x300] = 0x50;
        triggerCount.Should().Be(1);
        
        BreakpointsManager.ToggleBreakPoint(testBreakpoint, false);
    }
    
    [Fact]
    public void TestGdbBreakpointWithoutCondition() {
        using GdbIo gdbIo = new GdbIo(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler gdbBreakpointHandler = CreateGdbHandler(gdbIo);
        
        // Test unconditional breakpoint (existing functionality)
        string command = "0,1000,1";
        
        BreakPoint? breakpoint = gdbBreakpointHandler.ParseBreakPoint(command);
        
        breakpoint.Should().NotBeNull();
        breakpoint.Should().BeOfType<AddressBreakPoint>();
        
        AddressBreakPoint addressBreakpoint = (AddressBreakPoint)breakpoint!;
        addressBreakpoint.Address.Should().Be(0x1000);
        addressBreakpoint.ConditionExpression.Should().BeNull();
    }
    
    [Fact]
    public void TestGdbConditionalBreakpointWithInvalidExpression() {
        using GdbIo gdbIo = new GdbIo(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler gdbBreakpointHandler = CreateGdbHandler(gdbIo);
        
        // Test with invalid expression - should create unconditional breakpoint
        string command = "0,1000,1;X:invalid_expression((";
        
        BreakPoint? breakpoint = gdbBreakpointHandler.ParseBreakPoint(command);
        
        // Should still create a breakpoint, just without condition
        breakpoint.Should().NotBeNull();
        AddressBreakPoint addressBreakpoint = (AddressBreakPoint)breakpoint!;
        addressBreakpoint.ConditionExpression.Should().BeNull();
    }

    private int HitCount() {
        // The callback logs before returning early because the port-0 test client is disconnected.
        return _fixture.LoggerService.ReceivedCalls().Count(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log)
            && call.GetArguments()[0] is LogLevel.Debug
            && call.GetArguments()[2]?.ToString()?.StartsWith("Breakpoint reached!", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void RemoveBreakpointRemovesTheInstalledBreakpointAcrossHexFormatting() {
        using GdbIo gdbIo = new(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler handler = CreateGdbHandler(gdbIo);

        handler.AddBreakpoint("0,f63e,1").Should().Be(gdbIo.GenerateResponse("OK"));
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(1);

        handler.RemoveBreakpoint("0,0F63E,01").Should().Be(gdbIo.GenerateResponse("OK"));
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(1);
    }

    [Fact]
    public void RemoveBreakpointPreservesAnotherOwnersBreakpointAtTheSameAddress() {
        using GdbIo gdbIo = new(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler handler = CreateGdbHandler(gdbIo);
        int userHitCount = 0;
        AddressBreakPoint userBreakpoint = new(
            BreakPointType.CPU_EXECUTION_ADDRESS,
            0xF63E,
            (_, _) => userHitCount++,
            isRemovedOnTrigger: false) {
            IsUserBreakpoint = true
        };
        BreakpointsManager.ToggleBreakPoint(userBreakpoint, true);

        handler.AddBreakpoint("0,f63e,1");
        handler.RemoveBreakpoint("0,f63e,1").Should().Be(gdbIo.GenerateResponse("OK"));
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);

        userHitCount.Should().Be(1);
        HitCount().Should().Be(0);
    }

    [Fact]
    public void RemoveBreakpointPreservesAnotherHandlersBreakpointAtTheSameKey() {
        using GdbIo firstIo = new(0, _fixture.LoggerService);
        using GdbIo secondIo = new(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler firstHandler = CreateGdbHandler(firstIo);
        using GdbCommandBreakpointHandler secondHandler = CreateGdbHandler(secondIo);

        firstHandler.AddBreakpoint("0,f63e,1;X:ax==1");
        secondHandler.AddBreakpoint("0,f63e,1;X:ax==2");
        firstHandler.RemoveBreakpoint("0,f63e,1").Should().Be(firstIo.GenerateResponse("OK"));

        State.AX = 1;
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(0);

        State.AX = 2;
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(1);
    }

    [Fact]
    public void RemoveBreakpointRemovesMemoryReadWriteAndAccessBreakpointsIndependently() {
        using GdbIo gdbIo = new(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler handler = CreateGdbHandler(gdbIo);
        handler.AddBreakpoint("2,2000,1");
        handler.AddBreakpoint("3,2000,1");
        handler.AddBreakpoint("4,2000,1");

        Memory.UInt8[0x2000] = 1;
        HitCount().Should().Be(2);
        _ = Memory.UInt8[0x2000];
        HitCount().Should().Be(4);

        handler.RemoveBreakpoint("2,2000,1").Should().Be(gdbIo.GenerateResponse("OK"));
        Memory.UInt8[0x2000] = 2;
        HitCount().Should().Be(5);

        handler.RemoveBreakpoint("3,2000,1").Should().Be(gdbIo.GenerateResponse("OK"));
        _ = Memory.UInt8[0x2000];
        HitCount().Should().Be(6);

        handler.RemoveBreakpoint("4,2000,1").Should().Be(gdbIo.GenerateResponse("OK"));
        Memory.UInt8[0x2000] = 3;
        _ = Memory.UInt8[0x2000];
        HitCount().Should().Be(6);
    }

    [Fact]
    public void DuplicateAddInstallsOneBreakpointAndRepeatedRemoveStaysSuccessful() {
        using GdbIo gdbIo = new(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler handler = CreateGdbHandler(gdbIo);

        handler.AddBreakpoint("0,f63e,1").Should().Be(gdbIo.GenerateResponse("OK"));
        handler.AddBreakpoint("0,f63e,1").Should().Be(gdbIo.GenerateResponse("OK"));
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(1);

        handler.RemoveBreakpoint("0,f63e,1").Should().Be(gdbIo.GenerateResponse("OK"));
        handler.RemoveBreakpoint("0,f63e,1").Should().Be(gdbIo.GenerateResponse("OK"));
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(1);
    }

    [Theory]
    [InlineData("1,f63e,1")]
    [InlineData("0,f63e,a")]
    public void BreakpointTypeAndKindMakeKeysIndependent(string secondPacket) {
        using GdbIo gdbIo = new(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler handler = CreateGdbHandler(gdbIo);

        handler.AddBreakpoint("0,f63e,1");
        handler.AddBreakpoint(secondPacket);
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(2);

        handler.RemoveBreakpoint("0,f63e,1").Should().Be(gdbIo.GenerateResponse("OK"));
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(3);

        handler.RemoveBreakpoint(secondPacket).Should().Be(gdbIo.GenerateResponse("OK"));
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(3);
    }

    [Fact]
    public void ReinstallWithChangedConditionReplacesItAndRemovalIgnoresTheCondition() {
        using GdbIo gdbIo = new(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler handler = CreateGdbHandler(gdbIo);

        handler.AddBreakpoint("0,f63e,1;X:ax==1");
        handler.AddBreakpoint("0,f63e,1;X:ax==2");
        State.AX = 1;
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(0);

        State.AX = 2;
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(1);

        handler.RemoveBreakpoint("0,f63e,1").Should().Be(gdbIo.GenerateResponse("OK"));
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(1);
    }

    [Theory]
    [InlineData("disconnect")]
    [InlineData("remove")]
    [InlineData("replace")]
    public void ChangingGdbBreakpointDuringCallbackDoesNotRepeatUserHit(string action) {
        using GdbIo gdbIo = new(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler handler = CreateGdbHandler(gdbIo);
        int userHits = 0;
        handler.AddBreakpoint("0,f63e,1");
        AddressBreakPoint userBreakpoint = new(
            BreakPointType.CPU_EXECUTION_ADDRESS,
            0xF63E,
            (_, _) => {
                userHits++;
                if (userHits != 1) {
                    return;
                }
                switch (action) {
                    case "disconnect":
                        handler.Dispose();
                        break;
                    case "remove":
                        handler.RemoveBreakpoint("0,f63e,1");
                        break;
                    case "replace":
                        handler.AddBreakpoint("0,f63e,1;X:ax==1");
                        break;
                }
            },
            isRemovedOnTrigger: false) {
            IsUserBreakpoint = true
        };
        BreakpointsManager.ToggleBreakPoint(userBreakpoint, true);

        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        userHits.Should().Be(1);

        _hub.ProcessAllPendingInputEvents();
        _recording.Snapshot().Should().BeEmpty();
        State.AX = 1;
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        userHits.Should().Be(2);
        HitCount().Should().Be(action == "replace" ? 1 : 0);
    }

    [Fact]
    public void DisposeRemovesExecutionAndMemoryBreakpointsAndPreservesAnotherOwner() {
        using GdbIo gdbIo = new(0, _fixture.LoggerService);
        using GdbIo otherIo = new(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler handler = CreateGdbHandler(gdbIo);
        using GdbCommandBreakpointHandler otherHandler = CreateGdbHandler(otherIo);
        handler.AddBreakpoint("0,f63e,1;X:ax==1");
        handler.AddBreakpoint("2,2000,1;X:ax==1");
        otherHandler.AddBreakpoint("0,f63e,1;X:ax==2");
        otherHandler.AddBreakpoint("2,2000,1;X:ax==2");

        handler.Dispose();
        _hub.ProcessAllPendingInputEvents();
        _fixture.PauseHandler.IsPaused.Should().BeFalse();

        State.AX = 1;
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        Memory.UInt8[0x2000] = 1;
        HitCount().Should().Be(0);

        State.AX = 2;
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        Memory.UInt8[0x2000] = 2;
        HitCount().Should().Be(2);

        handler.Dispose();
        _hub.ProcessAllPendingInputEvents();
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        Memory.UInt8[0x2000] = 3;
        HitCount().Should().Be(4);
    }

    [Fact]
    public void DisposeKeepsAPreExistingPauseAndCanRunTwice() {
        using GdbIo gdbIo = new(0, _fixture.LoggerService);
        using GdbCommandBreakpointHandler handler = CreateGdbHandler(gdbIo);
        handler.AddBreakpoint("0,f63e,1");
        _fixture.PauseHandler.RequestPause("Test pause");

        handler.Dispose();
        _hub.ProcessAllPendingInputEvents();
        BreakpointsManager.HasActiveBreakpoints.Should().BeFalse();
        handler.Dispose();
        _hub.ProcessAllPendingInputEvents();

        _fixture.PauseHandler.IsPaused.Should().BeTrue();
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(0);
        _fixture.PauseHandler.Resume();
    }
}
