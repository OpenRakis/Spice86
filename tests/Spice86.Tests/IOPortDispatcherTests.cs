namespace Spice86.Tests;

using FluentAssertions;

using NSubstitute;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Interfaces;

using Xunit;

public class IOPortDispatcherTests {
    [Fact]
    public void UnhandledDWordReadShouldFloatHigh() {
        // Arrange
        IOPortDispatcher dispatcher = CreateDispatcher(false);

        // Act
        uint value = dispatcher.ReadDWord(0x1F);

        // Assert
        value.Should().Be(uint.MaxValue);
    }

    [Fact]
    public void EveryRegisteredHandlerCanBeWrappedAndRestored() {
        // Arrange
        const ushort firstPort = 0x60;
        const ushort secondPort = 0x61;
        IOPortDispatcher dispatcher = CreateDispatcher(true);
        IIOPortHandler device = Substitute.For<IIOPortHandler>();
        device.ReadByte(firstPort).Returns((byte)1);
        device.ReadByte(secondPort).Returns((byte)2);
        dispatcher.AddIOPortHandler(firstPort, device);
        dispatcher.AddIOPortHandler(secondPort, device);

        // Act
        IReadOnlyDictionary<int, IIOPortHandler> originals = dispatcher.GetIOPortHandlers();
        foreach ((int port, IIOPortHandler original) in originals) {
            IIOPortHandler wrapper = Substitute.For<IIOPortHandler>();
            wrapper.ReadByte((ushort)port).Returns(_ => (byte)(original.ReadByte((ushort)port) + 0x10));
            dispatcher.ReplaceIOPortHandler(port, wrapper);
        }
        byte[] wrapped = [dispatcher.ReadByte(firstPort), dispatcher.ReadByte(secondPort)];
        foreach ((int port, IIOPortHandler original) in originals) {
            dispatcher.ReplaceIOPortHandler(port, original);
        }
        byte[] restored = [dispatcher.ReadByte(firstPort), dispatcher.ReadByte(secondPort)];

        // Assert
        wrapped.Should().Equal(0x11, 0x12);
        restored.Should().Equal(1, 2);
    }

    private static IOPortDispatcher CreateDispatcher(bool failOnUnhandledPort) {
        State state = new(CpuModel.INTEL_80386);
        ILogger logger = Substitute.For<ILogger>();
        return new IOPortDispatcher(new AddressReadWriteBreakpoints(), state, logger, failOnUnhandledPort);
    }
}