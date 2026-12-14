namespace Spice86.Tests.InterruptHandlers;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.InterruptHandlers.Bios;
using Spice86.Core.Emulator.InterruptHandlers.Bios.Structures;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.Mmu;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Core.Emulator.VM.DeviceScheduler;

using System.Collections.Generic;
using System.Linq;

using Xunit;

/// <summary>
/// Behavior of the INT 15h handler for unsupported function probes.
/// </summary>
public class SystemBiosInt15HandlerLoggingTest {
    /// <summary>
    /// Programs probe unsupported INT 15h functions on purpose; the probe must not
    /// create Warning-level log noise, so it is logged at Trace level instead.
    /// </summary>
    [Fact]
    public void UnsupportedFunctionProbeLogsAtTraceNotWarning() {
        // Arrange
        ILogger logger = Substitute.For<ILogger>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        State state = new(CpuModel.INTEL_8086);
        SystemBiosInt15Handler handler = CreateHandler(logger, state, new ServiceCallEvents(new HashSet<byte>()));
        state.AH = 0xFD;

        // Act
        handler.Run();

        // Assert
        int warningCalls = logger.ReceivedCalls().Count(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log)
            && (LogLevel?)call.GetArguments()[0] == LogLevel.Warning);
        warningCalls.Should().Be(0, "an unsupported INT 15h probe is expected and must not warn");
        int traceCalls = logger.ReceivedCalls().Count(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log)
            && (LogLevel?)call.GetArguments()[0] == LogLevel.Trace);
        traceCalls.Should().Be(1, "the probe is still traceable at Trace level");
    }

    /// <summary>An unsupported INT 15h probe reports the unsupported response: AH=86h and CF set.</summary>
    [Fact]
    public void UnsupportedFunctionProbeWritesUnsupportedResponseToCpuState() {
        // Arrange
        ILogger logger = Substitute.For<ILogger>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        State state = new(CpuModel.INTEL_8086);
        SystemBiosInt15Handler handler = CreateHandler(logger, state, new ServiceCallEvents(new HashSet<byte>()));
        state.AH = 0xFD;
        state.CarryFlag = false;

        // Act
        handler.Run();

        // Assert
        state.AH.Should().Be(0x86, "the unsupported response code lands in AH");
        state.CarryFlag.Should().BeTrue("the unsupported response sets the carry flag");
    }

    /// <summary>An unsupported INT 15h probe still notifies the service-call observer with the original inputs.</summary>
    [Fact]
    public void UnsupportedFunctionProbeNotifiesServiceCallObserver() {
        // Arrange
        ILogger logger = Substitute.For<ILogger>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        State state = new(CpuModel.INTEL_8086);
        ServiceCallEvents serviceCallEvents = new(new HashSet<byte>());
        IServiceCallObserver observer = Substitute.For<IServiceCallObserver>();
        serviceCallEvents.Observer = observer;
        SystemBiosInt15Handler handler = CreateHandler(logger, state, serviceCallEvents);
        state.AH = 0xFD;

        // Act
        handler.Run();

        // Assert
        observer.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IServiceCallObserver.OnServiceCall))
            .Should().Be(1, "the observer keeps its one-event contract for the probe");
    }

    private static SystemBiosInt15Handler CreateHandler(ILogger logger, State state, ServiceCallEvents serviceCallEvents) {
        IMemory memory = new Memory(new(), new Ram(0x200000), new A20Gate(), new RealModeMmu386(), false);
        BiosDataArea biosDataArea = new(memory, 640);
        return new SystemBiosInt15Handler(new Configuration(), memory,
            Substitute.For<IFunctionHandlerProvider>(), new Stack(memory, state), state,
            serviceCallEvents, new A20Gate(),
            biosDataArea,
            new DeviceScheduler(Substitute.For<IEmulatedClock>(), logger, "test"),
            new IOPortDispatcher(new AddressReadWriteBreakpoints(), state, logger, false),
            logger, initializeResetVector: false);
    }
}