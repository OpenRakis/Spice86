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
using Spice86.Core.Emulator.Memory.ReaderWriter;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Core.Emulator.VM.DeviceScheduler;

using System.Collections.Generic;
using System.Linq;

using Xunit;

/// <summary>
/// Logging behavior of the INT 15h handler for unsupported function probes.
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
        IMemory memory = Substitute.For<IMemory>();
        BiosDataArea biosDataArea = new(Substitute.For<IByteReaderWriter>(), 640);
        SystemBiosInt15Handler handler = new(new Configuration(), memory,
            Substitute.For<IFunctionHandlerProvider>(), new Stack(memory, state), state,
            new ServiceCallEvents(new HashSet<byte>()), new A20Gate(),
            biosDataArea,
            new DeviceScheduler(Substitute.For<IEmulatedClock>(), logger, "test"),
            new IOPortDispatcher(new AddressReadWriteBreakpoints(), state, logger, false),
            logger, initializeResetVector: false);
        state.AH = 0xFD;

        // Act
        handler.Run();

        // Assert
        int warningCalls = logger.ReceivedCalls().Count(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log)
            && (LogLevel)call.GetArguments()[0]! == LogLevel.Warning);
        warningCalls.Should().Be(0, "an unsupported INT 15h probe is expected and must not warn");
        int traceCalls = logger.ReceivedCalls().Count(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log)
            && (LogLevel)call.GetArguments()[0]! == LogLevel.Trace);
        traceCalls.Should().Be(1, "the probe is still traceable at Trace level");
    }
}