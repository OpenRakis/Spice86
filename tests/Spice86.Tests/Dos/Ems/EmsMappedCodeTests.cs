namespace Spice86.Tests.Dos.Ems;

using FluentAssertions;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.InterruptHandlers.Dos.Ems;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.VM.Breakpoint;
using Spice86.Tests.Utility;

using Xunit;

/// <summary>
/// Runs a program that calls the start of the EMS page frame with logical page 0, 1 and 0 mapped there in turn.
/// The code in page 0 counts in SI, and the code in page 1 counts in DI.
/// </summary>
public sealed class EmsMappedCodeTests : IDisposable {
    private const uint PageFrame = 0xE0000;
    private const int ComOffset = 0x100;
    private const int MapTable = 0x200;

    // The program writes a byte at these addresses of the page frame when it gets to each point.
    private const byte Saved = 0;
    private const byte BeforeSwitch = 1;
    private const byte AfterSwitch = 2;
    private const uint Markers = PageFrame + ExpandedMemoryManager.EmmPageSize;

    private static readonly byte[] MapPage0 = [0xB8, 0x00, 0x44, 0xBB, 0x00, 0x00, 0xCD, 0x67];
    private static readonly byte[] MapPage1 = [0xB8, 0x00, 0x44, 0xBB, 0x01, 0x00, 0xCD, 0x67];
    private static readonly byte[] CallPageFrame = [0x9A, 0x00, 0x00, 0x00, 0xE0];
    private static readonly byte[] SavePageMap = [0xB4, 0x47, 0xCD, 0x67];
    private static readonly byte[] RestorePageMap = [0xB4, 0x48, 0xCD, 0x67];
    private static readonly byte[] Nop = [0x90];

    private static readonly byte[] MapPage1WithATable = [
        0x56, 0x1E, 0x0E, 0x1F,       // push si / push ds / push cs / pop ds
        0xBE, 0x00, 0x02,             // mov si,MapTable
        0xB9, 0x01, 0x00,             // mov cx,1
        0xB8, 0x00, 0x50, 0xCD, 0x67, // mov ax,5000h / int 67h
        0x1F, 0x5E                    // pop ds / pop si
    ];

    private readonly TempFile _directory = new("ems-mapped-code");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void MappingAnotherPageReplacesTheCodeInThePageFrame() {
        State state = Run(Nop, MapPage1);

        (state.SI, state.DI).Should().Be((2, 1));
    }

    [Fact]
    public void MappingSeveralPagesReplacesTheCodeInThePageFrame() {
        State state = Run(Nop, MapPage1WithATable);

        (state.SI, state.DI).Should().Be((2, 1));
    }

    [Fact]
    public void RestoringThePageMapReplacesTheCodeInThePageFrame() {
        State state = Run(SavePageMap, RestorePageMap);

        (state.SI, state.DI).Should().Be((2, 1));
    }

    [Fact]
    public void RestoringTheDriverStateReplacesTheCodeInThePageFrame() {
        EmsState? captured = null;

        State state = Run(Nop, Nop, machine => {
            ExpandedMemoryManager ems = machine.Dos.Ems ?? throw new InvalidOperationException("EMS is off.");
            OnMarker(machine, Saved, () => captured = ems.CaptureState());
            OnMarker(machine, BeforeSwitch,
                () => ems.RestoreState(captured ?? throw new InvalidOperationException("Nothing was captured.")));
        });

        (state.SI, state.DI).Should().Be((2, 1));
    }

    [Fact]
    public void MappingAnotherPageDoesNotTriggerWriteBreakpoints() {
        int triggered = 0;
        int triggeredBefore = 0;
        int triggeredAfter = 0;

        Run(Nop, MapPage1, machine => {
            machine.EmulatorBreakpointsManager.ToggleBreakPoint(new AddressBreakPoint(
                BreakPointType.MEMORY_WRITE, PageFrame, (_, _) => triggered++, false), true);
            OnMarker(machine, BeforeSwitch, () => triggeredBefore = triggered);
            OnMarker(machine, AfterSwitch, () => triggeredAfter = triggered);
        });

        triggeredBefore.Should().BeGreaterThan(0, "the program wrote the code of both pages");
        triggeredAfter.Should().Be(triggeredBefore);
    }

    private static void OnMarker(Machine machine, byte marker, Action action) {
        machine.EmulatorBreakpointsManager.ToggleBreakPoint(new AddressBreakPoint(
            BreakPointType.MEMORY_WRITE, Markers + marker, (_, _) => action(), true), true);
    }

    // mov byte es:[4000h + marker],1
    private static byte[] Mark(byte marker) => [0x26, 0xC6, 0x06, marker, 0x40, 0x01];

    /// <summary>
    /// Runs the program with <paramref name="save"/> while page 1 is mapped, and with <paramref name="switchToPage1"/>
    /// after the first call.
    /// </summary>
    private State Run(byte[] save, byte[] switchToPage1, Action<Machine>? arrange = null) {
        byte[] code = [
            0xB8, 0x00, 0x30, 0x8E, 0xD0, 0xBC, 0x00, 0x10,             // ss:sp = 3000:1000
            0xB4, 0x43, 0xBB, 0x02, 0x00, 0xCD, 0x67,                   // allocate two pages, handle in dx
            0xB8, 0x00, 0xE0, 0x8E, 0xC0,                               // es = E000
            .. MapPage0, 0x26, 0xC7, 0x06, 0x00, 0x00, 0x46, 0xCB,      // page 0: inc si / retf
            .. MapPage1, 0x26, 0xC7, 0x06, 0x00, 0x00, 0x47, 0xCB,      // page 1: inc di / retf
            .. save, .. Mark(Saved),
            .. MapPage0, 0x31, 0xF6, 0x31, 0xFF,                        // si = di = 0
            .. CallPageFrame,
            .. Mark(BeforeSwitch), .. switchToPage1, .. Mark(AfterSwitch),
            .. CallPageFrame,
            .. MapPage0, .. CallPageFrame,
            0xF4
        ];
        byte[] program = new byte[MapTable - ComOffset + 4];
        code.CopyTo(program, 0);
        program[MapTable - ComOffset] = 1; // logical page 1 at physical page 0
        string programPath = _directory.CreateFile("PAGES.COM", program);

        using Spice86Creator creator = new(programPath, installInterruptVectors: true, enableEms: true,
            cDrive: _directory.Path);
        using Spice86DependencyInjection spice86 = creator.Create();
        arrange?.Invoke(spice86.Machine);
        spice86.ProgramExecutor.Run();
        return spice86.Machine.CpuState;
    }
}
