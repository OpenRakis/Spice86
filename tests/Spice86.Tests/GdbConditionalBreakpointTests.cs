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

using System.Net;
using System.Net.Sockets;
using System.Text;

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
    public async Task RemoveBreakpointRemovesTheInstalledBreakpointAcrossHexFormatting() {
        GdbLogCapture capture = new();
        using GdbIo gdbIo = new(0, capture);
        using TcpClient client = new();
        await ConnectGdbClient(gdbIo, client, capture);
        using GdbCommandBreakpointHandler handler = CreateGdbHandler(gdbIo);
        handler.AddBreakpoint("0,f63e,1").Should().Be(gdbIo.GenerateResponse("OK"));
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        string stop = gdbIo.GenerateResponse("S05");
        ReadExactly(client, stop.Length).Should().Be(stop);
        handler.RemoveBreakpoint("0,0F63E,01").Should().Be(gdbIo.GenerateResponse("OK"));
        handler.ContinueCommand();
        _fixture.PauseHandler.Resume();
        _hub.ProcessAllPendingInputEvents();
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        string marker = AppendMarker(gdbIo);
        ReadExactly(client, marker.Length).Should().Be(marker);
        _fixture.PauseHandler.IsPaused.Should().BeFalse();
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
        BreakpointsManager.AddDebuggerBreakpoint(userBreakpoint);

        handler.AddBreakpoint("0,f63e,1");
        handler.RemoveBreakpoint("0,f63e,1").Should().Be(gdbIo.GenerateResponse("OK"));
        _hub.ProcessAllPendingInputEvents();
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
        BreakpointsManager.HasActiveBreakpoints.Should().BeTrue("only the emulation thread should change the shared active count on disconnect");
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(0);
        _hub.ProcessAllPendingInputEvents();
        BreakpointsManager.HasActiveBreakpoints.Should().BeFalse();
        handler.Dispose();
        _hub.ProcessAllPendingInputEvents();

        _fixture.PauseHandler.IsPaused.Should().BeTrue();
        BreakpointsManager.CheckExecutionBreakPointsAt(0xF63E);
        HitCount().Should().Be(0);
        _fixture.PauseHandler.Resume();
    }

    private static readonly TimeSpan GuardTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Captures the GdbIo listener port through its log event, so tests can use an ephemeral
    /// port without polling.
    /// </summary>
    private sealed class GdbLogCapture : Microsoft.Extensions.Logging.ILogger {
        public TaskCompletionSource<int> Listening { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter) {
            if (state is not IEnumerable<KeyValuePair<string, object?>> values) {
                return;
            }
            foreach (KeyValuePair<string, object?> pair in values) {
                if (pair is { Key: "Port", Value: int port }) {
                    Listening.TrySetResult(port);
                }
            }
        }
    }

    private static async Task ConnectGdbClient(GdbIo gdbIo, TcpClient client, GdbLogCapture logCapture) {
        Task accepted = Task.Run(gdbIo.WaitForConnection);
        int port = await logCapture.Listening.Task.WaitAsync(GuardTimeout, TestContext.Current.CancellationToken);
        await client.ConnectAsync(IPAddress.IPv6Loopback, port, TestContext.Current.CancellationToken);
        await accepted.WaitAsync(GuardTimeout, TestContext.Current.CancellationToken);
        client.ReceiveTimeout = (int)GuardTimeout.TotalMilliseconds;
    }

    private static string ReadExactly(TcpClient client, int byteCount) {
        byte[] buffer = new byte[byteCount];
        client.GetStream().ReadExactly(buffer);
        return Encoding.UTF8.GetString(buffer);
    }

    // A trailing marker after the expected replies: any duplicate or stale reply shifts the
    // byte sequence and fails the exact match.
    private static string AppendMarker(GdbIo gdbIo) {
        string marker = gdbIo.GenerateResponse("OK");
        gdbIo.SendResponse(marker);
        return marker;
    }

    [Fact]
    public async Task BreakpointHit_WhenFastContinueBeforePausedNotification_SendsExactlyOneS05() {
        GdbLogCapture logCapture = new();
        using GdbIo gdbIo = new(0, logCapture);
        using TcpClient client = new();
        await ConnectGdbClient(gdbIo, client, logCapture);

        // Subscribed before the handler so it runs first: simulates a fast continue command
        // landing between the per-request stop reply and the Paused notification.
        GdbCommandBreakpointHandler? handlerReference = null;
        void SimulateFastContinue() {
            if (handlerReference != null) {
                handlerReference.ResumeEmulatorOnCommandEnd = true;
            }
        }
        _fixture.PauseHandler.Paused += SimulateFastContinue;
        GdbCommandBreakpointHandler gdbBreakpointHandler = CreateGdbHandler(gdbIo);
        handlerReference = gdbBreakpointHandler;
        BreakPoint breakPoint = Assert.IsAssignableFrom<BreakPoint>(gdbBreakpointHandler.ParseBreakPoint("0,1000,1"));

        gdbBreakpointHandler.OnBreakPointReached(breakPoint, 0);
        string marker = AppendMarker(gdbIo);

        string expected = gdbIo.GenerateResponse("S05") + marker;
        string received = ReadExactly(client, expected.Length);
        received.Should().Be(expected,
            "the per-request completion must send one S05 and the generic pause notification must not repeat it");
        gdbBreakpointHandler.ResumeEmulatorOnCommandEnd.Should().BeTrue(
            "the generic notification must not reset the command-end flag of the fast continue");
        _fixture.PauseHandler.Resume();
    }

    [Fact]
    public async Task BreakpointHit_WhenCancelledBeforeAcknowledgement_SendsE01() {
        GdbLogCapture logCapture = new();
        using GdbIo gdbIo = new(0, logCapture);
        using TcpClient client = new();
        await ConnectGdbClient(gdbIo, client, logCapture);
        GdbCommandBreakpointHandler gdbBreakpointHandler = CreateGdbHandler(gdbIo);
        BreakPoint breakPoint = Assert.IsAssignableFrom<BreakPoint>(gdbBreakpointHandler.ParseBreakPoint("0,1000,1"));
        _fixture.PauseHandler.BeginExecution();
        try {
            // The registered execution thread never acknowledges: the request stays pending.
            gdbBreakpointHandler.OnBreakPointReached(breakPoint, 0);

            _fixture.PauseHandler.Stop();
            string marker = AppendMarker(gdbIo);

            string expected = gdbIo.GenerateResponse("E01") + marker;
            string received = ReadExactly(client, expected.Length);
            received.Should().Be(expected, "a cancelled pause must report E01 to the GDB client");
        } finally {
            _fixture.PauseHandler.EndExecution();
        }
    }

    [Fact]
    public async Task WriteResponse_WhenWriteFails_ShutsDownClientAndUnblocksRead() {
        GdbLogCapture logCapture = new();
        using GdbIo gdbIo = new(0, logCapture);
        using TcpClient client = new();
        await ConnectGdbClient(gdbIo, client, logCapture);

        Task<string> read = Task.Run(gdbIo.ReadCommand, TestContext.Current.CancellationToken);

        using FailingStream stream = new();
        Assert.Throws<IOException>(() => gdbIo.WriteResponse(stream, "S05"));

        gdbIo.IsClientConnected().Should().BeFalse("the client socket was shut down after the failed write");
        // The blocked reader must wake: EOF means an empty command, while some platforms
        // surface the shutdown as an IOException. Anything else, including a timeout, fails.
        Exception? error = await Record.ExceptionAsync(async () => {
            await read.WaitAsync(GuardTimeout, TestContext.Current.CancellationToken);
        });
        if (error == null) {
            (await read).Should().BeEmpty();
        } else {
            error.Should().BeAssignableTo<IOException>();
        }
    }

    private sealed class FailingStream : MemoryStream {
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("Simulated write failure");
    }

    [Fact]
    public async Task StepHit_WhenCancelledThenUnrelatedPause_SendsNoStaleReply() {
        GdbLogCapture logCapture = new();
        using GdbIo gdbIo = new(0, logCapture);
        using TcpClient client = new();
        await ConnectGdbClient(gdbIo, client, logCapture);
        GdbCommandBreakpointHandler gdbBreakpointHandler = CreateGdbHandler(gdbIo);
        BreakPoint breakPoint = Assert.IsAssignableFrom<BreakPoint>(gdbBreakpointHandler.ParseBreakPoint("0,1000,1"));
        _fixture.PauseHandler.Paused += () => _fixture.PauseHandler.Resume();
        _fixture.PauseHandler.BeginExecution();
        try {
            gdbBreakpointHandler.Step();
            gdbBreakpointHandler.OnBreakPointReached(breakPoint, 0);
            _fixture.PauseHandler.Resume();

            // An unrelated pause is acknowledged while the step request is gone: the generic
            // notification must not send a stop reply for it.
            _fixture.PauseHandler.RequestPause("unrelated");
            _fixture.PauseHandler.WaitIfPaused();

            // A new breakpoint hit, this time acknowledged, completes the expected byte
            // sequence: E01 for the cancelled step, then exactly one S05.
            gdbBreakpointHandler.OnBreakPointReached(breakPoint, 0);
            _fixture.PauseHandler.WaitIfPaused();
            string marker = AppendMarker(gdbIo);

            string expected = gdbIo.GenerateResponse("E01") + gdbIo.GenerateResponse("S05") + marker;
            string received = ReadExactly(client, expected.Length);
            received.Should().Be(expected, "no stale stop reply must be sent for the unrelated pause");
        } finally {
            _fixture.PauseHandler.EndExecution();
        }
    }
}
