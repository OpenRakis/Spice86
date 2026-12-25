namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.VM.Breakpoint;

using Xunit;

/// <summary>
/// Runs a loop whose first instruction is overwritten, at the start of its fifth iteration,
/// through the write paths that skip user breakpoints.
/// </summary>
public sealed class UnmonitoredWriteToCodeTests : IDisposable {
    private const uint LoopStart = 0xF0003;
    private const uint LoopEnd = 0xF0005;
    private const byte IncAx = 0x40;
    private const byte IncBx = 0x43;
    private const byte IncDx = 0x42;
    private const int PatchedIteration = 5;

    private readonly string _programPath = Path.Join(Path.GetTempPath(), $"{Guid.NewGuid()}.bin");

    public UnmonitoredWriteToCodeTests() {
        byte[] program = new byte[0x10000];
        // F000:0000  mov cx,10 / inc ax / nop / loop 0003 / hlt
        new byte[] { 0xB9, 0x0A, 0x00, 0x40, 0x90, 0xE2, 0xFC, 0xF4 }.CopyTo(program, 0);
        // F000:FFF0  jmp F000:0000
        new byte[] { 0xEA, 0x00, 0x00, 0x00, 0xF0 }.CopyTo(program, 0xFFF0);
        File.WriteAllBytes(_programPath, program);
    }

    public void Dispose() => File.Delete(_programPath);

    [Fact]
    public void WriteRamReplacesCodeThatAlreadyRan() {
        State state = RunLoop(LoopEnd, memory => memory.WriteRam([IncBx], LoopStart));

        state.AX.Should().Be(5);
        state.BX.Should().Be(5);
    }

    [Fact]
    public void SneakilyWriteReplacesCodeThatAlreadyRan() {
        State state = RunLoop(LoopEnd, memory => memory.SneakilyWrite(LoopStart, IncBx));

        state.AX.Should().Be(5);
        state.BX.Should().Be(5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteReplacesTheInstructionTheCpuIsStoppedAt(bool monitored) {
        int hitsInPatchedIteration = 0;

        State state = RunLoop(LoopStart, memory => {
            if (monitored) {
                memory.UInt8[LoopStart] = IncBx;
            } else {
                memory.WriteRam([IncBx], LoopStart);
            }
        }, onHit: cpuState => {
            if (cpuState.AX + cpuState.BX == PatchedIteration - 1) {
                hitsInPatchedIteration++;
            }
        });

        state.AX.Should().Be(4);
        state.BX.Should().Be(6);
        hitsInPatchedIteration.Should().Be(1, "the replaced instruction is the same stop");
    }

    [Fact]
    public void WriteRamToCodeDoesNotTriggerMemoryBreakpoints() {
        int triggeredBefore = 0;
        int triggeredAfter = 0;
        int triggered = 0;

        RunLoop(LoopEnd, memory => {
            triggeredBefore = triggered;
            memory.WriteRam([IncBx], LoopStart);
            triggeredAfter = triggered;
        }, arrange: machine => {
            AddressBreakPoint userBreakpoint = new(BreakPointType.MEMORY_ACCESS, LoopStart,
                (_, _) => triggered++, false);
            machine.EmulatorBreakpointsManager.ToggleBreakPoint(userBreakpoint, true);
        });

        triggeredAfter.Should().Be(triggeredBefore);
    }

    [Fact]
    public void WriteRamFromAWriteBreakpointKeepsTheMonitoredValue() {
        byte valueAfterWriteRam = 0;

        RunLoop(LoopEnd, memory => memory.UInt8[0x500] = 0x12, arrange: machine => {
            AddressBreakPoint userBreakpoint = new(BreakPointType.MEMORY_WRITE, 0x500, (_, _) => {
                machine.Memory.WriteRam([0x34], 0x600);
                valueAfterWriteRam = machine.Memory.CurrentlyWritingByte;
            }, false);
            machine.EmulatorBreakpointsManager.ToggleBreakPoint(userBreakpoint, true);
        });

        valueAfterWriteRam.Should().Be(0x12);
    }

    [Fact]
    public void WriteRamFromAWriteBreakpointOnTheSameCodeTriggersItOnce() {
        EmulatorBreakpointsManager? breakpoints = null;
        int triggered = 0;

        State state = RunLoop(LoopEnd, memory => {
            // Added after the code ran, so the breakpoints that WriteRam removes come before this one.
            breakpoints?.ToggleBreakPoint(new AddressBreakPoint(BreakPointType.MEMORY_WRITE, LoopStart, (_, _) => {
                triggered++;
                memory.WriteRam([IncDx], LoopStart);
            }, false), true);
            memory.UInt8[LoopStart] = IncBx;
        }, arrange: machine => breakpoints = machine.EmulatorBreakpointsManager);

        triggered.Should().Be(1);
        (state.AX, state.BX, state.DX).Should().Be((5, 5, 0), "the monitored write ends last");
    }

    [Fact]
    public void WriteRamToCodeDoesNotReadTheDeviceThatHoldsIt() {
        // A read of a device can change it: a read of VGA memory loads the latches that a write can store.
        int reads = 0;

        State state = RunLoop(LoopEnd, memory => {
            CountingDevice device = new(IncAx);
            memory.RegisterMapping(LoopStart, 1, device);
            memory.WriteRam([IncBx], LoopStart);
            reads = device.Reads;
        });

        reads.Should().Be(0);
        state.BX.Should().Be(5);
    }

    private sealed class CountingDevice(byte value) : IMemoryDevice {
        private byte _value = value;

        public int Reads { get; private set; }

        public uint Size => 1;

        public byte Read(uint address) {
            Reads++;
            return _value;
        }

        public void Write(uint address, byte value) => _value = value;

        public IList<byte> GetSlice(int address, int length) => [_value];
    }

    private State RunLoop(uint patchAddress, Action<IMemory> patch, Action<Machine>? arrange = null,
        Action<State>? onHit = null) {
        using Spice86Creator creator = new(_programPath);
        using Spice86DependencyInjection spice86 = creator.Create();
        Machine machine = spice86.Machine;
        arrange?.Invoke(machine);
        int hits = 0;
        machine.EmulatorBreakpointsManager.ToggleBreakPoint(new AddressBreakPoint(
            BreakPointType.CPU_EXECUTION_ADDRESS, patchAddress, (_, _) => {
                onHit?.Invoke(machine.CpuState);
                hits++;
                if (hits == PatchedIteration) {
                    patch(machine.Memory);
                }
            }, false), true);

        spice86.ProgramExecutor.Run();

        return machine.CpuState;
    }
}
