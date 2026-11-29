namespace Spice86.Tests.AsmFixtures;

using FluentAssertions;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.Input.Mouse;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.Devices.Sound.Blaster;
using Spice86.Core.Emulator.InterruptHandlers.VGA;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Core.Emulator.VM.Input.Recording;
using Spice86.Shared.Emulator.VM.Breakpoint;
using Spice86.Core.CLI;
using Spice86.Shared.Emulator.Keyboard;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.Mouse;
using Spice86.ViewModels.Services;

/// <summary>One method per fixture scenario. Every call returns a new fixture, so per-run state stays private.</summary>
internal static class AsmFixtureCatalog {
    /// <summary>Runs 8087 startup detection and control-word load, store and reset checks.</summary>
    public static AsmFixture FpuInit() {
        return ResultFixture(new AsmRunSettings { BinName = "fpuinit", MaxCycles = 1000 }, result => {
            result.Memory.UInt16[0x1000, 0x604].Should().Be(0x600D);
            result.Memory.UInt16[0x1000, 0x606].Should().Be(1);
        });
    }

    /// <summary>Runs byte-string and word writes to mapped ROM without changing its contents.</summary>
    public static AsmFixture RomWrite() {
        byte[] originalRom = [];
        AsmRunSettings settings = new() {
            BinName = "romwrite",
            MaxCycles = 1000,
            ConfigureMachine = machine => {
                VgaRom rom = new(NullLogger.Instance);
                originalRom = machine.Memory.ReadRam(rom.Size, VgaRom.Segment << 4);
            }
        };
        return ResultFixture(settings, result => {
            result.Memory.ReadRam((uint)originalRom.Length, VgaRom.Segment << 4).Should().Equal(originalRom);
            result.Memory.UInt16[0xF000, 0x60C].Should().Be(0x0104);
            result.Memory.UInt16[0xF000, 0x60E].Should().Be(0x9194);
            result.Memory.UInt16[0xF000, 0x608].Should().Be(0);
            result.Memory.UInt16[0xF000, 0x610].Should().Be(0x1000);
            result.Memory.UInt16[0xF000, 0x612].Should().Be(0xB800);
            result.Memory.UInt16[0xF000, 0x604].Should().Be(0x600D);
        });
    }

    /// <summary>Runs synthetic Flashback-style unchained scanout or standard BIOS mode 13h.</summary>
    public static AsmFixture FlashbackVideo(bool unchained) {
        return FlashbackVideo(unchained, 0, false, true);
    }

    /// <summary>Runs a Flashback-style page with logical panning and an optional split below its first row.</summary>
    public static AsmFixture FlashbackVideoPanning(byte panning, bool splitScreen, bool alternatePage) {
        return FlashbackVideo(true, panning, splitScreen, !alternatePage);
    }

    private static AsmFixture FlashbackVideo(bool unchained, byte panning, bool splitScreen, bool mainPage) {
        string binName = unchained ? "flashback_video" : "flashback_mode13";
        return ResultFixture(new AsmRunSettings {
            BinName = binName,
            InstallInterruptVectors = true,
            MaxCycles = 2000000,
            RenderingMode = RenderingMode.Sync,
            AsmHandlersSegment = 0xD000,
            ConfigureMachine = machine => {
                machine.Memory.UInt8[0, 0x0500] = panning;
                machine.Memory.UInt8[0, 0x0501] = splitScreen ? (byte)0x01 : (byte)0x41;
                machine.Memory.UInt8[0, 0x0502] = splitScreen ? (byte)0x01 : (byte)0xFF;
                machine.Memory.UInt8[0, 0x0503] = mainPage ? (byte)0x3A : (byte)0;
                machine.Memory.UInt8[0, 0x0504] = splitScreen ? (byte)0x2E : (byte)0x3E;
            }
        }, result => {
            uint[] frame = result.CaptureVideoFrame();
            int width = unchained ? 256 : 320;
            int height = unchained ? 224 : 200;
            result.VideoRenderer.Width.Should().Be(width);
            result.VideoRenderer.Height.Should().Be(height);
            frame.Length.Should().Be(width * height);
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    int index = y + x;
                    if (unchained) {
                        int pan = (panning & 7) / 2;
                        int sourceRow = y;
                        int pageOffset = mainPage ? 1 : 65;
                        if (splitScreen && y > 0) {
                            sourceRow = y - 1;
                            pan = 0;
                            pageOffset = 65;
                        }
                        int sourcePixel = x + pan;
                        index = sourceRow + sourcePixel / 256 + sourcePixel % 256 / 4
                            + pageOffset + (1 << (sourcePixel & 3));
                    }
                    uint color = result.VideoState.DacRegisters.PaletteMap[(byte)index];
                    frame[y * width + x].Should().Be(color, $"pixel ({x}, {y})");
                }
            }
        });
    }

    /// <summary>Selects the unobserved arm of a speculative fixture, selector byte 0000:0500 = 1.</summary>
    public static readonly Action<Machine> SelectUnobservedArm = machine => machine.Memory.UInt8[0, 0x0500] = 0x01;

    /// <summary>Runs the bin and checks RAM from linear 0 against its recorded memory dump.</summary>
    public static AsmFixture Dump(string binName) {
        return MemoryFixture(new AsmRunSettings { BinName = binName }, ReadMemoryDump(binName));
    }

    /// <summary>Runs bitwise: the recorded dump patched with the four dosbox values.</summary>
    public static AsmFixture Bitwise() {
        byte[] expectedMemory = ReadMemoryDump("bitwise");
        // dosbox values
        expectedMemory[0x9F] = 0x12;
        expectedMemory[0x9D] = 0x12;
        expectedMemory[0x9B] = 0x12;
        expectedMemory[0x99] = 0x12;
        return MemoryFixture(new AsmRunSettings { BinName = "bitwise" }, expectedMemory);
    }

    /// <summary>Runs control: the recorded dump patched with the dosbox value at 0x1.</summary>
    public static AsmFixture Control() {
        byte[] expectedMemory = ReadMemoryDump("control");
        // dosbox value
        expectedMemory[0x1] = 0x78;
        return MemoryFixture(new AsmRunSettings { BinName = "control" }, expectedMemory);
    }

    /// <summary>Runs mul: the recorded dump patched with the 15 dosbox values.</summary>
    public static AsmFixture Mul() {
        byte[] expectedMemory = ReadMemoryDump("mul");
        // dosbox values
        expectedMemory[0xA2] = 0x86;
        expectedMemory[0x9E] = 0x46;
        expectedMemory[0x9C] = 0x87;
        expectedMemory[0x9A] = 0x83;
        expectedMemory[0x98] = 0x82;
        expectedMemory[0x96] = 0x86;
        expectedMemory[0x92] = 0x46;
        expectedMemory[0x73] = 0x2;
        expectedMemory[0xAA] = 0x42;
        expectedMemory[0xAE] = 0x2;
        expectedMemory[0xB0] = 0x3;
        expectedMemory[0xB2] = 0x2;
        expectedMemory[0xB4] = 0x3;
        expectedMemory[0xB6] = 0x42;
        expectedMemory[0xBA] = 0x2;
        return MemoryFixture(new AsmRunSettings { BinName = "mul" }, expectedMemory);
    }

    /// <summary>Runs div2: the quotient, remainder and divisor words the program stored.</summary>
    public static AsmFixture Div2() {
        byte[] expectedMemory = new byte[6];
        expectedMemory[0x00] = 0x3D; // quotient low  (AX = 0x8F3D)
        expectedMemory[0x01] = 0x8F; // quotient high
        expectedMemory[0x02] = 0x89; // remainder low (DX = 0x9089)
        expectedMemory[0x03] = 0x90; // remainder high
        expectedMemory[0x04] = 0xC3; // divisor low   (CX = 0xE4C3)
        expectedMemory[0x05] = 0xE4; // divisor high
        return MemoryFixture(new AsmRunSettings { BinName = "div2" }, expectedMemory);
    }

    /// <summary>Runs jmpmov: the far jump target word it stored.</summary>
    public static AsmFixture JmpMov() {
        // 0x4001 in little endian
        byte[] expectedMemory = [0x01, 0x40];
        return MemoryFixture(new AsmRunSettings { BinName = "jmpmov" }, expectedMemory);
    }

    /// <summary>Runs returnedterminator: the four words pushed onto the stack.</summary>
    public static AsmFixture ReturnedTerminator() {
        byte[] expectedMemory = new byte[8];
        expectedMemory[0x04] = 0x22;
        expectedMemory[0x05] = 0x22;
        expectedMemory[0x06] = 0x11;
        expectedMemory[0x07] = 0x11;
        return MemoryFixture(new AsmRunSettings { BinName = "returnedterminator", MaxCycles = 1000 }, expectedMemory);
    }

    /// <summary>Runs lockprefix: three invalid LOCK uses fire INT 6, three valid ones complete.</summary>
    public static AsmFixture LockPrefix() {
        return ResultFixture(new AsmRunSettings { BinName = "lockprefix" }, result => {
            // [0x0000] = invalid_lock_count: LOCK MOV [mem], LOCK ADD reg, LOCK INC reg
            result.Memory.UInt16[0, 0x0000].Should().Be(3, "lockprefix: three invalid LOCK uses should each trigger INT 6");
            // [0x0002] = valid_lock_count: set to 3 after the three valid tests complete
            result.Memory.UInt16[0, 0x0002].Should().Be(3, "lockprefix: three valid LOCK uses should complete without triggering INT 6");
        });
    }

    /// <summary>Runs selfmodifyvalue: the immediate the program overwrote in memory.</summary>
    public static AsmFixture SelfModifyValue() {
        byte[] expectedMemory = new byte[4];
        expectedMemory[0x00] = 0x0a;
        expectedMemory[0x01] = 0x00;
        expectedMemory[0x02] = 0xff;
        expectedMemory[0x03] = 0xff;
        return MemoryFixture(new AsmRunSettings { BinName = "selfmodifyvalue" }, expectedMemory);
    }

    /// <summary>Runs selfmodifyinstructions: the counters the program left in memory.</summary>
    public static AsmFixture SelfModifyInstructions() {
        byte[] expectedMemory = new byte[6];
        expectedMemory[0x00] = 0x03;
        expectedMemory[0x01] = 0x00;
        expectedMemory[0x02] = 0x02;
        expectedMemory[0x03] = 0x00;
        expectedMemory[0x04] = 0x01;
        expectedMemory[0x05] = 0x00;
        return MemoryFixture(new AsmRunSettings { BinName = "selfmodifyinstructions" }, expectedMemory)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SelfModifyInstructions);
    }

    /// <summary>Runs selfmodifyrep: the 0x21 bytes of the rep-patched buffer.</summary>
    public static AsmFixture SelfModifyRep() {
        byte[] expectedMemory = new byte[0x21];
        for (int i = 0; i < 8; i++) {
            expectedMemory[i] = 0xAB;
        }
        expectedMemory[0x20] = 0x02;
        return MemoryFixture(new AsmRunSettings { BinName = "selfmodifyrep" }, expectedMemory)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SelfModifyRep);
    }

    /// <summary>Runs selfmodifyterminator: the stack holds both the first-pass and the patched marker.</summary>
    public static AsmFixture SelfModifyTerminator() {
        // Expected stack memory: 42 00 FF FF
        // First push: AX=0xFFFF (first pass marker)
        // Second push: AX=0x0042 (after patch, at 'done' label)
        byte[] expectedMemory = [0x42, 0x00, 0xFF, 0xFF];
        return MemoryFixture(new AsmRunSettings { BinName = "selfmodifyterminator" }, expectedMemory);
    }

    /// <summary>Runs selfmodifyje: the patched immediate landed in AX and the loop ran once more.</summary>
    public static AsmFixture SelfModifyJe() {
        return ResultFixture(new AsmRunSettings { BinName = "selfmodifyje" }, result => {
            result.Memory.UInt16[0xF000, 0x604].Should().Be(5678, "selfmodifyje: mov ax, 1234 was patched to mov ax, 5678");
            result.Memory.UInt16[0xF000, 0x608].Should().Be(1, "selfmodifyje: CX is 1 after the patched comparison ends the loop");
        });
    }

    /// <summary>Runs selfmodifycall: the counter was bumped once and the stack is back where start set it.</summary>
    public static AsmFixture SelfModifyCall() {
        return ResultFixture(new AsmRunSettings { BinName = "selfmodifycall" }, result => {
            ushort counterSegment = result.Memory.UInt16[0, 0x610];
            ushort counterOffset = result.Memory.UInt16[0, 0x612];
            result.Memory.UInt8[counterSegment, counterOffset].Should().Be(1, "selfmodifycall: the counter byte was incremented once");
            result.Memory.UInt16[0, 0x602].Should().Be(0, "selfmodifycall: start sets SS to 0");
            result.Memory.UInt16[0, 0x600].Should().Be(0x0100, "selfmodifycall: start sets SP to 0x0100");
        });
    }

    /// <summary>Runs externalint: the timer interrupt handler counted one tick.</summary>
    public static AsmFixture ExternalInt() {
        byte[] expectedMemory = new byte[6];
        expectedMemory[0x00] = 0x01;
        AsmRunSettings settings = new() {
            BinName = "externalint",
            MaxCycles = 0xFFFFFFF,
        };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs tickwait: the function waiting for a timer tick returned once the IRQ 0 handler counted
    /// one.</summary>
    public static AsmFixture TickWait() {
        AsmRunSettings settings = new() {
            BinName = "tickwait",
            MaxCycles = 0xFFFFFFF,
        };
        return ResultFixture(settings, result => {
            result.Memory.UInt8[0, 0x0000].Should().BeGreaterThan(0, "tickwait: the IRQ 0 handler counted a tick");
            result.Memory.UInt8[0, 0x0001].Should().Be(1, "tickwait: the wait loop ended and the function returned");
        });
    }

    /// <summary>Runs irqpending with IRQ 0 and IRQ 1 pending: both were taken at the one instruction boundary
    /// where popf enabled interrupts.</summary>
    public static AsmFixture IrqPending() {
        AsmRunSettings settings = new() {
            BinName = "irqpending",
            ConfigureMachine = machine => {
                machine.DualPic.ActivateIrq(0);
                machine.DualPic.ActivateIrq(1);
            }
        };
        return ResultFixture(settings, result => {
            result.Memory.UInt8[0, 0x0002].Should().Be(2, "irqpending: both pending IRQs were taken between popf and cli");
            result.Memory.UInt8[0, 0x0000].Should().Be(10, "irqpending: the loop ran all its passes");
        });
    }

    /// <summary>Runs stipending: both tick counters advanced while interrupts were pending.</summary>
    public static AsmFixture StiPending() {
        byte[] expectedMemory = new byte[2];
        expectedMemory[0x00] = 0x01;
        expectedMemory[0x01] = 0x01;
        AsmRunSettings settings = new() {
            BinName = "stipending",
            MaxCycles = 0xFFFFFFF,
        };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs hlt: the run ends at the first HLT, so the IRQ0 handler never ran and the program
    /// stored nothing after the HLT.</summary>
    public static AsmFixture Hlt() {
        AsmRunSettings settings = new() {
            BinName = "hlt"
        };
        return ResultFixture(settings, result => {
            result.Memory.UInt8[0, 0x0002].Should().Be(0xAA, "hlt: the program reached the wait marker before the HLT");
        }).WithEngineAssertions((_, machine) =>
            machine.CpuState.DX.Should().Be(0, "hlt: the run ended at the HLT, so the IRQ0 handler never ran"));
    }

    /// <summary>Runs hlt with the real-hardware HLT: the STI; HLT pair waits for the timer tick, the IRQ0
    /// handler sets DX to 1, and the program stores it after resuming past the HLT.</summary>
    public static AsmFixture HltWaitsForHardwareInterrupt() {
        AsmRunSettings settings = new() {
            BinName = "hlt",
            HltStopsEmulation = false
        };
        return ResultFixture(settings, result => {
            result.Memory.UInt8[0, 0x0002].Should().Be(0xAA, "hlt wait: the program reached the wait marker before the HLT");
            result.Memory.UInt8[0, 0x0000].Should().Be(1, "hlt wait: the program stored DX after resuming past the HLT");
        }).WithEngineAssertions((_, machine) =>
            machine.CpuState.DX.Should().Be(1, "hlt wait: the IRQ0 handler ran while the CPU was halted"));
    }

    /// <summary>Runs hltmask: every PIC line is masked, so the HLT waits forever; the run ends only when
    /// the CPU cycle breakpoint fires while the CPU is halted.</summary>
    public static AsmFixture HltCycleBreakpointWhileHalted() {
        byte[] expectedMemory = new byte[3];
        expectedMemory[0x00] = 0x5C;
        expectedMemory[0x02] = 0xAA;
        AsmRunSettings settings = new() {
            BinName = "hltmask",
            HltStopsEmulation = false,
            ConfigureMachine = machine => machine.EmulatorBreakpointsManager.ToggleBreakPoint(
                new AddressBreakPoint(BreakPointType.CPU_CYCLES, HaltedCycleBreakpoint,
                    (_, _) => {
                        machine.Memory.UInt8[0, 0x0000] = 0x5C;
                        machine.CpuState.IsRunning = false;
                    }, true), true)
        };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>CPU cycle count at which the hltmask breakpoint fires, while the CPU is halted at the HLT.</summary>
    private const long HaltedCycleBreakpoint = 1000;

    /// <summary>Runs ioports: every IN/OUT/INS/OUTS form reads back through a latch port.</summary>
    public static AsmFixture IoPorts() {
        byte[] expectedMemory = [
            0x5A, 0x00, 0x5A, 0xA5, 0x78, 0x56, 0x34, 0x12,
            0xC3, 0x00, 0xC3, 0x3C, 0x21, 0x43, 0x65, 0x87,
            0x11, 0x00, 0x1A, 0x2B, 0x0A, 0x0B, 0x0C, 0x0D,
            0xEE, 0xEE, 0xEE, 0xEE, 0x9A, 0x00, 0xA6, 0xB7,
            0xC4, 0xD3, 0xE2, 0xF1, 0x03,
        ];
        AsmRunSettings settings = new() {
            BinName = "ioports",
            MaxCycles = 10000,
            FailOnUnhandledPort = true,
            ConfigureMachine = machine => new LatchIoPortHandler(machine.CpuState, Substitute.For<ILogger>(), machine.IoPortDispatcher, 0xE0)
        };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs device_operations: safe CMOS/PIT/VGA/OPL port sequences record deterministic device state
    /// (register contents, PIT read-back status, palette entries), and hazardous neighbours record a CMOS
    /// read across an unrelated port, a memory access and a call that reselects the chip. The 0x388 handler
    /// is replaced by a latch, so that OPL pair must stay single-port while the 0x38A alias pair combines.</summary>
    public static AsmFixture DeviceOperations() {
        byte[] expectedMemory = [
            0x02, 0x45, 0x02, 0x02, 0x45, 0x34, 0x36, 0x01,
            0x02, 0x03, 0x3F, 0x0F, 0x40, 0x20, 0xC0,
        ];
        AsmRunSettings settings = new() {
            BinName = "device_operations",
            MaxCycles = 10000,
            OplMode = OplMode.Opl3,
            ConfigureMachine = machine => new LatchIoPortHandler(machine.CpuState, Substitute.For<ILogger>(), machine.IoPortDispatcher, 0x388)
        };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs flagconditions: each conditional jump case records 1 when taken and 2 when not, each value case
    /// records its value, once per input pair; the region holds pass p at offset 0x40 * p.</summary>
    public static AsmFixture FlagConditions() {
        byte[] expectedMemory = [
            0x01, 0x02, 0x02, 0x01, 0x01, 0x02, 0x01, 0x02,
            0x01, 0x02, 0x01, 0x01, 0x01, 0x02, 0x02, 0x01,
            0x01, 0x01, 0x02, 0x02, 0x01, 0x02, 0x01, 0x01,
            0x01, 0x01, 0x02, 0x01, 0x01, 0x02, 0x01, 0x02,
            0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01,
            0x01, 0x02, 0x01, 0x01, 0x00, 0x02, 0x03, 0x00,
            0xFF, 0xFF, 0x02, 0x00, 0x01, 0x00, 0xFF, 0xFF,
            0x03, 0x00, 0x06, 0x00, 0x03, 0x07, 0x09, 0x04,

            0x02, 0x01, 0x01, 0x02, 0x01, 0x02, 0x02, 0x01,
            0x01, 0x02, 0x02, 0x02, 0x02, 0x01, 0x02, 0x02,
            0x02, 0x02, 0x01, 0x01, 0x02, 0x02, 0x01, 0x02,
            0x02, 0x02, 0x01, 0x02, 0x00, 0x02, 0x01, 0x02,
            0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02,
            0x02, 0x02, 0x00, 0x02, 0x01, 0x01, 0x04, 0x00,
            0x00, 0x00, 0x03, 0x00, 0x01, 0x00, 0xFE, 0xFF,
            0x02, 0x00, 0x07, 0x00, 0x04, 0x07, 0x09, 0x03,

            0x02, 0x01, 0x02, 0x01, 0x02, 0x01, 0x01, 0x02,
            0x01, 0x02, 0x01, 0x01, 0x01, 0x01, 0x01, 0x02,
            0x02, 0x02, 0x02, 0x02, 0x02, 0x01, 0x02, 0x02,
            0x02, 0x02, 0x02, 0x02, 0x00, 0x01, 0x01, 0x01,
            0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02,
            0x02, 0x01, 0x01, 0x01, 0x00, 0x01, 0x01, 0x80,
            0xFF, 0x7F, 0x01, 0x80, 0x00, 0x00, 0x00, 0x80,
            0x01, 0x80, 0x05, 0x01, 0x02, 0x07, 0x09, 0x02,

            0x01, 0x02, 0x02, 0x01, 0x01, 0x02, 0x02, 0x01,
            0x02, 0x01, 0x01, 0x02, 0x01, 0x02, 0x02, 0x01,
            0x01, 0x01, 0x02, 0x02, 0x01, 0x02, 0x01, 0x01,
            0x01, 0x01, 0x02, 0x01, 0x01, 0x01, 0x02, 0x01,
            0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01,
            0x01, 0x02, 0x01, 0x01, 0x00, 0x02, 0x01, 0x80,
            0x01, 0x80, 0x02, 0x00, 0xFF, 0x7F, 0xFF, 0xFF,
            0x01, 0x80, 0x06, 0x00, 0x03, 0x07, 0x09, 0x01,
        ];
        AsmRunSettings settings = new() {
            BinName = "flagconditions",
            EnableSpeculativeCfgExploration = false
        };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs the interior-entry IRQ fixture: all three phases finish without an IRQ seeing a broken stack.</summary>
    public static AsmFixture InteriorEntry() {
        AsmRunSettings settings = new() {
            BinName = "interior_entry",
            MaxCycles = 100000,
        };
        return ResultFixture(settings, AssertInteriorEntryCompleted)
            .WithEngineAssertions(AsmScenarioEngineAssertions.InteriorEntry);
    }

    /// <summary>Runs interrupt_handler_changes_register: a timer handler writes AX through a call that
    /// keeps it, and the main loop stores it once it sees it.</summary>
    public static AsmFixture InterruptHandlerChangesRegister() {
        AsmRunSettings settings = new() {
            BinName = "interrupt_handler_changes_register",
            MaxCycles = 0x400000,
        };
        return ResultFixture(settings, AssertInterruptHandlerChangesRegisterCompleted);
    }

    /// <summary>Runs interrupt_handler_chain_preserves_ax: a chained timer handler must restore AX before
    /// jumping to the previous handler.</summary>
    public static AsmFixture InterruptHandlerChainPreservesAx() {
        AsmRunSettings settings = new() {
            BinName = "interrupt_handler_chain_preserves_ax",
            MaxCycles = 0x400000,
        };
        return ResultFixture(settings, AssertInterruptHandlerChainPreservesAxCompleted);
    }

    /// <summary>Unmasks IRQ 12 and posts a mouse move so the machine raises IRQ 12 while the
    /// program waits; the delivery runs the int 74h stub and its user-routine callbacks.</summary>
    private static void RaiseMouseIrq12(Machine machine) {
        machine.DualPic.SetIrqMask(12, false);
        machine.InputEventHub.PostMouseMoveEvent(new MouseMoveEventArgs(1, 1));
        machine.InputEventHub.ProcessAllPendingInputEvents();
    }

    /// <summary>Runs mouse_irq12 with no user routine registered: IRQ 12 is delivered during the
    /// wait loop, the driver's before/after callbacks take their no-routine path, and the word the
    /// registered routine would have written stays 0.</summary>
    public static AsmFixture MouseIrq12NoRoutine() {
        AsmRunSettings settings = new() {
            BinName = "mouse_irq12",
            MaxCycles = 0x400000,
            InstallInterruptVectors = true,
            // The program is a BIOS image at F000: the BIOS handlers go to D000 so the
            // installed stubs do not overwrite it.
            AsmHandlersSegment = 0xD000,
            ConfigureMachine = RaiseMouseIrq12
        };
        return ResultFixture(settings, result => {
            result.Memory.UInt16[0x20080].Should().Be(0,
                "no user routine is registered, so nothing writes the result word");
        });
    }

    /// <summary>Runs cc_irq_delivered_flags with the frame_reader handler installed at int 74h:
    /// the IRQ 12 delivery pushes the interrupted code's FLAGS image, the handler reads it through
    /// [bp+6] and stores CF|ZF. The flag pattern was dead work generated code would drop while no
    /// event check reads the flags.</summary>
    public static AsmFixture IrqDeliveredFlags() {
        AsmRunSettings settings = new() {
            BinName = "cc_irq_delivered_flags",
            MaxCycles = 0x400000,
            InstallInterruptVectors = true,
            AsmHandlersSegment = 0xD000,
            ConfigureMachine = RaiseMouseIrq12
        };
        return ResultFixture(settings, result => {
            result.Memory.UInt16[0x20080].Should().Be(0x0041,
                "the delivered FLAGS image carries the interrupted code's CF and ZF");
        });
    }

    /// <summary>Runs cc_irq_delivered_flags with the flag_patcher handler installed at int 74h:
    /// the handler sets CF in the pushed FLAGS image its iret restores, and the interrupted code's
    /// post-delivery jc reads the patched carry.</summary>
    public static AsmFixture IrqDeliveredFlagsPatch() {
        AsmRunSettings settings = new() {
            BinName = "cc_irq_delivered_flags",
            ScenarioName = "cc_irq_delivered_flags.patch",
            MaxCycles = 0x400000,
            InstallInterruptVectors = true,
            AsmHandlersSegment = 0xD000,
            ConfigureMachine = machine => {
                machine.Memory.UInt8[0, 0x0500] = 0x02;
                RaiseMouseIrq12(machine);
            }
        };
        return ResultFixture(settings, result => {
            result.Memory.UInt16[0x20084].Should().Be(1,
                "the patched CF in the restored FLAGS image took the interrupted code's carry arm");
        });
    }

    /// <summary>Runs cc_irq_delivered_flags with the flag_branch handler installed at int 74h:
    /// the handler's entry jnc reads the delivered CF and stores which arm it took.</summary>
    public static AsmFixture IrqDeliveredFlagsBranch() {
        AsmRunSettings settings = new() {
            BinName = "cc_irq_delivered_flags",
            ScenarioName = "cc_irq_delivered_flags.branch",
            MaxCycles = 0x400000,
            InstallInterruptVectors = true,
            AsmHandlersSegment = 0xD000,
            ConfigureMachine = machine => {
                machine.Memory.UInt8[0, 0x0500] = 0x01;
                RaiseMouseIrq12(machine);
            }
        };
        return ResultFixture(settings, result => {
            result.Memory.UInt16[0x20082].Should().Be(1,
                "the handler's entry jnc took the carry-set arm of the delivered FLAGS");
        });
    }

    /// <summary>Runs mouse_irq12 with the routine registered through INT 33h AX=000Ch before the
    /// wait loop: the IRQ 12 delivery calls it through the stub's patched far call and it stores
    /// 0xCAFE. The registration makes the callback contracts stay Unknown.</summary>
    public static AsmFixture MouseIrq12RegisteredRoutine() {
        AsmRunSettings settings = new() {
            BinName = "mouse_irq12",
            ScenarioName = "mouse_irq12.registered",
            MaxCycles = 0x400000,
            InstallInterruptVectors = true,
            AsmHandlersSegment = 0xD000,
            ConfigureMachine = machine => {
                machine.Memory.UInt8[0, 0x0500] = 0x01;
                RaiseMouseIrq12(machine);
            }
        };
        return ResultFixture(settings, result => {
            result.Memory.UInt16[0x20080].Should().Be(0xCAFE,
                "the registered routine ran when IRQ 12 was delivered and stored its marker");
        });
    }

    /// <summary>Runs cc_irq_delivered_flags with the delivery_counter handler installed at int 74h:
    /// the program does sti right before a wait hlt; the delivery the hlt takes counts one, then a
    /// cli; hlt pair ends the run.</summary>
    public static AsmFixture IrqDeliveredFlagsHlt() {
        AsmRunSettings settings = new() {
            BinName = "cc_irq_delivered_flags",
            ScenarioName = "cc_irq_delivered_flags.hlt",
            MaxCycles = 0x400000,
            HltStopsEmulation = false,
            InstallInterruptVectors = true,
            AsmHandlersSegment = 0xD000,
            ConfigureMachine = machine => {
                machine.Memory.UInt8[0, 0x0500] = 0x03;
                RaiseMouseIrq12(machine);
            }
        };
        return ResultFixture(settings, result => {
            result.Memory.UInt16[0x20086].Should().Be(1,
                "the posted IRQ 12 was delivered once around the hlt");
        });
    }

    /// <summary>Runs cc_irq_shadow with the interrupt shadow sti then mov ss: the IRQ 12 posted
    /// before the run is delivered after mov sp, on the new stack.</summary>
    public static AsmFixture IrqShadowSsLoad() => IrqShadow("", 0x00);

    /// <summary>Runs cc_irq_shadow with sti, mov ss, then a loop headed by mov sp: the delivery
    /// still comes after mov sp.</summary>
    public static AsmFixture IrqShadowSsLoop() => IrqShadow("cc_irq_shadow.ss_loop", 0x01);

    /// <summary>Runs cc_irq_shadow with sti right before a loop header: the delivery comes after
    /// the header's first instruction.</summary>
    public static AsmFixture IrqShadowStiLoop() => IrqShadow("cc_irq_shadow.sti_loop", 0x02);

    /// <summary>Runs cc_irq_shadow with sti, then pop ss: the delivery comes after mov sp, on the
    /// new stack.</summary>
    public static AsmFixture IrqShadowPopSs() => IrqShadow("cc_irq_shadow.pop_ss", 0x03);

    /// <summary>Runs cc_irq_shadow with a ten-pass loop whose block contains mov ss: the IRQ 12 that
    /// pass 6 unmasks is delivered before pass 7.</summary>
    public static AsmFixture IrqShadowSsBlock() {
        AsmFixture frame = IrqShadow("cc_irq_shadow.ss_block", 0x04);
        return ResultFixture(frame.Settings, result => {
            frame.AssertResult(result);
            result.Memory.UInt16[0x3000E].Should().Be(10, "the loop ran all its passes");
            result.Memory.UInt16[0x30010].Should().Be(6,
                "the delivery comes at the end of the pass that unmasked IRQ 12, whose mov ss shadow was over");
        });
    }

    /// <summary>Runs cc_irq_shadow with IRQ 12 masked and two ten-pass loops that modify the instruction
    /// after mov ss, then the one after sti.</summary>
    public static AsmFixture IrqShadowModified() => IrqShadowMasked("cc_irq_shadow.modified", 0x05, 20);

    /// <summary>Runs cc_irq_shadow with IRQ 12 masked and a ten-pass loop in which a breakpoint can jump to
    /// another mov sp after mov ss.</summary>
    public static AsmFixture IrqShadowRedirect() => IrqShadowMasked("cc_irq_shadow.redirect", 0x06, 10);

    private static AsmFixture IrqShadowMasked(string scenarioName, byte variantFlag, ushort expectedPasses) {
        return ResultFixture(IrqShadowSettings(scenarioName, variantFlag), result => {
            result.Memory.UInt16[0x30000].Should().Be(0, "IRQ 12 stayed masked");
            result.Memory.UInt16[0x3000E].Should().Be(expectedPasses, "the loops ran all their passes");
        });
    }

    private static AsmRunSettings IrqShadowSettings(string scenarioName, byte variantFlag) {
        return new AsmRunSettings {
            BinName = "cc_irq_shadow",
            ScenarioName = scenarioName,
            MaxCycles = 0x400000,
            InstallInterruptVectors = true,
            AsmHandlersSegment = 0xD000,
            ConfigureMachine = machine => {
                machine.Memory.UInt8[0, 0x0500] = variantFlag;
                RaiseMouseIrq12(machine);
            }
        };
    }

    private static AsmFixture IrqShadow(string scenarioName, byte variantFlag) {
        return ResultFixture(IrqShadowSettings(scenarioName, variantFlag), result => {
            result.Memory.UInt16[0x30000].Should().Be(1, "the posted IRQ 12 was delivered once");
            result.Memory.UInt16[0x30002].Should().Be(result.Memory.UInt16[0x30008],
                "the delivery comes after the instruction the interrupt shadow covers, so SS is the expected one");
            result.Memory.UInt16[0x30004].Should().Be(result.Memory.UInt16[0x3000A],
                "the delivery comes after the instruction the interrupt shadow covers, so the frame is on the expected stack");
            result.Memory.UInt16[0x30006].Should().Be(result.Memory.UInt16[0x3000C],
                "the delivery pushes the address after the instruction the interrupt shadow covers");
        });
    }

    /// <summary>Runs divfaultloop: the fault handler retried once and the division produced 2.</summary>
    public static AsmFixture DivFaultLoop() {
        byte[] expectedMemory = new byte[10];
        expectedMemory[0x00] = 0x03; // retrycount low
        expectedMemory[0x01] = 0x00; // retrycount high
        expectedMemory[0x02] = 0x02; // quotient low (10 / 5 = 2)
        expectedMemory[0x03] = 0x00; // quotient high
        expectedMemory[0x08] = 0x78; // BP low the handler observed and stored
        expectedMemory[0x09] = 0x56; // BP high
        return MemoryFixture(new AsmRunSettings { BinName = "divfaultloop" }, expectedMemory);
    }

    /// <summary>Runs linearsamesegmenteddifferent with the A20 gate open: the wrap-around marker is there.</summary>
    public static AsmFixture LinearSameSegmentedDifferent() {
        byte[] expectedMemory = [0x02, 0x00];
        AsmRunSettings settings = new() {
            BinName = "linearsamesegmenteddifferent",
            EnableA20Gate = true
        };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs sticli: mov [si], ax with DS = 0x1000 and SI = 0 wrote 0x1234 to 1000:0000.</summary>
    public static AsmFixture StiCli() {
        return ResultFixture(new AsmRunSettings { BinName = "sticli", MaxCycles = 1000 }, result => {
            result.Memory.UInt16[0x1000, 0x0000].Should().Be(0x1234, "sticli: mov [si], ax stores AX at DS:SI");
        });
    }

    /// <summary>Runs int9_keeps_interrupted_flags: the run presses a key while the program spins on
    /// the BIOS keyboard buffer head/tail with flag-free instructions only, so the FLAGS word it
    /// stores at 2000h:40h is the interrupted code's flags as the keyboard interrupt left them.</summary>
    public static AsmFixture Int9KeepsInterruptedFlags() {
        return ResultFixture(new AsmRunSettings {
                BinName = "int9_keeps_interrupted_flags",
                InstallInterruptVectors = true,
                // The program is a BIOS image at F000: the BIOS callbacks go to D000 so the
                // installed int9 stub does not overwrite the program's own code.
                AsmHandlersSegment = 0xD000,
                MaxCycles = 10000,
                InstructionTimeScale = 1000,
                HeadlessKeyInjections = [new HeadlessKeyInjection(50,
                    gui => gui.SimulateKeyPress(PhysicalKey.A))]
            }, result => {
                result.Memory.UInt16[0x2000, 0x42].Should().Be(1,
                    "int9_keeps_interrupted_flags: a key arrived in the BIOS keyboard buffer");
                (result.Memory.UInt16[0x2000, 0x40] & 1).Should().Be(0,
                    "int9_keeps_interrupted_flags: the keyboard interrupt must not change the interrupted code's CF");
            });
    }

    /// <summary>Runs input_timer_keys: two keys are injected and a CPU cycle breakpoint calls
    /// ReleaseAllKeys between them, so the recorded scan codes prove the released key's break code
    /// reaches the program.</summary>
    public static AsmFixture InputTimerKeysReleaseAll() {
        AsmRunSettings settings = new() {
            BinName = "input_timer_keys",
            InstructionTimeScale = 100000,
            MaxCycles = 400000,
            HeadlessKeyInjections = [
                new HeadlessKeyInjection(5000, gui => gui.SimulateKeyPress(PhysicalKey.A)),
                new HeadlessKeyInjection(150000, gui => gui.SimulateKeyPress(PhysicalKey.C))
            ],
            ConfigureMachine = machine => machine.EmulatorBreakpointsManager.ToggleBreakPoint(
                new AddressBreakPoint(BreakPointType.CPU_CYCLES, 30000,
                    (_, _) => machine.InputEventHub.ReleaseAllKeys(), isRemovedOnTrigger: true), true)
        };
        return ResultFixture(settings, result => {
            result.Memory.UInt8[0x500].Should().Be(0x1E,
                "input_timer_keys: the program recorded the make code of the injected A key");
            result.Memory.UInt8[0x502].Should().Be(0x9E,
                "input_timer_keys: ReleaseAllKeys delivered A's break code to the program");
            result.Memory.UInt8[0x504].Should().Be(0x2E,
                "input_timer_keys: the program recorded the make code of the injected C key");
        });
    }

    /// <summary>Runs input_timer_keys with a mouse move, a left click and a release of all keys before key A,
    /// injected keys A, B and C and a clock change to 2x in between, recording the applied input, so the
    /// recording holds every input event kind. No key is down at the release, so it sends no break code, and
    /// the machine has no mouse, so the mouse events change nothing in the program.
    /// The oracle checks the result bytes and that the dumped recording holds the
    /// same events as the committed resource; the exact recorded cycles and times are compared line for line by
    /// the engine assertion, because generated code applies input enqueued by a cycle breakpoint at that
    /// breakpoint's cycle while the interpreter applies it after the next instruction.</summary>
    public static AsmFixture InputTimerKeysRecord(AsmRunScope scope) {
        AsmRunSettings settings = InputTimerKeysRecordingSettings(scope, "record");
        settings = settings with {
            HeadlessKeyInjections = [
                new HeadlessKeyInjection(5000, gui => gui.SimulateKeyPress(PhysicalKey.A)),
                new HeadlessKeyInjection(30000, gui => gui.SimulateKeyPress(PhysicalKey.B)),
                new HeadlessKeyInjection(150000, gui => gui.SimulateKeyPress(PhysicalKey.C))
            ],
            ConfigureMachine = machine => {
                InputEventHub hub = machine.InputEventHub;
                InjectAtCycle(machine, 2000, () => hub.PostMouseMoveEvent(new MouseMoveEventArgs(0.25, 0.75)));
                InjectAtCycle(machine, 3000, () => hub.PostMouseButtonEvent(new MouseButtonEventArgs(MouseButton.Left, true)));
                InjectAtCycle(machine, 3500, () => hub.PostMouseButtonEvent(new MouseButtonEventArgs(MouseButton.Left, false)));
                InjectAtCycle(machine, 4000, hub.ReleaseAllKeys);
                InjectAtCycle(machine, 20000, () => hub.SetTimeMultiplier(2));
            }
        };
        return ResultFixture(settings, result => {
            result.Memory.ReadRam(8, 0x500).Should().Equal(ExpectedRecordedResult,
                "input_timer_keys record: the injected input produced the recorded scan codes and tick counts");
            AssertRecordedEventsEqualResource(result, "record");
        }).WithEngineAssertions((engineScope, _) =>
            AssertRecordedFileEqualsResource(engineScope, "record"));
    }

    private static void InjectAtCycle(Machine machine, long cycle, Action inject) {
        machine.EmulatorBreakpointsManager.ToggleBreakPoint(new AddressBreakPoint(BreakPointType.CPU_CYCLES, cycle,
            (_, _) => inject(), isRemovedOnTrigger: true), true);
    }

    /// <summary>Runs input_timer_keys replaying the committed recording scheduled by <paramref name="key"/>
    /// at <paramref name="cyclesPerSecond"/> cycles per second: the recorded key presses and clock change are
    /// applied while the live X injection is discarded, so the result bytes are the recorded scan codes and
    /// the timer ticks counted at each key. When <paramref name="verifyRecordingFile"/> is set the dumped
    /// recording's events and (as an engine assertion) its exact cycles and times must match the committed
    /// resource — see <see cref="InputTimerKeysRecord"/> for why the two checks differ.</summary>
    public static AsmFixture InputTimerKeysReplay(AsmRunScope scope, string variantName, long cyclesPerSecond,
        ReplayInputKey key, byte[] expectedResult, bool verifyRecordingFile = false) {
        AsmRunSettings settings = InputTimerKeysRecordingSettings(scope, variantName, verifyRecordingFile);
        settings = settings with {
            ReproducibleRun = cyclesPerSecond,
            InstructionTimeScale = cyclesPerSecond,
            ReplayInput = "Resources/cpuTests/input_timer_keys.recording.jsonl",
            ReplayInputBy = key,
            HeadlessKeyInjections = [
                new HeadlessKeyInjection(1000, gui => gui.SimulateKeyPress(PhysicalKey.X))
            ]
        };
        AsmFixture fixture = ResultFixture(settings, result => {
            result.Memory.ReadRam(8, 0x500).Should().Equal(expectedResult,
                $"input_timer_keys {variantName}: the replayed input produced the recorded scan codes and tick counts");
            if (verifyRecordingFile) {
                AssertRecordedEventsEqualResource(result, variantName);
            }
        });
        if (!verifyRecordingFile) {
            return fixture;
        }
        return fixture.WithEngineAssertions((engineScope, _) => AssertRecordedFileEqualsResource(engineScope, variantName));
    }

    /// <summary>The result bytes at 0x500 of the recorded input_timer_keys run and of a replay at the
    /// recorded speed: make A, two timer ticks, make B, make C and the recorded tick count.</summary>
    private static readonly byte[] ExpectedRecordedResult = [0x1E, 0x06, 0x30, 0x36, 0x2E, 0x7C, 0x7C, 0x01];

    private const string InputRecordingObservation = "inputRecording";
    private const string InputRecordingResource = "Resources/cpuTests/input_timer_keys.recording.jsonl";

    private static AsmRunSettings InputTimerKeysRecordingSettings(AsmRunScope scope, string variantName, bool observe = true) {
        AsmRunSettings settings = new() {
            BinName = "input_timer_keys",
            VariantName = variantName,
            MaxCycles = 400000,
            ReproducibleRun = 100000,
            InstructionTimeScale = 100000,
            RenderingMode = RenderingMode.Sync,
            // The program has no mouse interrupt handler: the recorded mouse events reach no device.
            Mouse = MouseType.None
        };
        if (!observe) {
            return settings;
        }
        string directory = scope.CreateWorkingDirectory($"input_timer_keys_{variantName}");
        scope.AddObservationProvider(InputRecordingObservation,
            _ => Directory.GetFiles(directory, "spice86dumpInputRecording.jsonl",
                SearchOption.AllDirectories).Single());
        return settings with { RecordedDataDirectory = directory };
    }

    /// <summary>Both modes apply the same recorded events: the engine differs only on the cycle and time
    /// recorded for each of them, which the engine assertion compares instead.</summary>
    private static void AssertRecordedEventsEqualResource(AsmFixtureResult result, string variantName) {
        string dumpedPath = result.Observations.Get<string>(InputRecordingObservation);
        InputRecordingReader.Read(dumpedPath).Select(e => e.Event).Should().Equal(
            InputRecordingReader.Read(InputRecordingResource).Select(e => e.Event),
            $"input_timer_keys {variantName}: the dumped recording holds the committed resource's events");
    }

    /// <summary>Emulated runs record the input at deterministic cycles and times, so the dumped file equals
    /// the committed resource line for line.</summary>
    private static void AssertRecordedFileEqualsResource(AsmRunScope scope, string variantName) {
        File.ReadAllLines(scope.Observations.Get<string>(InputRecordingObservation)).Should().Equal(
            File.ReadAllLines(InputRecordingResource),
            $"input_timer_keys {variantName}: the dumped recording equals the committed resource line for line");
    }

    /// <summary>Runs speculative_branch on the observed or unobserved arm and checks the arm's result bytes.</summary>
    public static AsmFixture SpeculativeBranch(SpeculativeArm arm) {
        if (arm == SpeculativeArm.Unobserved) {
            return SpeculativeFixture("speculative_branch", SpeculativeMemory(0x01, 0xEE, 0xAA), arm)
                .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeBranchUnobserved);
        }
        return SpeculativeFixture("speculative_branch", SpeculativeMemory(0x01, 0xDD, 0xAA), arm)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeBranchObserved);
    }

    /// <summary>Runs speculative arms at the same offset in two segments and checks both results.</summary>
    public static AsmFixture SpeculativeRunSameOffset(SpeculativeArm arm) {
        if (arm == SpeculativeArm.Unobserved) {
            return SpeculativeFixture("speculative_run_same_offset", SpeculativeMemory(0x01, 0xEE, 0xCC), arm)
                .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeRunSameOffsetUnobserved);
        }
        return SpeculativeFixture("speculative_run_same_offset", SpeculativeMemory(0x01, 0xDD, 0xBB), arm)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeRunSameOffsetObserved);
    }

    /// <summary>Runs speculative_closure on the given arm: the unobserved arm loops once more.</summary>
    public static AsmFixture SpeculativeClosure(SpeculativeArm arm) {
        if (arm == SpeculativeArm.Unobserved) {
            return SpeculativeFixture("speculative_closure", SpeculativeMemory(0x01, 0x03, 0xBB), arm)
                .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeClosureUnobserved);
        }
        return SpeculativeFixture("speculative_closure", SpeculativeMemory(0x01, 0xDD, 0xBB), arm)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeClosureObserved);
    }

    /// <summary>Runs speculative_convergence on the given arm: both arms converge on the same merge point.</summary>
    public static AsmFixture SpeculativeConvergence(SpeculativeArm arm) {
        byte[] expectedMemory = new byte[0x404];
        expectedMemory[0x400] = 0x01;
        expectedMemory[0x401] = arm == SpeculativeArm.Unobserved ? (byte)0xBB : (byte)0xAA;
        expectedMemory[0x402] = 0xCC;
        expectedMemory[0x403] = 0xFF;
        AsmFixture fixture = SpeculativeFixture("speculative_convergence", expectedMemory, arm);
        if (arm == SpeculativeArm.Unobserved) {
            return fixture.WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeConvergenceUnobserved);
        }
        return fixture.WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeConvergenceObserved);
    }

    /// <summary>Runs speculative_mixed_block on the given arm: the unobserved arm falls through to 0xEE.</summary>
    public static AsmFixture SpeculativeMixedBlock(SpeculativeArm arm) {
        if (arm == SpeculativeArm.Unobserved) {
            return SpeculativeFixture("speculative_mixed_block", SpeculativeMemory(0x01, 0xEE, 0xAA), arm)
                .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeMixedBlockUnobserved);
        }
        return SpeculativeFixture("speculative_mixed_block", SpeculativeMemory(0x01, 0xDD, 0xAA), arm)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeMixedBlockObserved);
    }

    /// <summary>Runs speculative_call_entry on its observed arm: the call target wrote the observed bytes.</summary>
    public static AsmFixture SpeculativeCallEntry() {
        return SpeculativeFixture("speculative_call_entry", SpeculativeMemory(0x01, 0xDD, 0xAA), SpeculativeArm.Observed)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeCallEntry);
    }

    /// <summary>Runs speculative_call_continuation on the observed or unobserved arm: the unobserved
    /// arm's markers live in the continuations of calls and ints whose callees are known to return.</summary>
    public static AsmFixture SpeculativeCallContinuation(SpeculativeArm arm) {
        AsmRunSettings settings = new() {
            BinName = "speculative_call_continuation", MaxCycles = 200000,
            InstallInterruptVectors = true, AsmHandlersSegment = 0xD000
        };
        if (arm == SpeculativeArm.Unobserved) {
            settings = settings with { ConfigureMachine = SelectUnobservedArm, VariantName = "unobserved" };
        }
        return ResultFixture(settings, result => {
            foreach ((int offset, byte expected) in CallContinuationChecks(arm)) {
                result.Memory.UInt8[0, offset].Should().Be(expected,
                    $"speculative_call_continuation: marker at 0x{offset:X3}");
            }
        });
    }

    /// <summary>Runs speculative_switch_table on the observed (index 0) or unobserved (index 2)
    /// path: the unobserved markers live in switch-table entries discovered speculatively.</summary>
    public static AsmFixture SpeculativeSwitchTable(SpeculativeArm arm) {
        byte[] expectedMemory = new byte[0x417];
        expectedMemory[0x400] = 0x01;
        expectedMemory[0x416] = arm == SpeculativeArm.Unobserved ? (byte)0xCB : (byte)0xDD;
        expectedMemory[0x401] = arm == SpeculativeArm.Unobserved ? (byte)0x11 : (byte)0xDD;
        expectedMemory[0x402] = arm == SpeculativeArm.Unobserved ? (byte)0x22 : (byte)0xDD;
        expectedMemory[0x403] = arm == SpeculativeArm.Unobserved ? (byte)0x33 : (byte)0xDD;
        expectedMemory[0x404] = arm == SpeculativeArm.Unobserved ? (byte)0x44 : (byte)0xDD;
        expectedMemory[0x405] = arm == SpeculativeArm.Unobserved ? (byte)0x55 : (byte)0xDD;
        expectedMemory[0x411] = arm == SpeculativeArm.Unobserved ? (byte)0x1A : (byte)0xDD;
        expectedMemory[0x412] = arm == SpeculativeArm.Unobserved ? (byte)0x1B : (byte)0xDD;
        expectedMemory[0x413] = arm == SpeculativeArm.Unobserved ? (byte)0x1C : (byte)0xDD;
        expectedMemory[0x414] = arm == SpeculativeArm.Unobserved ? (byte)0x1D : (byte)0xDD;
        expectedMemory[0x415] = arm == SpeculativeArm.Unobserved ? (byte)0x1E : (byte)0xDD;
        expectedMemory[0x406] = arm == SpeculativeArm.Unobserved ? (byte)0x77 : (byte)0xE8;
        expectedMemory[0x407] = 0xAA;
        expectedMemory[0x408] = arm == SpeculativeArm.Unobserved ? (byte)0x66 : (byte)0x01;
        expectedMemory[0x409] = arm == SpeculativeArm.Unobserved ? (byte)0x66 : (byte)0xDD;
        expectedMemory[0x40A] = arm == SpeculativeArm.Unobserved ? (byte)0x77 : (byte)0xDD;
        expectedMemory[0x40B] = arm == SpeculativeArm.Unobserved ? (byte)0x88 : (byte)0xDD;
        expectedMemory[0x40D] = arm == SpeculativeArm.Unobserved ? (byte)0xBB : (byte)0xDD;
        expectedMemory[0x40E] = arm == SpeculativeArm.Unobserved ? (byte)0xCC : (byte)0xDD;
        expectedMemory[0x40F] = arm == SpeculativeArm.Unobserved ? (byte)0xEE : (byte)0xDD;
        expectedMemory[0x410] = arm == SpeculativeArm.Unobserved ? (byte)0xF0 : (byte)0xDD;
        if (arm == SpeculativeArm.Unobserved) {
            expectedMemory[0x40C] = 0x99;
        }
        return SpeculativeFixture("speculative_switch_table", expectedMemory, arm)
            .WithEngineAssertions((scope, machine) => {
                AsmScenarioEngineAssertions.SpeculativeSwitchTableCodeBoundedTableDecodesEveryGapEntry(scope, machine);
                AsmScenarioEngineAssertions.SpeculativeSwitchTableCodeBoundedInsideEntryRefuses(scope, machine);
            });
    }

    /// <summary>Runs speculative_call_table on the observed (entries 0 and 1, the second call
    /// after the first returned) or unobserved (entry 2) path: the unobserved call target is
    /// discovered from the call table speculatively on the second resolution.</summary>
    public static AsmFixture SpeculativeCallTable(SpeculativeArm arm) {
        byte[] expectedMemory = new byte[0x404];
        expectedMemory[0x400] = 0x01;
        expectedMemory[0x401] = arm == SpeculativeArm.Unobserved ? (byte)0x22 : (byte)0x11;
        expectedMemory[0x402] = arm == SpeculativeArm.Unobserved ? (byte)0x01 : (byte)0x02;
        if (arm == SpeculativeArm.Observed) {
            expectedMemory[0x403] = 0x77;
        }
        return SpeculativeFixture("speculative_call_table", expectedMemory, arm);
    }

    /// <summary>Runs speculative_pushed_return on the observed (entry 0) or unobserved (entry 2)
    /// path: the callee's ret lands on the address pushed before the indirect jump.</summary>
    public static AsmFixture SpeculativePushedReturn(SpeculativeArm arm) {
        byte[] expectedMemory = new byte[0x40A];
        expectedMemory[0x400] = 0x01;
        expectedMemory[0x401] = arm == SpeculativeArm.Unobserved ? (byte)0xC2 : (byte)0xC0;
        expectedMemory[0x402] = 0xBB;
        expectedMemory[0x403] = 0xCC;
        expectedMemory[0x404] = 0xEE;
        expectedMemory[0x405] = 0x55;
        expectedMemory[0x407] = 0x90;
        expectedMemory[0x408] = 0xDD;
        expectedMemory[0x409] = 0x66;
        return SpeculativeFixture("speculative_pushed_return", expectedMemory, arm);
    }

    /// <summary>Runs speculative_catalogue_entry: the symbols file names cat_pos at F000:0100
    /// (valid leaf the run never calls, emitted as a speculative method) and cat_neg at F000:0120
    /// (invalid bytes at image load, patched at startup and reached only on the unobserved arm
    /// through a conditional jump).</summary>
    public static AsmFixture SpeculativeCatalogueEntry(SpeculativeArm arm) {
        byte[] expectedMemory = new byte[0x403];
        expectedMemory[0x400] = 0x01;
        if (arm == SpeculativeArm.Observed) {
            expectedMemory[0x401] = 0x42;
        } else {
            expectedMemory[0x402] = 0x77;
        }
        AsmRunSettings settings = new() {
            BinName = "speculative_catalogue_entry",
            MaxCycles = 1000,
            GhidraSymbols =
                "catpos_F000_0100_000F0100 0x000F0100 f\n" +
                "catneg_F000_0120_000F0120 0x000F0120 f\n"
        };
        if (arm == SpeculativeArm.Observed) {
            return MemoryFixture(settings, expectedMemory);
        }
        settings = settings with { ConfigureMachine = SelectUnobservedArm, VariantName = "unobserved" };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs speculative_set_vector: on the observed arm the program installs an IRQ0
    /// handler with int 21h AH=25h but never programs the PIT, then installs a second handler while
    /// its bytes are overwritten, restores them, and executes the same int node again so the
    /// pending candidate retries at that execution; on the unobserved arm the PIT fires and the
    /// first handler writes its marker through the dynamically registered entry point.</summary>
    public static AsmFixture SpeculativeSetVector(SpeculativeArm arm) {
        AsmRunSettings settings = new() {
            BinName = "speculative_set_vector",
            MaxCycles = 0x400000,
            EnablePit = true,
            InstallInterruptVectors = true,
            AsmHandlersSegment = 0xD000
        };
        if (arm == SpeculativeArm.Observed) {
            return ResultRegionFixture(settings, ResultRegion(0x4A, (0x40, 2, 0x0000)))
                .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeSetVectorInt9CandidateNeverDecodes);
        }
        settings = settings with {
            ConfigureMachine = machine => machine.Memory.UInt8[0, 0x9000] = 0x01,
            VariantName = "unobserved"
        };
        return ResultRegionFixture(settings, ResultRegion(0x4A, (0x40, 2, 0x5AA5), (0x42, 1, 0x77)))
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeSetVectorInt9CandidateNeverDecodes);
    }

    /// <summary>Runs speculative_ivt_write: on the observed arm the program installs two IRQ0
    /// handlers straight into the IVT (the second store writes the same segment value),
    /// half-writes vector 9, then installs IRQ0 twice more in a hot-path loop ending on an
    /// int 21h node, but never programs the PIT; on the unobserved arm the PIT fires and the
    /// loop's second handler writes its markers through the dynamically registered entry
    /// point.</summary>
    public static AsmFixture SpeculativeIvtWrite(SpeculativeArm arm) {
        AsmRunSettings settings = new() {
            BinName = "speculative_ivt_write",
            MaxCycles = 0x400000,
            EnablePit = true,
            InstallInterruptVectors = true,
            AsmHandlersSegment = 0xD000
        };
        if (arm == SpeculativeArm.Observed) {
            return ResultRegionFixture(settings, ResultRegion(0x4A, (0x40, 2, 0x0000)));
        }
        settings = settings with {
            ConfigureMachine = machine => machine.Memory.UInt8[0, 0x9000] = 0x01,
            VariantName = "unobserved"
        };
        return ResultRegionFixture(settings, ResultRegion(0x4A, (0x40, 2, 0x5AA5), (0x42, 1, 0x77), (0x44, 2, 0x0B17)));
    }

    /// <summary>Runs speculative_dump_retry on the observed arm: an IRQ0 handler installed while
    /// its bytes were untrusted stays pending, is restored, and decodes only at dump time; a
    /// vector whose target bytes stay changed is never decoded, and a half-written IVT far
    /// pointer is evaluated at dump time but refused for lack of a program trigger.</summary>
    public static AsmFixture SpeculativeDumpRetry() {
        AsmRunSettings settings = new() {
            BinName = "speculative_dump_retry",
            MaxCycles = 0x400000,
            InstallInterruptVectors = true,
            AsmHandlersSegment = 0xD000
        };
        return ResultRegionFixture(settings, ResultRegion(0x4A, (0x40, 2, 0x0001)));
    }

    /// <summary>Runs speculative_anchor_values: each dispatcher's call arm stays untaken during
    /// discovery, so the indirect call sites are registered as dependents of their anchor. On the
    /// unobserved arm every call arm runs: callbacks are dispatched through the register value,
    /// the constant cell, the rewritten watched cell and the BX-indexed cell the anchor
    /// evaluations proposed. The S5 call arm puts a leaf call writing only AX between the
    /// dispatcher and the `call di` site: the anchor's register knowledge survives the
    /// continuation and resolves it. The S6 leaf writes DI after saving it on the stack and
    /// restoring it before its return: the callee write scan sees the restore and the site
    /// resolves the same way. The S7 leaf crosses an indirect call whose observed driver
    /// target writes only AX: the write scan unions the observed targets and the site
    /// resolves the same way. The S8 cell site sits past a leaf whose write scan is unknown:
    /// the continuation keeps CS, which is all a CS cell needs, and the site resolves the
    /// same way. The S9 leaf guards an early return, then saves DI in a `push di` /
    /// `pop di` bracket around a call whose callee writes DI: the bracket keeps the
    /// register restored and the site resolves the same way. The dead arms (a path write
    /// to DI, a zero cell, a leaf
    /// writing DI, a leaf whose scan is unknown followed by a register site, a leaf whose pops
    /// read the wrong slots, a leaf whose observed driver writes DI, a leaf writing DS before
    /// a DS cell site, a leaf writing DI before the push) stay undiscovered.</summary>
    public static AsmFixture SpeculativeAnchorValues(SpeculativeArm arm) {
        byte[] expectedMemory = new byte[0x40D];
        expectedMemory[0x400] = 0x02;
        if (arm == SpeculativeArm.Unobserved) {
            expectedMemory[0x401] = 0x03;
            expectedMemory[0x402] = 0x02;
            expectedMemory[0x403] = 0x03;
            expectedMemory[0x404] = 0x03;
            expectedMemory[0x405] = 0x02;
            expectedMemory[0x406] = 0x03;
            expectedMemory[0x407] = 0x03;
            expectedMemory[0x408] = 0x03;
            expectedMemory[0x409] = 0x03;
            expectedMemory[0x40A] = 0x03;
            expectedMemory[0x40C] = 0x03;
        } else {
            for (int i = 0x401; i <= 0x40A; i++) {
                expectedMemory[i] = 0x01;
            }
            expectedMemory[0x40C] = 0x01;
        }
        AsmRunSettings settings = new() { BinName = "speculative_anchor_values", MaxCycles = 0x4000 };
        if (arm == SpeculativeArm.Observed) {
            return MemoryFixture(settings, expectedMemory)
                .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeAnchorValuesN8KeepsNoBracketedTarget);
        }
        settings = settings with { ConfigureMachine = SelectUnobservedArm, VariantName = "unobserved" };
        return MemoryFixture(settings, expectedMemory)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeAnchorValuesN8KeepsNoBracketedTarget);
    }

    /// <summary>Runs speculative_record_array: every caller's <c>call [cs:di+0x0C]</c> (or
    /// <c>call far [cs:di+0x0A]</c>) site sits behind a search loop or a constant record address,
    /// so each record's handler is proposed as a guarded target. On the unobserved arm the
    /// searches find record 2 (record 1 for the P7 compare ladder, whose key table differs): P1
    /// count-immediate, P2 count-in-header, P3's second list, P4's far handlers on the speculative
    /// arm, P5's inline loop, P6's loop with a global-path sibling, and P7's ladder all reach the
    /// proposed handler. The negative arms (DI written after the return, a DI-writing call, a
    /// register stride, an unrecognized count) stay untested. N5's global path reads DI through
    /// a register, so the observed-targets refusal fires — but the catalogue cannot show it:
    /// a RecordArrayDependent proposes the same records while the site is speculative, and the
    /// proposal is never retracted.</summary>
    public static AsmFixture SpeculativeRecordArray(SpeculativeArm arm) {
        byte[] expectedMemory = new byte[0x41F];
        expectedMemory[0x400] = 0x02;
        for (int i = 0x401; i <= 0x41E; i++) {
            expectedMemory[i] = 0x01;
        }
        if (arm == SpeculativeArm.Unobserved) {
            expectedMemory[0x403] = 0x03;
            expectedMemory[0x406] = 0x03;
            expectedMemory[0x40A] = 0x03;
            expectedMemory[0x40E] = 0x03;
            expectedMemory[0x411] = 0x03;
            expectedMemory[0x414] = 0x03;
            expectedMemory[0x416] = 0x03;
            expectedMemory[0x418] = 0x02;
            expectedMemory[0x41B] = 0x03;
            expectedMemory[0x41E] = 0x03;
        } else {
            expectedMemory[0x401] = 0x03;
            expectedMemory[0x404] = 0x03;
            expectedMemory[0x407] = 0x03;
            expectedMemory[0x40F] = 0x03;
            expectedMemory[0x412] = 0x03;
            expectedMemory[0x415] = 0x03;
            expectedMemory[0x418] = 0x02;
            expectedMemory[0x419] = 0x03;
            expectedMemory[0x41C] = 0x03;
        }
        AsmRunSettings settings = new() { BinName = "speculative_record_array", MaxCycles = 0x8000 };
        if (arm == SpeculativeArm.Observed) {
            return MemoryFixture(settings, expectedMemory).WithEngineAssertions((scope, machine) => {
                AsmScenarioEngineAssertions.SpeculativeRecordArrayNegativeSectionsKeepNoRecordHandler(scope, machine);
                AsmScenarioEngineAssertions.SpeculativeRecordArrayN5RetractsContradictedRecordTarget(scope, machine);
            });
        }
        settings = settings with { ConfigureMachine = SelectUnobservedArm, VariantName = "unobserved" };
        return MemoryFixture(settings, expectedMemory).WithEngineAssertions((scope, machine) => {
            AsmScenarioEngineAssertions.SpeculativeRecordArrayNegativeSectionsKeepNoRecordHandler(scope, machine);
            AsmScenarioEngineAssertions.SpeculativeRecordArrayN5RetractsContradictedRecordTarget(scope, machine);
        });
    }

    /// <summary>Runs speculative_record_transitions: a chain of single-instruction
    /// <c>jmp short</c> blocks between the search hit and the <c>call word [cs:di+0x0C]</c> site,
    /// so the record-array walk crosses one block change per hop. The P site's path crosses 10
    /// block changes, inside the transition bound: every record's handler is proposed as a guarded
    /// target and the unobserved run calls h_p2. The N twin crosses 17, one past the bound, so its
    /// site keeps only the observed h_n0.</summary>
    public static AsmFixture SpeculativeRecordTransitions(SpeculativeArm arm) {
        byte[] expectedMemory = new byte[0x407];
        expectedMemory[0x400] = 0x02;
        for (int i = 0x401; i <= 0x406; i++) {
            expectedMemory[i] = 0x01;
        }
        expectedMemory[0x404] = 0x02;
        expectedMemory[arm == SpeculativeArm.Unobserved ? 0x403 : 0x401] = 0x02;
        AsmRunSettings settings = new() { BinName = "speculative_record_transitions", MaxCycles = 0x8000 };
        if (arm == SpeculativeArm.Observed) {
            return MemoryFixture(settings, expectedMemory)
                .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeRecordTransitionsNegativeSiteKeepsOnlyObservedTarget);
        }
        settings = settings with { ConfigureMachine = SelectUnobservedArm, VariantName = "unobserved" };
        return MemoryFixture(settings, expectedMemory)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeRecordTransitionsNegativeSiteKeepsOnlyObservedTarget);
    }

    /// <summary>Runs speculative_observed_preservation: the leaf between the search loop and
    /// <c>call word [cs:di+0x0C]</c> saves DI around a driver the static write scan cannot read; the
    /// driver's observed balanced returns say what it changes, so every record's handler is proposed
    /// as a guarded target. On the unobserved arm the search finds record 2 three times. The
    /// negative sites (a driver that changed DI on one observed return, an unbalanced return) find
    /// record 1 in both runs and keep only that observed target.</summary>
    public static AsmFixture SpeculativeObservedPreservation(SpeculativeArm arm) {
        byte[] expectedMemory = new byte[0x40A];
        expectedMemory[0x400] = 0x02;
        for (int i = 0x401; i <= 0x409; i++) {
            expectedMemory[i] = 0x01;
        }
        int searchedHandler = arm == SpeculativeArm.Unobserved ? 0x403 : 0x401;
        expectedMemory[searchedHandler] = 0x04;
        expectedMemory[0x404] = 0x02;
        expectedMemory[0x407] = 0x02;
        AsmRunSettings settings = new() { BinName = "speculative_observed_preservation", MaxCycles = 0x8000 };
        if (arm == SpeculativeArm.Unobserved) {
            settings = settings with { ConfigureMachine = SelectUnobservedArm, VariantName = "unobserved" };
        }
        return MemoryFixture(settings, expectedMemory).WithEngineAssertions((scope, machine) => {
            AsmScenarioEngineAssertions.SpeculativeObservedPreservationN1KeepsOnlyObservedTarget(scope, machine);
            AsmScenarioEngineAssertions.SpeculativeObservedPreservationN2KeepsOnlyObservedTarget(scope, machine);
        });
    }

    /// <summary>Runs speculative_invalid_opcode on its observed arm: the observed bytes were written.</summary>
    public static AsmFixture SpeculativeInvalidOpcode() {
        return SpeculativeFixture("speculative_invalid_opcode", SpeculativeMemory(0x01, 0xDD, 0xEE), SpeculativeArm.Observed)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeInvalidOpcode);
    }

    /// <summary>Runs speculative_zero_memory on its observed arm: the code patched over the zero region ran.</summary>
    public static AsmFixture SpeculativeZeroMemory() {
        return SpeculativeFixture("speculative_zero_memory", SpeculativeMemory(0x01, 0xDD, 0xEE), SpeculativeArm.Observed)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeZeroMemory);
    }

    /// <summary>Runs speculative_transfer_into_data on its observed arm: none of the four transfers into data is taken.</summary>
    public static AsmFixture SpeculativeTransferIntoData() {
        return SpeculativeFixture("speculative_transfer_into_data", SpeculativeMemory(0x01, 0xDD, 0xEE), SpeculativeArm.Observed)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeTransferIntoData);
    }

    /// <summary>Runs speculative_smc_guard on its observed arm: the run completes without self-modification.</summary>
    public static AsmFixture SpeculativeSmcGuard() {
        return SpeculativeFixture("speculative_smc_guard", SpeculativeMemory(0x01, 0xDD, 0xAA), SpeculativeArm.Observed)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeSmcGuard);
    }

    /// <summary>Runs speculative_smc_lowram on its observed arm: the .com code lives in low RAM, the
    /// self-modifying store's segment is a proven constant, and only disjointness keeps the two
    /// guards around it unmerged.</summary>
    public static AsmFixture SpeculativeSmcLowRam() {
        AsmRunSettings settings = new() {
            BinName = Path.GetFullPath("Resources/cpuTests/speculative_smc_lowram.com"),
            MaxCycles = 1000
        };
        return MemoryFixture(settings, SpeculativeMemory(0x01, 0xDD, 0xAA))
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeSmcLowRam);
    }

    /// <summary>Runs speculative_discard on its observed arm: the run completes without divergence.</summary>
    public static AsmFixture SpeculativeDiscard() {
        return SpeculativeFixture("speculative_discard", SpeculativeMemory(0x01, 0xDD, 0xAA), SpeculativeArm.Observed)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeDiscard);
    }

    /// <summary>Runs speculative_discard on its unobserved arm: the alternative path writes 0xEE
    /// to [0x0401] before the done marker.</summary>
    public static AsmFixture SpeculativeDiscardUnobserved() {
        return SpeculativeFixture("speculative_discard", SpeculativeMemory(0x01, 0xEE, 0xAA), SpeculativeArm.Unobserved);
    }

    /// <summary>Runs speculative_a20_smc_guard on its observed arm: the selector jumps to the
    /// observed tail, whose bytes the low result region records.</summary>
    public static AsmFixture SpeculativeA20SmcGuard() {
        AsmRunSettings settings = new() { BinName = "speculative_a20_smc_guard", MaxCycles = 1000 };
        return ResultFixture(settings, result => {
            result.Memory.UInt8[0x0400].Should().Be(1,
                "speculative_a20_smc_guard: the init marker was written");
            result.Memory.UInt8[0x0401].Should().Be(0xDD,
                "speculative_a20_smc_guard: the observed arm wrote its result byte");
        }).WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeA20SmcGuard);
    }

    /// <summary>Runs callstackunwind on the given arm: the observed arm returns leaf to recovery, while the
    /// unobserved arm's leaf discards its immediate return and returns straight to inner_return.</summary>
    /// <param name="arm">Selector arm of the program.</param>
    /// <returns>The fixture for that arm.</returns>
    public static AsmFixture CallStackUnwind(SpeculativeArm arm) {
        byte[] expectedMemory = new byte[0x13];
        expectedMemory[0x10] = 0xAA;
        expectedMemory[0x11] = 0xBB;
        expectedMemory[0x12] = arm == SpeculativeArm.Unobserved ? (byte)0xEE : (byte)0xDD;
        AsmFixture fixture = SpeculativeFixture("callstackunwind", expectedMemory, arm);
        if (arm == SpeculativeArm.Unobserved) {
            return fixture.WithEngineAssertions(AsmScenarioEngineAssertions.CallStackUnwindUnobserved);
        }
        return fixture.WithEngineAssertions(AsmScenarioEngineAssertions.CallStackUnwindObserved);
    }

    /// <summary>Returns the register oracle of the given partition fixture bin.</summary>
    /// <param name="binName">Partition bin name.</param>
    /// <returns>The fixture for that bin.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The bin name is not a partition fixture.</exception>
    public static AsmFixture Partition(string binName) {
        switch (binName) {
            case "partition_jump_into_function_middle":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 10000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x604].Should().Be(0x1111, $"{binName}: routine sets AX");
                    result.Memory.UInt16[0x1000, 0x606].Should().Be(0x2222, $"{binName}: routine_middle sets BX");
                });
            case "partition_shared_tail":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x604].Should().Be(0x1111, $"{binName}: function_a sets AX");
                    result.Memory.UInt16[0x1000, 0x606].Should().Be(0x2222, $"{binName}: function_b sets BX");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x3333, $"{binName}: shared_tail sets CX");
                });
            case "partition_multi_entry_dominated_shared":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 10000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x604].Should().Be(0x1001, $"{binName}: the last root entry leaves AL = 1");
                    result.Memory.UInt16[0x1000, 0x606].Should().Be(0xB222, $"{binName}: the shared region sets BX");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0xC333, $"{binName}: the shared region sets CX");
                });
            case "partition_multi_entry_irreducible_shared":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 10000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x604].Should().Be(0x1000, $"{binName}: start sets AX to 0x1000 and no call changes it");
                    result.Memory.UInt16[0x1000, 0x606].Should().Be(0x0001, $"{binName}: the cycle resumes at the secondary shared entry");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0002, $"{binName}: the cycle uses neither original return path");
                    result.Memory.UInt16[0x1000, 0x60A].Should().Be(0x0000, $"{binName}: the cycle finishes all three iterations");
                    result.Memory.UInt16[0x1000, 0x60C].Should().Be(0x0004, $"{binName}: the shared handler runs through an interrupt, a return, a call and a tail jump");
                });
            case "partition_multi_entry_disconnected_shared":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 10000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x604].Should().Be(0x1001, $"{binName}: the last root entry leaves AL = 1");
                    result.Memory.UInt16[0x1000, 0x606].Should().Be(0x0002, $"{binName}: both shared entries reach shared_exit_x once");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0020, $"{binName}: both shared entries reach shared_exit_y once");
                });
            case "partition_cross_function_loop":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 10000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x604].Should().Be(0x1000, $"{binName}: start sets AX to 0x1000 and no call changes it");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0000, $"{binName}: the cross-function loop burns CX down to 0");
                });
            case "partition_mixed_activation_cycle":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 10000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x604].Should().Be(0x1000, $"{binName}: start sets AX to 0x1000 and no call changes it");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0000, $"{binName}: the activation cycle burns CX down to 0");
                });
            case "partition_indirect_call_jump":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x604].Should().Be(0x1111, $"{binName}: landing_a sets AX");
                    result.Memory.UInt16[0x1000, 0x606].Should().Be(0x0031, $"{binName}: BX holds the address of jump_target");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0022, $"{binName}: both direct and indirect calls reached both landings");
                });
            case "partition_jump_table":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x60A].Should().Be(0x0111, $"{binName}: each of the three cases adds its own digit to DX");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0000, $"{binName}: the loop runs the three table entries");
                    result.Memory.UInt16[0x1000, 0x606].Should().Be(0x0000, $"{binName}: the last iteration jumps through table entry 0");
                });
            case "partition_untested_indirect":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0002, $"{binName}: the indirect jump and call are never taken");
                });
            case "partition_jump_table_mixed":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x60A].Should().Be(0x0011, $"{binName}: case zero and case one each add their digit; the third entry jumps straight to the join");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0000, $"{binName}: the loop runs the three table entries");
                    result.Memory.UInt16[0x1000, 0x606].Should().Be(0x0000, $"{binName}: the last iteration jumps through table entry 0");
                });
            case "partition_far_dispatch":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x60A].Should().Be(0x1122, $"{binName}: the four far calls and two far jumps reached their targets");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0000, $"{binName}: the far loop visits four entries and the jump loop visits two");
                });
            case "partition_shared_return_landings":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0, 0x600].Should().Be(0x0100, $"{binName}: nested calls restored SP");
                    result.Memory.UInt16[0, 0x602].Should().Be(0x0022, $"{binName}: each distinct landing ran directly and through its trampoline");
                });
            case "partition_far_call_chain":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 2000 }, result => {
                    AssertResultRegion(result, binName, ResultRegion(0x20,
                        (0x00, 2, 0xF001), (0x02, 2, 0x3000),
                        (0x04, 2, 0xF000), (0x06, 2, 0x3000),
                        (0x08, 2, 0xF010), (0x0A, 2, 0x2000),
                        (0x0C, 2, 0xF000), (0x0E, 2, 0x1000)));
                    result.Memory.UInt16[0x2000, 0x60A].Should().Be(0x1111, $"{binName}: each of the four original far call targets adds its own digit");
                    result.Memory.UInt16[0x2000, 0x608].Should().Be(0x0000, $"{binName}: the loop runs the eight table entries");
                });
            case "partition_far_jump_segment_change":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x40,
                    (0x00, 2, 0xAAAA), (0x02, 2, 0xAAAA), (0x04, 2, 0xF100),
                    (0x06, 2, 0xBBBB), (0x08, 2, 0xBBBB), (0x0A, 2, 0xF100),
                    (0x0C, 2, 0xF100)));
            case "partition_sign_conditions":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x60A].Should().Be(0x0110, $"{binName}: only the negative compare and the negative test add their digit");
                });
            case "partition_untested_far_indirect":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0002, $"{binName}: the far indirect jump and call are never taken");
                });
            case "partition_untaken_cpuid":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0002, $"{binName}: cpuid is never executed");
                });
            case "partition_signed_min_compare":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x60A].Should().Be(0x0001, $"{binName}: 1 is not below int.MinValue, and int.MinValue is below or equal to itself");
                    result.Memory.UInt16[0x1000, 0x604].Should().Be(0x0000, $"{binName}: the end clears AX");
                });
            case "partition_back_edge_fallthrough":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x60A].Should().Be(0x0003, $"{binName}: the loop body runs three times");
                    result.Memory.UInt16[0x1000, 0x608].Should().Be(0x0000, $"{binName}: the latch leaves the loop when CX reaches zero");
                });
            case "partition_jump_to_next":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: start sets SP to 0x0100");
                    result.Memory.UInt16[0x1000, 0x60A].Should().Be(0x0001, $"{binName}: both arms of the jump reach the next instruction");
                });
            case "partition_two_fault_handlers":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x1000, $"{binName}: start sets SS to 0x1000");
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x0100, $"{binName}: each handler returns with iret");
                    result.Memory.UInt16[0x1000, 0x60C].Should().Be(0x0011, $"{binName}: the first and the second handler each run once");
                    result.Memory.UInt16[0x1000, 0x604].Should().Be(0x0002, $"{binName}: the third division succeeds");
                    result.Memory.UInt16[0x1000, 0x606].Should().Be(0x0005, $"{binName}: the second handler sets the divisor");
                });
            case "cc_copy_in_observers":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x82,
                    (0x40, 2, 0x000E), (0x42, 2, 0x000B), (0x44, 2, 0x000B), (0x48, 2, 0x3000),
                    (0x50, 2, 0x0003), (0x58, 2, 0x0011), (0x5A, 2, 0x0011), (0x5C, 2, 0x0011),
                    (0x70, 2, 0xAB00), (0x74, 2, 0xAB05), (0x80, 2, 0x7777)));
            case "cc_recursive_summary":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x4A,
                    (0x40, 2, 0x0018), (0x42, 2, 0x0009), (0x44, 2, 0x0009),
                    (0x46, 2, 0x0005), (0x48, 2, 0x0001)));
            case "cc_register_leaf":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x56,
                    (0x40, 2, 0x0007), (0x42, 2, 0x0030), (0x44, 1, 0x11), (0x45, 1, 0x22),
                    (0x46, 2, 0x0000), (0x48, 2, 0x0002), (0x4A, 1, 0x5A),
                    (0x4C, 2, 0x1111), (0x4E, 2, 0x2222), (0x50, 2, 0x3333),
                    (0x52, 2, 0x0002), (0x54, 2, 0x0006)));
            case "cc_dispatch_targets":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x4C,
                    (0x40, 2, 0xAAAF), (0x42, 2, 0x1111), (0x44, 2, 0xAAAA), (0x46, 2, 0x1118),
                    (0x48, 2, 0xAAAA), (0x4A, 2, 0x1111)));
            case "cc_call_32bit":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x48,
                    (0x40, 4, 0x11115555), (0x44, 4, 0xABCD123B)));
            case "cc_stack_frames":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x74,
                    (0x40, 2, 0x3333), (0x42, 2, 0x5A5A), (0x44, 2, 0x0003), (0x46, 2, 0x0120),
                    (0x48, 2, 0x0033), (0x4A, 2, 0x7777), (0x4C, 2, 0x4321), (0x4E, 2, 0x0013),
                    (0x50, 2, 0x1234), (0x52, 2, 0x1234), (0x54, 2, 0x0FFD), (0x56, 2, 0x0FFD),
                    (0x58, 2, 0x7777), (0x5A, 2, 0x7777), (0x5C, 2, 0x7777),
                    (0x5E, 2, 0x7777), (0x60, 2, 0x7777), (0x62, 2, 0x0012),
                    (0x64, 2, 0x8887), (0x66, 2, 0xBEEF), (0x68, 2, 0xF00D), (0x6A, 2, 0x1357),
                    (0x6C, 2, 0x000A), (0x6E, 2, 0x000C), (0x70, 2, 0x1000), (0x72, 2, 0x5A5A)));
            case "cc_push_sp_arguments":
                return ResultFixture(new AsmRunSettings { BinName = binName }, result => {
                    result.Memory.UInt16[0x2000, 0x0200].Should().Be(0xFFFA,
                        "each push SP must use SP at its own instruction");
                    result.Memory.UInt16[0x2000, 0x0204].Should().Be(0xFFFE);
                });
            case "cc_argument_mutation_between_reads":
                return ResultFixture(new AsmRunSettings { BinName = binName }, result => {
                    result.Memory.UInt16[0x2000, 0x0200].Should().Be(0xAAAA,
                        "the second argument read sees the nested call's stack write");
                    result.Memory.UInt16[0x2000, 0x0202].Should().Be(0x9999);
                    result.Memory.UInt16[0x2000, 0x0204].Should().Be(0x1000);
                });
            case "cc_stack_argument_push_memory_alias":
                return ResultFixture(new AsmRunSettings { BinName = binName }, result => {
                    result.Memory.UInt16[0x2000, 0x0200].Should().Be(0x4444,
                        "the second push reads the memory slot the first push already overwrote");
                    result.Memory.UInt16[0x2000, 0x0202].Should().Be(0x1000);
                });
            case "cc_stack_argument_loop_write":
                return ResultFixture(new AsmRunSettings { BinName = binName }, result => {
                    result.Memory.UInt16[0x2000, 0x0200].Should().Be(0xAAAA,
                        "the loop back edge reaches another argument read after the nested call writes the slot");
                    result.Memory.UInt16[0x2000, 0x0202].Should().Be(0x9999);
                    result.Memory.UInt16[0x2000, 0x0204].Should().Be(0x1000);
                });
            case "cc_stack_argument_interrupt_write":
                return ResultFixture(new AsmRunSettings { BinName = binName }, result => {
                    result.Memory.UInt16[0x2000, 0x0200].Should().Be(0xAAAA,
                        "the second argument read sees the interrupt handler's stack write");
                    result.Memory.UInt16[0x2000, 0x0202].Should().Be(0x9999);
                    result.Memory.UInt16[0x2000, 0x0204].Should().Be(0x1000);
                });
            case "cc_stack_argument_timer_write":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 0x400000 }, result => {
                    result.Memory.UInt16[0x2000, 0x0200].Should().Be(0xAAAA,
                        "the second argument read sees the IRQ0 handler's stack write");
                    result.Memory.UInt16[0x2000, 0x0202].Should().Be(0x9999);
                    result.Memory.UInt16[0x2000, 0x0204].Should().Be(0x1000);
                    result.Memory.UInt8[0x2000, 0x0302].Should().Be(1,
                        "the timer tick must have been delivered while the callee waited");
                });
            case "cc_saved_registers":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName },
                    ResultRegion(0x58,
                    (0x40, 2, 0x0A0A), (0x42, 2, 0x0B0B), (0x44, 2, 0xE1E1), (0x46, 2, 0xF1F1),
                    (0x48, 2, 0x0FFC), (0x4A, 2, 0xFFFF), (0x4C, 2, 0xA1A1), (0x4E, 2, 0xB1B1),
                    (0x50, 2, 0x0007), (0x52, 2, 0xA2A2), (0x54, 2, 0xB2B2), (0x56, 2, 0x5A5A)));
            case "cc_saved_registers_xchg_escape":
                return ResultRegionFixture(new AsmRunSettings {
                        BinName = Path.GetFullPath("Resources/cpuTests/cc_saved_registers_xchg_escape.com")
                    }, ResultRegion(0x44, (0x40, 2, 0xBEEF), (0x42, 2, 0xBEEF)));
            case "cc_mov_sp_bp_epilogue":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x56,
                    (0x40, 2, 0x1234), (0x42, 2, 0x6789), (0x44, 2, 0x7777), (0x46, 2, 0x5555),
                    (0x48, 2, 0x5A5A), (0x4A, 2, 0x000B), (0x4C, 2, 0x000C), (0x4E, 2, 0x0104),
                    (0x50, 2, 0x0108), (0x52, 2, 0x0108), (0x54, 2, 0x1000)));
            case "cc_stack_frames_read_after_pop":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName },
                    ResultRegion(0x44, (0x40, 2, 0x1111), (0x42, 2, 0x1111)));
            case "cc_frame_web_typed_return":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 1000 }, result => {
                    result.Memory.UInt16[0x1000, 0x600].Should().Be(0x00FE,
                        $"{binName}: the caller's BP is the SP g's mov bp,sp left");
                    result.Memory.UInt16[0x1000, 0x602].Should().Be(0x0100,
                        $"{binName}: SP is back at its start value");
                });
            case "cc_calls_keep_stack_offset":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x44,
                    (0x40, 2, 0x1234), (0x42, 2, 0x5678)));
            case "cc_call_shapes":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x59,
                    (0x40, 2, 0x1111), (0x42, 2, 0x2222), (0x44, 2, 0xAAAA), (0x46, 2, 0xBBBB),
                    (0x48, 2, 0x000A), (0x4A, 2, 0x3456), (0x4C, 2, 0x1234),
                    (0x4E, 2, 0x0007), (0x50, 2, 0x7777), (0x52, 2, 0x0041), (0x54, 2, 0x8888),
                    (0x56, 2, 0xCAFE), (0x58, 1, 0x01)));
            case "cc_stack_offset_joins":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 10000 }, result => {
                    result.Memory.UInt16[0x2000, 0x40].Should().Be(0x000C,
                        $"{binName}: section 1, the non-negative arm");
                    result.Memory.UInt16[0x2000, 0x42].Should().Be(0xFDFE,
                        $"{binName}: section 1, the negative arm");
                    result.Memory.UInt16[0x2000, 0x44].Should().Be(0x0003,
                        $"{binName}: section 2, three leaf calls in a loop");
                    result.Memory.UInt16[0x2000, 0x46].Should().Be(0x1234,
                        $"{binName}: section 3, the argument read after a pushing loop");
                    result.Memory.UInt16[0x2000, 0x48].Should().Be(0x5678,
                        $"{binName}: section 4, the local read after a callee that pops its argument");
                    result.Memory.UInt16[0x2000, 0x4A].Should().Be(0xDDDD,
                        $"{binName}: section 5, a store through the BP the callee changed overwrites the slot pushed after the call");
                    result.Memory.UInt16[0x2000, 0x4C].Should().Be(0x0006,
                        $"{binName}: section 6, the saver doubles AX");
                    result.Memory.UInt16[0x2000, 0x4E].Should().Be(0x7777,
                        $"{binName}: section 6, the caller's BX reaches the callee's saved slot");
                    result.Memory.UInt16[0x2000, 0x602].Should().Be(0x2000, $"{binName}: start sets SS to 0x2000");
                    result.Memory.UInt16[0x2000, 0x600].Should().Be(0x1000, $"{binName}: the stack is balanced at the end");
                });
            case "cc_tail_call_refinement":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 10000 }, result => {
                    result.Memory.UInt16[0x2000, 0x40].Should().Be(0x1234,
                        $"{binName}: the interrupt handler copies BX into AX");
                    result.Memory.UInt16[0x2000, 0x42].Should().Be(0x1234,
                        $"{binName}: dropped_tail sets BX before tail-jumping to the int method");
                    result.Memory.UInt16[0x2000, 0x600].Should().Be(0x1000,
                        $"{binName}: the stack is balanced at the end");
                    result.Memory.UInt16[0x2000, 0x602].Should().Be(0x2000,
                        $"{binName}: start sets SS to 0x2000");
                });
            case "cc_untyped_call_passthrough":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 10000 }, result => {
                    result.Memory.UInt16[0x2000, 0x40].Should().Be(0x000C,
                        $"{binName}: the handler's sum reaches the caller through the untyped call");
                    result.Memory.UInt16[0x2000, 0x42].Should().Be(0x0018,
                        $"{binName}: the typed method doubles it into CX");
                    result.Memory.UInt16[0x2000, 0x600].Should().Be(0x1000, $"{binName}: the stack is balanced at the end");
                    result.Memory.UInt16[0x2000, 0x602].Should().Be(0x2000, $"{binName}: start sets SS to 0x2000");
                });
            case "dataflow_stack_save_restore":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x80,
                    (0x00, 2, 0x1234), (0x02, 2, 0x3000), (0x04, 2, 0x0002), (0x06, 2, 0x0103), (0x08, 2, 0x0100),
                    (0x0A, 2, 0xBEEF), (0x0C, 2, 0x0FFE), (0x0E, 2, 0x5A5A), (0x10, 2, 0x6B6B), (0x12, 2, 0x2222),
                    (0x14, 2, 0x0000), (0x16, 2, 0x4000), (0x18, 2, 0x0011),
                    (0x40, 2, 0xFFFF), (0x42, 2, 0x5000), (0x44, 2, 0x0002), (0x46, 2, 0x0001), (0x48, 2, 0xFFFE),
                    (0x4A, 2, 0x0001), (0x4C, 2, 0x0FFE), (0x4E, 2, 0x5A5A), (0x50, 2, 0x6B6B), (0x52, 2, 0x0000),
                    (0x54, 2, 0x4444), (0x56, 2, 0x6000), (0x58, 2, 0x0020)));
            case "dataflow_flag_definitions":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x100,
                    (0x00, 1, 1), (0x02, 2, 0x0004), (0x04, 1, 1), (0x05, 1, 1), (0x06, 2, 0x0002), (0x08, 1, 2),
                    (0x0A, 2, 0x0095), (0x0C, 1, 1), (0x0E, 2, 0x1000), (0x10, 2, 0x0003),
                    (0x40, 1, 1), (0x42, 2, 0x0000), (0x44, 1, 1), (0x45, 1, 2), (0x46, 2, 0x0005), (0x48, 1, 1),
                    (0x4A, 2, 0x0004), (0x4C, 1, 2), (0x4E, 2, 0x1000), (0x50, 2, 0x0007),
                    (0x80, 1, 2), (0x82, 2, 0x1235), (0x84, 1, 2), (0x85, 1, 2), (0x86, 2, 0x8009), (0x88, 1, 2),
                    (0x8A, 2, 0x0044), (0x8C, 1, 2), (0x8E, 2, 0x1001), (0x90, 2, 0x0012),
                    (0xC0, 1, 2), (0xC2, 2, 0x0001), (0xC4, 1, 2), (0xC5, 1, 2), (0xC6, 2, 0x0000), (0xC8, 1, 2),
                    (0xCA, 2, 0x0084), (0xCC, 1, 2), (0xCE, 2, 0x0000), (0xD0, 2, 0xFFFF)));
            case "dataflow_partial_registers":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x80,
                    (0x00, 2, 0x12CD), (0x02, 2, 0xAB34), (0x04, 4, 0x89AB1234), (0x08, 2, 0xCDAB), (0x0A, 2, 0x0735),
                    (0x0C, 2, 0xAB01), (0x0E, 2, 0x1234), (0x10, 2, 0x2200), (0x12, 2, 0xABCD), (0x14, 2, 0x2200),
                    (0x40, 2, 0x0000), (0x42, 2, 0xFFFF), (0x44, 4, 0x000000FF), (0x48, 2, 0x00FF), (0x4A, 2, 0x0700),
                    (0x4C, 2, 0xFF01), (0x4E, 2, 0x00FF), (0x50, 2, 0x2200), (0x52, 2, 0xFF00), (0x54, 2, 0x2200)));
            case "dataflow_constant_folding":
                return ResultRegionFixture(new AsmRunSettings {
                        BinName = binName, CpuModel = CpuModel.INTEL_80286 }, ResultRegion(0xE8,
                    (0x00, 2, 0xA1A1), (0x02, 2, 0x00F4), (0x04, 1, 2), (0x05, 1, 2), (0x06, 1, 1), (0x07, 1, 2),
                    (0x08, 2, 0x1357), (0x0A, 2, 0x2468), (0x0C, 2, 0xA1A1), (0x0E, 2, 0x5A5A), (0x10, 2, 0x6B6B),
                    (0x40, 2, 0xC3C3), (0x42, 2, 0x007F), (0x44, 1, 1), (0x45, 1, 1), (0x46, 1, 1), (0x47, 1, 2),
                    (0x48, 2, 0x1357), (0x4A, 2, 0x2468), (0x4C, 2, 0xA1A1), (0x4E, 2, 0x5A5A), (0x50, 2, 0x6B6B),
                    (0x80, 2, 0xA100), (0x82, 2, 0xFFFE), (0x84, 1, 2), (0x85, 1, 2), (0x86, 1, 1), (0x87, 1, 1),
                    (0x88, 2, 0x1357), (0x8A, 2, 0x2468), (0x8C, 2, 0xA1A1), (0x8E, 2, 0x5A5A), (0x90, 2, 0x6B6B),
                    (0xC0, 2, 0xC3C3), (0xC2, 2, 0x7FFF), (0xC4, 1, 2), (0xC5, 1, 1), (0xC6, 1, 2), (0xC7, 1, 2),
                    (0xC8, 2, 0x1357), (0xCA, 2, 0x2468), (0xCC, 2, 0xA1A1), (0xCE, 2, 0x5A5A), (0xD0, 2, 0x6B6B),
                    (0xD2, 1, 0x5C), (0xD4, 2, 0x7777), (0xD6, 1, 0x01), (0xD8, 2, 0xABCD),
                    (0xDA, 2, 0x9999), (0xDC, 4, 0x5A5A5A5A),
                    (0xE0, 2, 0x0847), (0xE2, 2, 0x0013), (0xE4, 2, 0x0047), (0xE6, 2, 0x0046)));
            case "dataflow_double_precision":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName },
                    DoublePrecisionRegion());
            case "dataflow_idioms":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x80,
                    (0x00, 2, 0xABCD), (0x02, 2, 0x1234), (0x04, 2, 0x1234), (0x06, 2, 0xFF80), (0x08, 2, 0x0000),
                    (0x0A, 2, 0x0080), (0x0C, 2, 0x5678), (0x0E, 2, 0x9ABC), (0x10, 2, 0x1234), (0x12, 2, 0x0000),
                    (0x14, 2, 0xABCD), (0x16, 2, 0x0000), (0x18, 2, 0x1239),
                    (0x40, 2, 0x0000), (0x42, 2, 0xFFFB), (0x44, 2, 0xFFFB), (0x46, 2, 0x007F), (0x48, 2, 0xFFFF),
                    (0x4A, 2, 0xFF7F), (0x4C, 2, 0x0001), (0x4E, 2, 0x0002), (0x50, 2, 0xFFFB), (0x52, 2, 0x0000),
                    (0x54, 2, 0x0000), (0x56, 2, 0x0000), (0x58, 2, 0x0000)));
            case "alu_dead_flags":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x200,
                    (0x000, 2, 0x0000), (0x002, 2, 0x4000), (0x004, 2, 0xC000), (0x006, 2, 0x0000), (0x008, 2, 0x0000),
                    (0x00A, 2, 0xFFFF), (0x00C, 2, 0x8000), (0x00E, 2, 0x2000), (0x010, 2, 0x8000), (0x012, 2, 0x8000),
                    (0x014, 2, 0x0800), (0x016, 2, 0x0001), (0x018, 2, 0xC000), (0x01A, 2, 0x8006), (0x01C, 2, 0x7FFA),
                    (0x01E, 2, 0x8000), (0x020, 2, 0x0001), (0x022, 2, 0x8000), (0x024, 2, 0x0001), (0x026, 2, 0x8000),
                    (0x028, 2, 0x8000), (0x02A, 1, 0x00), (0x02B, 1, 0x00), (0x02C, 4, 0x10000000), (0x030, 4, 0xFFFFFFFF),
                    (0x034, 2, 0x8000), (0x036, 2, 0x8001), (0x038, 2, 0x8001), (0x03A, 2, 0x8000), (0x03C, 2, 0x8000),
                    (0x03E, 1, 2), (0x03F, 1, 1), (0x040, 1, 1), (0x041, 1, 1), (0x042, 1, 2),
                    (0x080, 2, 0x0002), (0x082, 2, 0x0000), (0x084, 2, 0x0000), (0x086, 2, 0x0010), (0x088, 2, 0x0000),
                    (0x08A, 2, 0x0000), (0x08C, 2, 0x0000), (0x08E, 2, 0x0000), (0x090, 2, 0x0001), (0x092, 2, 0x0001),
                    (0x094, 2, 0x1000), (0x096, 2, 0x0002), (0x098, 2, 0x0000), (0x09A, 2, 0x0006), (0x09C, 2, 0xFFFC),
                    (0x09E, 2, 0x0003), (0x0A0, 2, 0x0000), (0x0A2, 2, 0xFFFD), (0x0A4, 2, 0xFFFF), (0x0A6, 2, 0x0007),
                    (0x0A8, 2, 0xFFFF), (0x0AA, 1, 0x02), (0x0AB, 1, 0x00), (0x0AC, 4, 0x02468ACF), (0x0B0, 4, 0x00000000),
                    (0x0B4, 2, 0x0001), (0x0B6, 2, 0x0002), (0x0B8, 2, 0x0002), (0x0BA, 2, 0x0001), (0x0BC, 2, 0x0001),
                    (0x0BE, 1, 1), (0x0BF, 1, 2), (0x0C0, 1, 1), (0x0C1, 1, 2), (0x0C2, 1, 1),
                    (0x100, 2, 0x0000), (0x102, 2, 0x0000), (0x104, 2, 0x0000), (0x106, 2, 0x0000), (0x108, 2, 0x0000),
                    (0x10A, 2, 0x0000), (0x10C, 2, 0x0000), (0x10E, 2, 0x0000), (0x110, 2, 0x0000), (0x112, 2, 0x0000),
                    (0x114, 2, 0x0000), (0x116, 2, 0x0001), (0x118, 2, 0x8000), (0x11A, 2, 0x0006), (0x11C, 2, 0xFFFA),
                    (0x11E, 2, 0x0000), (0x120, 2, 0x0000), (0x122, 2, 0x0000), (0x124, 2, 0x0000), (0x126, 2, 0x0000),
                    (0x128, 2, 0x0000), (0x12A, 1, 0x00), (0x12B, 1, 0x00), (0x12C, 4, 0x1FFFFFFF), (0x130, 4, 0xFFFFFFFF),
                    (0x134, 2, 0x0000), (0x136, 2, 0x0001), (0x138, 2, 0x0001), (0x13A, 2, 0x0000), (0x13C, 2, 0x0000),
                    (0x13E, 1, 2), (0x13F, 1, 2), (0x140, 1, 2), (0x141, 1, 2), (0x142, 1, 1),
                    (0x180, 2, 0xFFFE), (0x182, 2, 0x3FFF), (0x184, 2, 0x3FFF), (0x186, 2, 0xFFF0), (0x188, 2, 0x0000),
                    (0x18A, 2, 0x0000), (0x18C, 2, 0x07FF), (0x18E, 2, 0x1FFF), (0x190, 2, 0x7FFF), (0x192, 2, 0x7FFF),
                    (0x194, 2, 0xF7FF), (0x196, 2, 0xFFFE), (0x198, 2, 0x3FFF), (0x19A, 2, 0x8004), (0x19C, 2, 0x7FFA),
                    (0x19E, 2, 0x7FFD), (0x1A0, 2, 0x0001), (0x1A2, 2, 0x8003), (0x1A4, 2, 0xFFFE), (0x1A6, 2, 0x7FF9),
                    (0x1A8, 2, 0x8001), (0x1AA, 1, 0xFE), (0x1AB, 1, 0xFF), (0x1AC, 4, 0x00000000), (0x1B0, 4, 0x00000000),
                    (0x1B4, 2, 0x7FFF), (0x1B6, 2, 0x8000), (0x1B8, 2, 0x8000), (0x1BA, 2, 0x7FFF), (0x1BC, 2, 0x7FFF),
                    (0x1BE, 1, 1), (0x1BF, 1, 2), (0x1C0, 1, 1), (0x1C1, 1, 2), (0x1C2, 1, 2)));
            case "dataflow_shift_chains":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x80,
                    (0x00, 2, 0x1000), (0x02, 2, 0x0000), (0x04, 4, 0x00000000), (0x08, 4, 0x00000000),
                    (0x0C, 2, 0xFFFF), (0x0E, 4, 0xFFFFFFFF), (0x12, 2, 0x2000), (0x14, 2, 0x0001),
                    (0x16, 2, 0x6000), (0x18, 4, 0x00800001), (0x1C, 2, 0x4000), (0x1E, 2, 0x2000),
                    (0x20, 2, 0x0001), (0x22, 1, 0x01), (0x24, 2, 0x4000), (0x26, 1, 0x00), (0x27, 1, 0x00),
                    (0x28, 2, 0x2000),
                    (0x40, 2, 0x0FFF), (0x42, 2, 0x0000), (0x44, 4, 0x00000000), (0x48, 4, 0x00000000),
                    (0x4C, 2, 0x0000), (0x4E, 4, 0x00000000), (0x52, 2, 0x1FFF), (0x54, 2, 0x7FFF),
                    (0x56, 2, 0x1FFF), (0x58, 4, 0x00120034), (0x5C, 2, 0x3FFF), (0x5E, 2, 0x1FFF),
                    (0x60, 2, 0x7FFF), (0x62, 1, 0x00), (0x64, 2, 0x3FFF), (0x66, 1, 0x00), (0x67, 1, 0xFF),
                    (0x68, 2, 0x0FFF)));
            case "dataflow_expression_propagation":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x80,
                    (0x00, 2, 0x0000), (0x02, 2, 0x0000), (0x04, 2, 0x0000), (0x06, 2, 0x0000), (0x08, 1, 0x00),
                    (0x0A, 2, 0x0000), (0x0C, 2, 0xABCD), (0x0E, 2, 0xABCE), (0x10, 2, 0xFFFF), (0x12, 2, 0xABCD),
                    (0x14, 2, 0xFFFF), (0x16, 2, 0x7777), (0x18, 2, 0x1111), (0x1A, 2, 0x2222), (0x1C, 2, 0xABCC),
                    (0x1E, 2, 0xABCC), (0x20, 2, 0x0005), (0x22, 2, 0xAB01), (0x24, 2, 0xFFFF), (0x26, 2, 0x2200),
                    (0x28, 1, 2), (0x2A, 2, 0x55E7), (0x2C, 2, 0x0001), (0x2E, 2, 0x0005), (0x30, 2, 0x0001),
                    (0x40, 2, 0x4000), (0x42, 2, 0x4000), (0x44, 2, 0x4000), (0x46, 2, 0x0000), (0x48, 1, 0x49),
                    (0x4A, 2, 0xC000), (0x4C, 2, 0x00FE), (0x4E, 2, 0x00FF), (0x50, 2, 0x7FFF), (0x52, 2, 0x00FE),
                    (0x54, 2, 0x7FFF), (0x56, 2, 0x7777), (0x58, 2, 0x1111), (0x5A, 2, 0x2222), (0x5C, 2, 0x80FD),
                    (0x5E, 2, 0x80FD), (0x60, 2, 0x0005), (0x62, 2, 0x0001), (0x64, 2, 0x7FFF), (0x66, 2, 0x2200),
                    (0x68, 1, 1), (0x6A, 2, 0x007F), (0x6C, 2, 0x8001), (0x6E, 2, 0x0005), (0x70, 2, 0x0001)));
            case "dataflow_forwarded_register_read":
                // The input lives in RAM the oracle seeds, so the generator cannot fold it: EAX is
                // stored, the store is forwarded into the EBX reload and the result still must hold
                // the input after both registers are overwritten.
                return ResultRegionFixture(new AsmRunSettings {
                    BinName = binName,
                    ConfigureMachine = machine =>
                        machine.Memory.UInt32[0x2000, 0x0800] = 0x12345678
                }, ResultRegion(0x104, (0x100, 4, 0x12345678)));
            case "dataflow_interrupt_boundaries":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName, MaxCycles = 0xFFFFFFF }, ResultRegion(0x80,
                    (0x00, 2, 0x0010), (0x02, 2, 0x0004), (0x04, 2, 0x0007), (0x06, 2, 0x0064), (0x08, 2, 0x0E16),
                    (0x0A, 2, 0x1003), (0x0C, 2, 0x0000), (0x0E, 2, 0x1000), (0x10, 2, 0x1002), (0x12, 2, 0x7708),
                    (0x14, 2, 0x0E1E), (0x16, 2, 0x0E2E), (0x18, 2, 0x0E42), (0x1A, 2, 0xBEEF),
                    (0x40, 2, 0x0005), (0x42, 2, 0x0000), (0x44, 2, 0x0004), (0x46, 2, 0x0000), (0x48, 2, 0x0E16),
                    (0x4A, 2, 0x0002), (0x4C, 2, 0x0000), (0x4E, 2, 0xFFFF), (0x50, 2, 0x0001), (0x52, 2, 0x7702),
                    (0x54, 2, 0x0E1E), (0x56, 2, 0x0E2E), (0x58, 2, 0x0E42), (0x5A, 2, 0x0102)));
            case "dataflow_rewrite_traps":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x80,
                    (0x00, 4, 0x89ABCDEF), (0x04, 4, 0x00001234), (0x08, 2, 0x0005), (0x0A, 1, 0x00),
                    (0x0C, 2, 0x0000), (0x0E, 2, 0x0001),
                    (0x40, 4, 0x11223344), (0x44, 4, 0x00005678), (0x48, 2, 0x9905), (0x4A, 1, 0x99),
                    (0x4C, 2, 0x0001), (0x4E, 2, 0x0000)));
            case "dataflow_alias_traps":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x58,
                    (0x00, 1, 0x12), (0x01, 1, 0x34), (0x02, 1, 0x12), (0x10, 1, 0x34),
                    (0x11, 1, 0x12),
                    (0x06, 2, 0x2222), (0x08, 2, 0x3333),
                    (0x40, 2, 0x002A), (0x42, 2, 0x002A), (0x44, 2, 0x002A),
                    (0x4A, 2, 0x2222), (0x4C, 2, 0x3333), (0x4E, 1, 0x11),
                    (0x50, 1, 0x11), (0x51, 1, 0x22), (0x52, 1, 0x44), (0x53, 1, 0x88),
                    (0x54, 2, 0x0055),
                    (0x56, 1, 0x22), (0x57, 1, 0x00)));
            case "dataflow_alias_traps_286":
                return DataflowAliasTraps286(binName);
            case "dataflow_io_barrier":
                // The Sound Blaster's DSP E2h command registers a DMA callback that writes the
                // computed E2 value into the channel's buffer when the program unmasks channel 1,
                // synchronously inside the mask-register port write. 22h at ds:[301h] is the value
                // the IOB-2 compare must see before that port call.
                return ResultRegionFixture(new AsmRunSettings {
                    BinName = binName,
                    SbType = SbType.SBPro2,
                    ConfigureMachine = machine =>
                        machine.Memory.UInt8[0x2000, 0x0301] = 0x22
                }, ResultRegion(0x48,
                    (0x40, 1, 0x40), (0x41, 1, 0x33), (0x42, 1, 0x40), (0x43, 1, 0xE5)));
            case "dataflow_device_order":
                // The mode-1 write at es:[2] copies the latches the last device read loaded:
                // es:[1]'s planes 55h/66h/77h/99h, not es:[0]'s 11h/22h/44h/88h. A merge that
                // moves the read of es:[0] past the read of es:[1] leaves the wrong latches.
                return ResultRegionFixture(new AsmRunSettings { BinName = binName },
                    ResultRegion(0x4C,
                        (0x40, 4, 0x00005511), (0x44, 1, 0x55),
                        (0x48, 1, 0x55), (0x49, 1, 0x66), (0x4A, 1, 0x77), (0x4B, 1, 0x99)));
            case "dataflow_stack_vram":
                // With SS = A000h under write mode 1, push ax stores the latches and pop bx
                // reads the planes: BX is 5555h, not the pushed 1234h. A pair printed as an
                // assignment would deliver AX and drop the write's plane effect.
                return ResultRegionFixture(new AsmRunSettings { BinName = binName },
                    ResultRegion(0x45,
                        (0x40, 1, 0x55),
                        (0x41, 1, 0x55), (0x42, 1, 0x66), (0x43, 1, 0x77), (0x44, 1, 0x99)));
            case "dataflow_ram_policy":
                // The proved-RAM read forwards in both modes; the unknown-segment stores and
                // reads (20h-23h) keep their runtime bytes under the relaxation because es = 2000h
                // is real RAM; the proved device overwrite stays exact.
                return ResultRegionFixture(new AsmRunSettings { BinName = binName },
                    ResultRegion(0x64,
                        (0x20, 1, 0xAA), (0x21, 1, 0xBB), (0x22, 1, 0x77), (0x23, 1, 0x88),
                        (0x40, 2, 0x1234), (0x42, 2, 0xBBAA), (0x44, 2, 0x8877),
                        (0x62, 2, 0x2000)));
            case "dataflow_overwritten_stores":
                // The first stores of the kept sections each leave a byte an observer reads:
                // the aliased read (46h), the callee (48h), the int 0 handler (4Ah). A removal
                // that misses its condition shows as 0x2222 or 0x0000 there instead.
                return ResultRegionFixture(new AsmRunSettings { BinName = binName },
                    ResultRegion(0x66,
                        (0x20, 2, 0x2222), (0x22, 2, 0x3333), (0x24, 2, 0x1155),
                        (0x26, 2, 0x2222), (0x28, 2, 0x2222), (0x2A, 2, 0x2222),
                        (0x32, 2, 0x2222),
                        (0x34, 2, 0x2222), (0x36, 2, 0x2222), (0x38, 2, 0x2222),
                        (0x3A, 2, 0x1111), (0x3C, 2, 0x2222), (0x3E, 2, 0x2222),
                        (0x40, 2, 0x2222), (0x42, 2, 0x3333), (0x44, 2, 0x1155),
                        (0x46, 2, 0x1111), (0x48, 2, 0x1111), (0x4A, 2, 0x1111),
                        (0x4C, 2, 0x2222), (0x4E, 2, 0x2222), (0x50, 2, 0x2222),
                        (0x52, 2, 0x2222), (0x54, 2, 0x2222), (0x56, 2, 0x1111),
                        (0x58, 2, 0x2222), (0x5A, 2, 0x1111), (0x5C, 2, 0x1111),
                        (0x60, 2, 0x2222), (0x62, 2, 0x2222), (0x64, 2, 0x1111)));
            case "dataflow_compiler_idioms":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName },
                    CompilerIdiomsRegion());
            case "dataflow_arithmetic_idioms":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName },
                    ArithmeticIdiomsRegion());
            case "dataflow_joined_memory":
                return ResultRegionFixture(new AsmRunSettings {
                    BinName = binName,
                    ConfigureMachine = machine => {
                        machine.Memory.UInt32[0x2000, 0x0800] = 0x89ABCDEF;
                        machine.Memory.UInt32[0x2000, 0x0804] = 0x01234567;
                        machine.Memory.UInt16[0x2100, 0xFFFE] = 0xA55A;
                        machine.Memory.UInt16[0x2100, 0x0000] = 0xCAFE;
                    }
                }, JoinedMemoryRegion());
            case "dataflow_wide_conditions":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName },
                    WideConditionsRegion());
            case "dataflow_wide_operations":
                return ResultRegionFixture(new AsmRunSettings {
                    BinName = binName,
                    MaxCycles = 2000000,
                    CpuModel = CpuModel.INTEL_80286,
                    ConfigureMachine = machine =>
                        machine.CpuState.Flags.CpuModel = CpuModel.INTEL_80286
                }, WideOperationsRegion());
            case "dataflow_legality_traps":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x96,
                    (0x00, 2, 0x0001), (0x02, 2, 0x00EF), (0x04, 2, 0x0004), (0x08, 1, 0x01),
                    (0x0A, 1, 0x97), (0x0C, 2, 0x0001), (0x0E, 2, 0x0002), (0x10, 2, 0x0001),
                    (0x12, 2, 0xBEEF), (0x14, 2, 0x0000), (0x16, 1, 0x11), (0x18, 2, 0x0012),
                    (0x06, 2, 0x0041), (0x1A, 2, 0xBBBB), (0x1E, 2, 0x00A1), (0x22, 2, 0x0000),
                    (0x26, 2, 0x3344), (0x28, 2, 0x0042), (0x2A, 2, 0x0E6F), (0x2C, 2, 0x00A5),
                    (0x2E, 2, 0x1234), (0x38, 2, 0x1234), (0x3A, 2, 0x0007),
                    (0x3C, 4, 0x12340009), (0x30, 4, 0xAABB0077),
                    (0x09, 1, 0x55), (0x0B, 1, 0x66), (0x17, 1, 0x77), (0x1C, 1, 0xAA),
                    (0x0D, 1, 0x11),
                    (0x20, 2, 0x0000), (0x24, 2, 0x0000),
                    (0x40, 2, 0x0002), (0x42, 2, 0x01CD), (0x44, 2, 0x0008), (0x48, 1, 0x00),
                    (0x4A, 1, 0x02), (0x4C, 2, 0x0001), (0x4E, 2, 0x0000), (0x50, 2, 0x0001),
                    (0x52, 2, 0xBEEF), (0x54, 2, 0x0001), (0x56, 1, 0x99), (0x58, 2, 0x0012),
                    (0x46, 2, 0x0055), (0x5A, 2, 0xBBBB), (0x5E, 2, 0x00C3), (0x62, 2, 0x0001),
                    (0x66, 2, 0x3344), (0x68, 2, 0x0042), (0x6A, 2, 0x0E6F), (0x6C, 2, 0x00A5),
                    (0x6E, 2, 0x1234), (0x78, 2, 0x1234), (0x7A, 2, 0x0007),
                    (0x74, 2, 0x0000), (0x76, 2, 0x0076),
                    (0x7C, 4, 0x12340009), (0x70, 4, 0xAABB0077),
                    (0x49, 1, 0x55), (0x4B, 1, 0x66), (0x57, 1, 0x77), (0x5C, 1, 0xAA),
                    (0x4D, 1, 0x11),
                    (0x60, 2, 0x0000), (0x64, 2, 0x0000),
                    (0x80, 2, 0x1234), (0x82, 2, 0x7856), (0x84, 2, 0x009E),
                    (0x86, 2, 0x0107), (0x88, 2, 0x0407), (0x8A, 2, 0x0000),
                    (0x8C, 2, 0x0007), (0x8E, 2, 0x009A), (0x90, 2, 0x009A),
                    (0x92, 2, 0x0077), (0x94, 1, 0x77)));
            case "data_globals":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x53,
                    (0x10, 1, 0x11), (0x11, 1, 0x22), (0x12, 1, 0x33),
                    (0x20, 1, 0x42), (0x22, 2, 0x1234), (0x24, 4, 0xAABBCCDD), (0x28, 2, 0xBEEF),
                    (0x30, 1, 0x99), (0x31, 1, 0x77), (0x32, 2, 0x5555),
                    (0x40, 1, 0x42), (0x41, 2, 0x1234), (0x43, 4, 0xAABBCCDD), (0x47, 1, 0xEF),
                    (0x48, 2, 0xBEEF), (0x4A, 2, 0x2211), (0x4C, 2, 0x3322), (0x4E, 2, 0x7777),
                    (0x50, 2, 0x5555), (0x52, 1, 0x99)));
            case "data_segment_values":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName,
                        MaxCycles = 300000, CpuModel = CpuModel.INTEL_80286,
                        ConfigureMachine = machine =>
                            machine.CpuState.Flags.CpuModel = CpuModel.INTEL_80286 },
                    ResultRegion(0x98,
                    (0x40, 2, 0x1111), (0x42, 2, 0x1111), (0x44, 1, 0x22), (0x45, 1, 0x33),
                    (0x46, 1, 0x55), (0x47, 1, 0x55), (0x48, 1, 0x44), (0x49, 1, 0x55),
                    (0x4A, 1, 0x66), (0x4B, 1, 0x88), (0x4C, 1, 0x99), (0x4D, 1, 0xAA),
                    (0x4E, 1, 0xBB), (0x4F, 1, 0xDD), (0x50, 1, 0x22), (0x51, 1, 0x44),
                    (0x52, 1, 0x55), (0x53, 1, 0x44), (0x54, 1, 0x55), (0x55, 1, 0x55),
                    (0x56, 1, 0x66), (0x57, 1, 0x42), (0x58, 1, 0x77), (0x59, 1, 0x44),
                    (0x5A, 1, 0xE2), (0x5B, 1, 0x66), (0x5C, 1, 0xD4), (0x10, 1, 0xE1),
                    (0x60, 2, 0x2211), (0x62, 1, 0x44), (0x63, 1, 0x77), (0x64, 1, 0x99),
                    (0x65, 1, 0xBB), (0x67, 1, 0xDD), (0x68, 1, 0x11), (0x6A, 4, 0x20015678),
                    (0x71, 1, 0x33), (0x72, 1, 0x55), (0x73, 1, 0x88), (0x74, 1, 0xAA),
                    (0x77, 1, 0xCC), (0x78, 1, 0x22), (0x82, 1, 0x66),
                    (0x83, 1, 0x44), (0x84, 1, 0x0C), (0x85, 1, 0x00),
                    (0x90, 4, 0x30000000), (0x94, 4, 0x40000000)));
            case "data_tables":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName,
                        CpuModel = CpuModel.INTEL_80286,
                        ConfigureMachine = machine =>
                            machine.CpuState.Flags.CpuModel = CpuModel.INTEL_80286 },
                    ResultRegion(0x4D,
                    (0x40, 1, 0x1E), (0x41, 2, 0x2222), (0x43, 2, 0x1234), (0x45, 2, 0x5678),
                    (0x47, 1, 0x03), (0x48, 1, 0x0D), (0x49, 1, 0x5C),
                    (0x4A, 1, 0x01), (0x4B, 2, 0x1234)));
            case "data_strings":
                return ResultRegionFixture(new AsmRunSettings {
                        BinName = Path.GetFullPath("Resources/cpuTests/data_strings.com"),
                        InstallInterruptVectors = true
                    }, ResultRegion(0x4A,
                    (0x40, 2, 0x0900), (0x42, 2, 0x0004), (0x44, 1, 0x00), (0x45, 2, 0x0002),
                    (0x47, 1, 0x01), (0x48, 2, 0x0901), (0x49, 1, 0x02)));
            case "data_segments":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x4B,
                    (0x40, 2, 0xF100), (0x42, 2, 0xF200), (0x44, 1, 0x00), (0x45, 1, 0x42),
                    (0x46, 1, 0x24), (0x47, 2, 0xABCD), (0x49, 2, 0x0000)));
            case "data_jump_tables":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, DataJumpTablesRegion(false));
            case "interrupt_handler_partial_inputs":
                return ResultRegionFixture(new AsmRunSettings {
                        BinName = binName, MaxCycles = 0x400000 },
                    ResultRegion(0x51,
                    (0x40, 1, 0x5A), (0x41, 1, 0x6B), (0x42, 1, 0x01),
                    (0x50, 1, 0x01)));
            case "interrupt_call_pushed_flags":
                return ResultFixture(new AsmRunSettings { BinName = binName, MaxCycles = 10000 }, result => {
                    (result.Memory.UInt16[0x2000, 0x40] & 0x0FD5).Should().Be(0x0445,
                        $"{binName}: section 1 pushes ZF and PF from sub, CF from stc, DF from std");
                    (result.Memory.UInt16[0x2000, 0x42] & 0x0FD5).Should().Be(0x0091,
                        $"{binName}: section 2 pushes CF, SF, AF from cmp");
                    (result.Memory.UInt16[0x2000, 0x44] & 0x0FD5).Should().Be(0x0894,
                        $"{binName}: section 3 pushes OF, SF, AF, PF from add inside a near call");
                    (result.Memory.UInt16[0x2000, 0x46] & 0x0FD5).Should().Be(0x0495,
                        $"{binName}: section 4 pushes CF, PF, AF, SF from the caller's sub and DF from std into an int inside the called method");
                    result.Memory.UInt16[0x2000, 0x50].Should().Be(0x48, $"{binName}: four handler stores advance the result offset");
                    result.Memory.UInt16[0x2000, 0x602].Should().Be(0x2000, $"{binName}: start sets SS to 0x2000");
                    result.Memory.UInt16[0x2000, 0x600].Should().Be(0x1000, $"{binName}: the stack is balanced at the end");
                });
            case "data_global_offset_fault":
                return ResultRegionFixture(new AsmRunSettings {
                        BinName = binName, CpuModel = CpuModel.INTEL_80386 },
                    ResultRegion(0x46,
                    (0x00, 2, 0x1234),
                    (0x40, 2, 0x0002), (0x42, 2, 0x5678), (0x44, 2, 0x1234)));
            case "data_jump_tables_segments":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName },
                    ResultRegion(0x48,
                    (0x40, 2, 0x0002), (0x42, 2, 0x0002), (0x44, 2, 0x0002), (0x46, 2, 0x0002)));
            case "register_locals":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x92,
                    (0x40, 2, 0x1111), (0x42, 2, 0x2222), (0x44, 1, 0x34), (0x45, 2, 0x4445),
                    (0x47, 2, 0x6666), (0x49, 2, 0x0001), (0x4B, 1, 0x77), (0x4C, 2, 0x1111),
                    (0x4E, 2, 0x2222), (0x50, 2, 0x1234), (0x52, 2, 0x5555), (0x54, 1, 0x37),
                    (0x56, 2, 0x5555), (0x58, 2, 0x1111), (0x5A, 2, 0x4444), (0x5C, 2, 0x0001),
                    (0x5E, 2, 0x4444), (0x60, 2, 0x0000), (0x62, 1, 0x01), (0x63, 1, 0x01),
                    (0x64, 1, 0x00), (0x65, 1, 0x00), (0x66, 1, 0x00), (0x67, 1, 0x00),
                    (0x68, 1, 0x01), (0x69, 1, 0x01), (0x6A, 2, 0xFFF8), (0x6C, 2, 0x7FF8),
                    (0x70, 2, 0x3333), (0x72, 2, 0x0000), (0x74, 2, 0x1233), (0x76, 1, 0x33),
                    (0x78, 2, 0x0071), (0x7A, 2, 0x0002), (0x7C, 1, 0x71), (0x7E, 2, 0x0071),
                    (0x80, 2, 0xFFD0), (0x82, 2, 0xFFFF), (0x84, 1, 0x01), (0x85, 1, 0x01),
                    (0x86, 2, 0xFFF0), (0x88, 2, 0x0000), (0x8A, 1, 0x01), (0x8C, 2, 0x0000),
                    (0x8E, 2, 0x0002), (0x90, 2, 0x3333)));
            case "register_locals_across":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName, MaxCycles = 0xFFFFFFF }, ResultRegion(0xB2,
                    (0x40, 2, 0x2222), (0x42, 2, 0x0060), (0x44, 2, 0x0006), (0x46, 2, 0x4444),
                    (0x48, 2, 0x5555), (0x4A, 2, 0x7777), (0x4C, 2, 0x8888), (0x4E, 2, 0xBE20),
                    (0x50, 2, 0x0016), (0x52, 2, 0x000D), (0x54, 2, 0xBEEF),
                    (0x58, 2, 0x5555), (0x5A, 2, 0x5555), (0x5C, 2, 0x5555), (0x5E, 2, 0x5555),
                    (0x60, 2, 0x5555), (0x62, 1, 0x01), (0x64, 2, 0x1111), (0x66, 2, 0x1111),
                    (0x6A, 1, 0x02), (0x6C, 2, 0x2222), (0x6E, 2, 0x2222),
                    (0x7C, 2, 0x5500), (0x7E, 2, 0x0099),
                    (0x90, 2, 0x0042), (0x92, 1, 0x8B),
                    (0x94, 2, 0x0040), (0x96, 2, 0x7777),
                    (0x9A, 2, 0x0040), (0x9C, 2, 0x0040), (0x9E, 2, 0xBE20)));
            case "save_restore_pairs":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x68,
                    (0x40, 2, 0x1111), (0x42, 2, 0x0099), (0x44, 2, 0x3333), (0x46, 2, 0x5555),
                    (0x48, 2, 0x4444), (0x4A, 2, 0x0FFE), (0x4C, 2, 0x6666), (0x4E, 2, 0x7777),
                    (0x50, 2, 0x8888), (0x52, 2, 0x1111), (0x54, 2, 0x1113), (0x56, 2, 0x0202),
                    (0x58, 2, 0x0FFE), (0x5A, 2, 0x1357), (0x5C, 2, 0x2468), (0x5E, 2, 0x3579),
                    (0x60, 2, 0x9ABC), (0x62, 2, 0x5151), (0x64, 2, 0x6262), (0x66, 2, 0x7373)));
            case "if_conversion":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x5C,
                    (0x40, 2, 0x0001), (0x42, 2, 0x1200), (0x44, 1, 0xFF), (0x45, 1, 0x00),
                    (0x46, 1, 0x00), (0x47, 2, 0x0009), (0x49, 1, 0x01), (0x4A, 2, 0xFFFF),
                    (0x4C, 2, 0x0100), (0x4E, 2, 0x0046), (0x50, 1, 0x01), (0x51, 2, 0x2222),
                    (0x53, 2, 0x1111), (0x55, 1, 0x00), (0x56, 2, 0x1234), (0x58, 2, 0x1234),
                    (0x5A, 2, 0x0001)));
            case "int_service_calls":
                return ResultRegionFixture(new AsmRunSettings {
                        BinName = Path.GetFullPath("Resources/cpuTests/int_service_calls.com"),
                        InstallInterruptVectors = true
                    }, ResultRegion(0x98,
                    (0x40, 2, 0x0005), (0x42, 2, 0xFF00), (0x44, 2, 0x0000),
                    (0x46, 2, 0x3333), (0x48, 2, 0x4444),
                    (0x4A, 1, 0x00), (0x4B, 1, 0x02),
                    (0x4C, 2, 0x0002), (0x4E, 2, 0xF00D),
                    (0x50, 2, 0xBEEF),
                    (0x52, 2, 0x018C), (0x54, 2, 0x016F), (0x56, 2, 0x0002),
                    (0x58, 2, 0x0005), (0x5A, 2, 0x0276),
                    (0x5C, 2, 0x1234), (0x5E, 2, 0x5678),
                    (0x60, 2, 0x1234), (0x62, 2, 0x5678),
                    (0x64, 2, 0x0005), (0x66, 2, 0xFF00),
                    (0x68, 2, 0xFF01), (0x6A, 2, 0x0000), (0x6C, 2, 0x0000),
                    (0x6E, 2, 0x4000), (0x70, 2, 0x0000), (0x72, 2, 0x3334),
                    (0x74, 2, 0x0005), (0x76, 2, 0xFF00), (0x78, 2, 0x1234),
                    (0x7A, 2, 0x5678), (0x7C, 1, 0xFE), (0x7E, 1, 0x24),
                    (0x80, 2, 0x80D3), (0x82, 1, 0x59), (0x83, 1, 0x5A),
                    (0x84, 2, 0xBEEF),
                    (0x86, 2, 0x675A), (0x88, 2, 0x0000),
                    (0x8A, 2, 0x1234), (0x8C, 2, 0xBEEF), (0x8E, 2, 0x0001),
                    (0x90, 2, 0x0001), (0x92, 2, 0x0001), (0x94, 2, 0x0001),
                    (0x96, 2, 0x1234)));
            case "interrupt_contract_unseen_handler":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x4A,
                    (0x40, 2, 0x0042), (0x42, 2, 0x0042), (0x44, 2, 0x0042), (0x46, 2, 0x0042),
                    (0x48, 2, 0x0042)));
            case "interrupt_contract_unseen_1c_handler":
                return ResultRegionFixture(new AsmRunSettings {
                        BinName = binName, InstallInterruptVectors = true }, ResultRegion(0x4A,
                    (0x40, 2, 0x0042), (0x42, 2, 0x0042), (0x44, 2, 0x0042), (0x46, 2, 0x0042),
                    (0x48, 2, 0x0042)));
            case "instruction_coverage_386":
                return ResultRegionFixture(new AsmRunSettings { BinName = binName }, ResultRegion(0x50,
                    (0x00, 1, 1), (0x01, 1, 0), (0x02, 1, 1), (0x03, 1, 0), (0x04, 2, 0x01E1), (0x06, 2, 0x0009),
                    (0x08, 2, 0x000B), (0x0A, 2, 0x234A), (0x0C, 2, 0xD123), (0x0E, 2, 0x000C), (0x10, 2, 0x0005),
                    (0x12, 2, 0x0009), (0x14, 2, 0x0009), (0x16, 4, 0x78563412), (0x1A, 2, 0x0004), (0x1C, 2, 0x0000),
                    (0x1E, 2, 0x1234), (0x20, 2, 0x0001), (0x22, 2, 0x0085), (0x24, 2, 0xFF85), (0x26, 4, 0xFFFF8001),
                    (0x2A, 4, 0x00008001), (0x2E, 4, 0xFFFF8000), (0x32, 4, 0xFFFFFFFF), (0x36, 2, 0x0001),
                    (0x38, 2, 0x0002), (0x3A, 2, 0x0003), (0x3C, 2, 0x1000), (0x3E, 2, 0x0005),
                    (0x40, 1, 1), (0x41, 1, 0), (0x42, 1, 1), (0x43, 1, 0), (0x44, 1, 1), (0x45, 1, 0), (0x46, 1, 1),
                    (0x47, 1, 0), (0x48, 1, 1), (0x49, 1, 0), (0x4A, 1, 0), (0x4B, 1, 1), (0x4C, 1, 1), (0x4D, 1, 0)));
            default:
                throw new ArgumentOutOfRangeException(nameof(binName), binName, "Unknown partition fixture.");
        }
    }

    /// <summary>Runs partition_mutual_recursion_unwind: both mutually recursive functions reached their done marker.</summary>
    public static AsmFixture PartitionMutualRecursionUnwind() {
        byte[] expectedMemory = new byte[0x12];
        expectedMemory[0x10] = 0xAA; // function_a_done marker
        expectedMemory[0x11] = 0xBB; // function_b_done marker
        AsmRunSettings settings = new() {
            BinName = "partition_mutual_recursion_unwind",
            MaxCycles = 10000
        };
        return MemoryFixture(settings, expectedMemory)
            .WithEngineAssertions(AsmScenarioEngineAssertions.PartitionMutualRecursionUnwind);
    }

    /// <summary>Runs selfmodifycalltarget: every self-modified call-target variant reached its marker.</summary>
    public static AsmFixture SelfModifyCallTarget() {
        byte[] expectedMemory = new byte[0x13];
        expectedMemory[0x10] = 0xAA; // variant A marker
        expectedMemory[0x11] = 0xBB; // variant B marker
        expectedMemory[0x12] = 0xCC; // variant C marker
        AsmRunSettings settings = new() {
            BinName = "selfmodifycalltarget",
            MaxCycles = 20000
        };
        return MemoryFixture(settings, expectedMemory)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SelfModifyCallTarget);
    }

    /// <summary>Runs multimisalignedcall: the dispatcher ran three times and every continuation wrote its marker.</summary>
    public static AsmFixture MultiMisalignedCall() {
        byte[] expectedMemory = new byte[0x13];
        expectedMemory[0x00] = 0x03; // counter reached 3 (three dispatcher runs)
        expectedMemory[0x10] = 0xAA; // cont0 marker
        expectedMemory[0x11] = 0xBB; // cont1 marker
        expectedMemory[0x12] = 0xCC; // cont2 marker
        AsmRunSettings settings = new() {
            BinName = "multimisalignedcall",
            MaxCycles = 10000
        };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs redirectedreturn: the emulator-style int skipped its operand byte 300 times and every part wrote its marker.</summary>
    public static AsmFixture RedirectedReturn() {
        byte[] expectedMemory = new byte[0x13];
        expectedMemory[0x00] = 0x2C; // loop counter low byte = 300
        expectedMemory[0x01] = 0x01; // loop counter high byte
        expectedMemory[0x10] = 0xAA; // int loop marker
        expectedMemory[0x11] = 0xBB; // near-called int marker
        expectedMemory[0x12] = 0xCC; // ret 2 marker
        AsmRunSettings settings = new() {
            BinName = "redirectedreturn",
            MaxCycles = 50000
        };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs stalestackframes: a push/ret jump at a stale frame's level links no call, both iterations and both markers complete.</summary>
    public static AsmFixture StaleStackFrames() {
        byte[] expectedMemory = new byte[0x12];
        expectedMemory[0x00] = 0x02; // two main-loop iterations ran
        expectedMemory[0x10] = 0xAA; // B's push/ret jump target marker
        expectedMemory[0x11] = 0xBB; // returned from B marker
        AsmRunSettings settings = new() {
            BinName = "stalestackframes",
            MaxCycles = 10000
        };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs convention_conditional_flag_input: the four stored DL bytes prove the callee's
    /// <c>setc</c> sees the caller's CF when <c>shl ax,cl</c> leaves it unchanged (CL=0).</summary>
    public static AsmFixture ConventionConditionalFlagInput() {
        return ResultFixture(new AsmRunSettings { BinName = "convention_conditional_flag_input", MaxCycles = 1000 }, result => {
            result.Memory.UInt8[0x2000, 0x0200].Should().Be(1, "cl=0: shl keeps CF, setc reads the caller's stc");
            result.Memory.UInt8[0x2000, 0x0201].Should().Be(0, "cl=0: shl keeps CF, setc reads the caller's clc");
            result.Memory.UInt8[0x2000, 0x0202].Should().Be(1, "cl=1: shl shifts out the top bit of 8000h");
            result.Memory.UInt8[0x2000, 0x0203].Should().Be(0, "cl=1: shl shifts out the top bit of 1");
        });
    }

    /// <summary>Runs convention_return_outputs: the stored results prove a return exit keeps the
    /// flags and writes callers (and redirected-return landings) observe and drops the rest. The
    /// strict gate proves s6_si_dead's promoted SI local is still written back at its ret: no
    /// caller reads SI, but the terminal hlt observes it.</summary>
    public static AsmFixture ConventionReturnOutputs() {
        return ResultFixture(new AsmRunSettings { BinName = "convention_return_outputs", MaxCycles = 1000 }, result => {
            result.Memory.UInt16[0x2000, 0x0200].Should().Be(0x0101, "add ax,[0400h] runs even when its flags are dead");
            result.Memory.UInt8[0x2000, 0x0202].Should().Be(1, "the caller reads CF after the call, so the callee's stc survives");
            result.Memory.UInt16[0x2000, 0x0204].Should().Be(5, "the caller stores DX, so the callee's DX write survives");
            result.Memory.UInt16[0x2000, 0x0206].Should().Be(9, "the caller overwrites DX without reading it, so the earlier write is dead");
            result.Memory.UInt16[0x2000, 0x0208].Should().Be(0x1234, "call way in: CX survives");
            result.Memory.UInt16[0x2000, 0x020A].Should().Be(0x1234, "jump way in: CX survives too (non-call way keeps all outputs)");
            result.Memory.UInt16[0x2000, 0x0214].Should().Be(0x55AA,
                "the redirected ret lands on an entry that reads BX, so the callee's BX write survives");
            result.Memory.UInt16[0x2000, 0x0216].Should().Be(0x0101,
                "AX = DX is read by the return but DX is redefined before the ret: the merge is refused and AX keeps the popped value");
            result.Memory.UInt16[0x2000, 0x021E].Should().Be(9,
                "the caller reads DX, so the callee's DX redefinition stays live and still re-versions the operand");
            result.Memory.UInt16[0x2000, 0x0218].Should().Be(0x0100,
                "AX = [si] is read by the return but a store to [si] lies between: the merge is refused and AX keeps the loaded value");
        });
    }

    /// <summary>Runs convention_resolved_calls: the stored results prove a resolved call gets the
    /// callee's convention as its summary - needed reads and flag writes survive, dead writes go -
    /// while a call that can reach a fault edge stays conservative, and the hardware contract
    /// keeps a register the callee's event checks read for the interrupt handler.</summary>
    public static AsmFixture ConventionResolvedCalls() {
        return ResultFixture(new AsmRunSettings { BinName = "convention_resolved_calls", MaxCycles = 1000000 }, result => {
            result.Memory.UInt16[0x2000, 0x0300].Should().Be(0x1111, "the callee reads BX, so the caller's write survives");
            result.Memory.UInt16[0x2000, 0x0302].Should().Be(9, "the callee does not read CX and the caller overwrites it: the earlier write is dead");
            result.Memory.UInt8[0x2000, 0x030A].Should().Be(1, "the callee's stc stays observable through the call's may-write, so jc sees it");
            result.Memory.UInt16[0x2000, 0x0306].Should().Be(0xBEEF,
                "the faulting callee keeps the call Unknown, so the caller's BP write reaches the divide-error handler");
            result.Memory.UInt16[0x2000, 0x0304].Should().Be(1,
                "the faulting callee keeps the call Unknown, so the divide-error handler's CX write reaches the caller");
            result.Memory.UInt16[0x2000, 0x0308].Should().Be(0x5555,
                "the timer handler reads SI through the callee's event checks, so the caller's SI write survives");
            result.Memory.UInt8[0x2000, 0x030C].Should().Be(1,
                "the transfer target reads CF, so the caller's stc survives the partition exit");
            result.Memory.UInt8[0x2000, 0x0312].Should().Be(7,
                "the transfer target overwrites the flags, so the jne arm is the stored result");
            result.Memory.UInt8[0x2000, 0x0311].Should().Be(0, "the untaken jne arm never runs");
            result.Memory.UInt16[0x2000, 0x0314].Should().Be(0xABCD,
                "the transfer target reads DX, so the write before the jmp survives the partition exit");
            result.Memory.UInt16[0x2000, 0x0316].Should().Be(0x5678,
                "the leaf does not touch AX, so the caller's AX survives the calls and the loop");
            result.Memory.UInt16[0x2000, 0x0318].Should().Be(0x0400,
                "the leaf does not touch DF, so the caller's std survives the calls and the loop");
            result.Memory.UInt16[0x2000, 0x031A].Should().Be(0xDEAD,
                "the loop's .write path clobbers AX before the last pass leaves through .call");
        });
    }

    /// <summary>Runs convention_landing_outputs: the stored results prove an entry reached by a
    /// tail jump still outputs what the landings of its returns read - the call continuations its
    /// ret was observed to reach - so a wrongly narrowed outputs set drops a write the landing
    /// observes.</summary>
    public static AsmFixture ConventionLandingOutputs() {
        return ResultFixture(new AsmRunSettings { BinName = "convention_landing_outputs", MaxCycles = 1000 }, result => {
            result.Memory.UInt16[0x2000, 0x0200].Should().Be(0x0111, "call way: AX is read after the call, so it stays an output");
            result.Memory.UInt16[0x2000, 0x0202].Should().Be(0x0111, "tail-jump way: AX is read at the call's landing, so it stays an output");
            result.Memory.UInt16[0x2000, 0x0204].Should().Be(0xAAA0, "first call site reads AX");
            result.Memory.UInt16[0x2000, 0x0206].Should().Be(0xBBB0, "second call site reads BX, so BX is an output too");
            result.Memory.UInt16[0x2000, 0x0208].Should().Be(0xAAA0, "the tail-jump landing reads AX");
            result.Memory.UInt16[0x2000, 0x020A].Should().Be(0xDDD0,
                "the callee returns to the call's continuation, which reads BX, so BX stays an output");
            result.Memory.UInt16[0x2000, 0x020C].Should().Be(0xCCC0, "the direct call site reads AX");
            result.Memory.UInt16[0x2000, 0x020E].Should().Be(0xEEE0,
                "nested: the landing is the call continuation inside s4_m, which itself returns to a BX reader, so BX stays an output");
        });
    }

    /// <summary>Runs stack_esp_high_bits: the dwords stored at 2000:0200/0204/0208 keep the ESP
    /// high half <c>mov esp</c> set, with the low half back where the balanced stack ops left it,
    /// and a 16-bit / 32-bit <c>enter</c> of nesting level 2 push the frame pointer plus one
    /// copied caller frame word.</summary>
    public static AsmFixture StackEspHighBits() {
        return ResultFixture(new AsmRunSettings { BinName = "stack_esp_high_bits", MaxCycles = 1000 }, result => {
            result.Memory.UInt32[0x2000, 0x0200].Should().Be(0x12341000,
                "stack_esp_high_bits: 32-bit push/pop/leave change only the low 16 bits of ESP");
            result.Memory.UInt32[0x2000, 0x0204].Should().Be(0x12345000,
                "stack_esp_high_bits: 16-bit enter 0,0 / leave change only the low 16 bits of ESP");
            result.Memory.UInt32[0x2000, 0x0208].Should().Be(0x12347000,
                "stack_esp_high_bits: 32-bit enter 0,0 / leave change only the low 16 bits of ESP");
            result.Memory.UInt16[0x2000, 0x8FFE].Should().Be(0x0500,
                "stack_esp_high_bits: enter 2,2 pushes the old BP");
            result.Memory.UInt16[0x2000, 0x8FFC].Should().Be(0xBEEF,
                "stack_esp_high_bits: enter 2,2 copies the caller frame word at [bp-2]");
            result.Memory.UInt16[0x2000, 0x8FFA].Should().Be(0x8FFE,
                "stack_esp_high_bits: enter 2,2 pushes the new frame pointer");
            result.Memory.UInt32[0x2000, 0x9FFC].Should().Be(0x12340600,
                "stack_esp_high_bits: enter 4,2 pushes the old EBP");
            result.Memory.UInt32[0x2000, 0x9FF8].Should().Be(0xCAFEF00D,
                "stack_esp_high_bits: enter 4,2 copies the caller frame dword at [ebp-4]");
            result.Memory.UInt32[0x2000, 0x9FF4].Should().Be(0x00009FFC,
                "stack_esp_high_bits: enter 4,2 pushes the new frame pointer");
        });
    }

    /// <summary>Runs pushcs_callnear_retfar: AX holds the value the program stored.</summary>
    public static AsmFixture PushCsCallNearRetFar() {
        byte[] expectedMemory = new byte[2];
        expectedMemory[0x00] = 0x42; // AX low byte = 0x42
        expectedMemory[0x01] = 0x00; // AX high byte = 0x00
        AsmRunSettings settings = new() {
            BinName = "pushcs_callnear_retfar",
            MaxCycles = 1000
        };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs jump1 with speculative exploration off: the recorded memory dump of jump1.</summary>
    public static AsmFixture Jump1WithoutSpeculation() {
        AsmFixture fixture = Dump("jump1");
        AsmRunSettings settings = fixture.Settings with { EnableSpeculativeCfgExploration = false };
        return new AsmFixture(settings, fixture.ExpectedMemory, fixture.AssertResult)
            .WithEngineAssertions(AsmScenarioEngineAssertions.Jump1NoSpec);
    }

    /// <summary>Runs the observed arm of speculative_branch with speculative exploration off: 01 DD AA.</summary>
    public static AsmFixture SpeculativeBranchWithoutSpeculation() {
        AsmFixture fixture = SpeculativeBranch(SpeculativeArm.Observed);
        AsmRunSettings settings = fixture.Settings with { EnableSpeculativeCfgExploration = false };
        return new AsmFixture(settings, fixture.ExpectedMemory, fixture.AssertResult)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeBranchNoSpec);
    }

    /// <summary>Runs the observed arm of speculative_set_vector with speculative exploration off.</summary>
    public static AsmFixture SpeculativeSetVectorWithoutSpeculation() {
        AsmFixture fixture = SpeculativeSetVector(SpeculativeArm.Observed);
        AsmRunSettings settings = fixture.Settings with { EnableSpeculativeCfgExploration = false };
        return new AsmFixture(settings, fixture.ExpectedMemory, fixture.AssertResult)
            .WithEngineAssertions(AsmScenarioEngineAssertions.SpeculativeSetVectorNoSpec);
    }

    /// <summary>Runs intchain with interrupt vectors installed: the INT 8 handler increments the BIOS tick counter once.</summary>
    public static AsmFixture IntChain() {
        AsmRunSettings settings = new() {
            BinName = Path.GetFullPath("Resources/cpuTests/intchain.com"),
            MaxCycles = 1000,
            InstallInterruptVectors = true
        };
        return ResultFixture(settings, result =>
            result.Memory.UInt32[0x046C].Should().Be(1u, "intchain: the INT 8 handler increments the BIOS tick counter once"));
    }

    /// <summary>Runs ownerlesscallcycle: the rescued cycle turned the counter byte and AL to 3.</summary>
    public static AsmFixture OwnerlessCallCycle() {
        return ResultFixture(new AsmRunSettings { BinName = "ownerlesscallcycle", MaxCycles = 1000 }, result => {
            result.Memory.UInt8[0xF000, result.Memory.UInt16[0, 0x612]].Should().Be(3,
                "ownerlesscallcycle: the counter byte in the code segment counts the loop runs");
            result.Memory.UInt8[0, 0x604].Should().Be(3, "ownerlesscallcycle: AL holds the last counter value read");
            result.Memory.UInt16[0, 0x602].Should().Be(0, "ownerlesscallcycle: start sets SS to 0");
            result.Memory.UInt16[0, 0x600].Should().Be(0x0100, "ownerlesscallcycle: start sets SP to 0x0100");
        });
    }

    /// <summary>Runs sameretloop: the same-address return loop ran four times and the hlt ended the run.</summary>
    public static AsmFixture SameretLoop() {
        return ResultFixture(new AsmRunSettings { BinName = "sameretloop", MaxCycles = 1000 }, result => {
            result.Memory.UInt8[0xF000, result.Memory.UInt16[0, 0x612]].Should().Be(4,
                "sameretloop: the counter byte counts the same-address returns");
            result.Memory.UInt16[0, 0x602].Should().Be(0, "sameretloop: start sets SS to 0");
            result.Memory.UInt16[0, 0x600].Should().Be(0x0100, "sameretloop: every loop iteration pushes one word and the ret pops it back");
        });
    }

    /// <summary>Runs test386 until its POST port reports the eight values of a normally finished test.</summary>
    public static AsmFixture Test386() {
        Test386PostPortHandler? handler = null;
        AsmRunSettings settings = new() {
            BinName = "test386",
            MaxCycles = long.MaxValue,
            FailOnUnhandledPort = true,
            ConfigureMachine = machine => {
                handler = new Test386PostPortHandler(machine.CpuState, Substitute.For<ILogger>(), machine.IoPortDispatcher);
            }
        };
        return ResultFixture(settings, result => {
            Test386PostPortHandler postHandler = handler
                ?? throw new InvalidOperationException("The test386 POST port handler was not installed.");
            // 8 POST values, the last one 0xFF ("test finished normally").
            string postValues = string.Join(", ", postHandler.PostValues);
            string context = $"POST values [{postValues}], ascii error [{postHandler.AsciiError}]";
            postHandler.PostValues.Count.Should().Be(8, context);
            postHandler.PostValues.Last().Should().Be(0xFF, context);
        });
    }

    private const uint HookCountAddress = 0x0400;
    private const uint TailCountAddress = 0x0401;
    private const uint CompletedAddress = 0x0402;
    private const uint ObserverCountAddress = 0x040C;
    private const uint BadStackAddress = 0x040D;
    private const uint ObservedSsAddress = 0x040E;
    private const uint ObservedSpAddress = 0x0410;

    /// <summary>Shared completion and stack-safety assertions for the interior-entry IRQ fixture.</summary>
    /// <remarks>Requires all three phases to finish without an IRQ observing an incomplete stack switch.</remarks>
    /// <summary>Asserts the timer handler's AX write crossed its call and reached the main loop.</summary>
    private static void AssertInterruptHandlerChangesRegisterCompleted(AsmFixtureResult result) {
        result.Memory.UInt16[0x20080].Should().Be(5,
            "the handler sets AX = 5 before a call that does not touch AX, and the main loop stores it");
    }

    /// <summary>Asserts the chained timer handler restored the interrupted AX.</summary>
    private static void AssertInterruptHandlerChainPreservesAxCompleted(AsmFixtureResult result) {
        result.Memory.UInt16[0x20080].Should().Be(0x1234,
            "the chained handler must restore the interrupted AX before jumping to the old handler");
    }

    private static void AssertInteriorEntryCompleted(AsmFixtureResult result) {
        result.Memory.UInt8[HookCountAddress].Should().Be(2);
        result.Memory.UInt8[TailCountAddress].Should().Be(3);
        result.Memory.UInt8[ObserverCountAddress].Should().Be(1);
        result.Memory.UInt8[CompletedAddress].Should().Be(0xA5);
        result.Memory.UInt16[0, 0x602].Should().Be(0);
        result.Memory.UInt16[0, 0x600].Should().Be(0x8000);
        result.Memory.UInt8[BadStackAddress].Should().Be(0,
            $"the IRQ must see a complete stack; observed SS:SP was {result.Memory.UInt16[ObservedSsAddress]:X4}:{result.Memory.UInt16[ObservedSpAddress]:X4}");
    }

    private static AsmFixture MemoryFixture(AsmRunSettings settings, byte[] expectedMemory) {
        return new AsmFixture(settings, expectedMemory, AsmFixture.NoResultAssertion);
    }

    private static AsmFixture ResultFixture(AsmRunSettings settings, Action<AsmFixtureResult> assertResult) {
        return new AsmFixture(settings, [], assertResult);
    }

    private const uint ResultRegionAddress = 0x20000;

    /// <summary>
    /// A fixture whose oracle compares the result region at physical 0x20000 with <paramref name="expectedRegion"/>,
    /// listing every differing byte, and checks that the stack at 2000:1000 is balanced at the end.
    /// </summary>
    private static AsmFixture ResultRegionFixture(AsmRunSettings settings, byte[] expectedRegion) {
        return ResultFixture(settings, result => {
            AssertResultRegion(result, settings.BinName, expectedRegion);
            result.Memory.UInt16[0x2000, 0x602].Should().Be(0x2000, $"{settings.BinName}: start sets SS to 0x2000");
            result.Memory.UInt16[0x2000, 0x600].Should().Be(0x1000, $"{settings.BinName}: the stack is balanced at the end");
        });
    }

    /// <summary>Asserts that the result region at physical 0x20000 equals <paramref name="expectedRegion"/>,
    /// listing every differing byte.</summary>
    private static void AssertResultRegion(AsmFixtureResult result, string binName, byte[] expectedRegion) {
        byte[] actual = result.Memory.ReadRam((uint)expectedRegion.Length, ResultRegionAddress);
        List<string> differences = Enumerable.Range(0, expectedRegion.Length)
            .Where(i => actual[i] != expectedRegion[i])
            .Select(i => $"[{i:X3}] expected 0x{expectedRegion[i]:X2} actual 0x{actual[i]:X2}")
            .ToList();
        differences.Should().BeEmpty($"{binName}: every byte of the result region at 0x{ResultRegionAddress:X5} is the expected one");
    }

    /// <summary>The four-pass result region of dataflow_compiler_idioms: pass p reads the input
    /// pair (x, 5678h) and writes the same section outputs at offset 0x40 * p.</summary>
    private static byte[] CompilerIdiomsRegion() {
        uint[] inputs = [0x0000, 0xFFFF, 0x8001, 0x1234];
        List<(int Offset, int Size, uint Value)> values = [];
        foreach ((int pass, uint x) in inputs.Select((x, i) => (i, x))) {
            int at = pass * 0x40;
            uint low = x & 0xFF;
            values.AddRange([
                (at + 0x00, 2, low), (at + 0x02, 2, x | 0xFF),
                (at + 0x04, 2, x), (at + 0x06, 2, x), (at + 0x08, 2, x & 0xFFF),
                (at + 0x0A, 2, low), (at + 0x0C, 2, low << 8), (at + 0x0E, 2, x >> 8),
                (at + 0x10, 2, 0x5678), (at + 0x12, 2, x),
                (at + 0x14, 2, 0xAB00 | low), (at + 0x16, 2, low),
                (at + 0x18, 2, x ^ 0x5678), (at + 0x1A, 2, 0x5678),
                (at + 0x1C, 1, 0), (at + 0x1E, 2, 0),
                (at + 0x22, 2, 0xAB00 | low), (at + 0x24, 2, low),
                (at + 0x26, 2, (x & 0xFF00) | 0x34),
                (at + 0x28, 2, x), (at + 0x2A, 2, 0x5678),
                (at + 0x2C, 2, 0x5678), (at + 0x2E, 2, x),
                (at + 0x30, 2, x / 0x5678), (at + 0x32, 2, x % 0x5678),
                (at + 0x34, 2, ((x << 1) + 0x5678) & 0xFFFF),
                (at + 0x36, 2, (0xACF0 | (x >> 15)) + ((((x << 1) & 0xFFFF) + 0x5678) >> 16)),
                (at + 0x38, 2, 0xACF0 | (x >> 15)),
                (at + 0x3A, 2, ((x << 1) + 1 + 0x5678) & 0xFFFF),
                (at + 0x3C, 2, (0xACF0 | (x >> 15)) + ((((x << 1) & 0xFFFF) + 1 + 0x5678) >> 16))]);
        }
        return ResultRegion(0x100, [.. values]);
    }

    /// <summary>The eight-pass result region of dataflow_arithmetic_idioms: pass p reads input word
    /// x at index p and writes the section outputs at offset 0x80 * p.</summary>
    private static byte[] ArithmeticIdiomsRegion() {
        uint[] inputs = [0x0000, 0x0001, 0xFFFF, 0x8000, 0x7FFF, 0x8001, 0x1234, 0xFFF9];
        List<(int Offset, int Size, uint Value)> values = [];
        foreach ((int pass, uint x) in inputs.Select((x, i) => (i, x))) {
            int at = pass * 0x80;
            int sx = unchecked((short)x);
            uint sar1Carry = (x + (x >= 0x8000 ? 1u : 0u)) & 1;
            values.AddRange([
                (at + 0x00, 2, x < 7 ? 0xFFFFu : 0u),
                (at + 0x02, 2, x == 0 ? 1u : 0u),
                (at + 0x04, 2, x != 0 ? 1u : 0u),
                (at + 0x06, 2, (uint)(ushort)(sx / 2)),
                (at + 0x08, 2, (uint)(ushort)(sx / 4)),
                (at + 0x0A, 2, (uint)(ushort)(sx / 8)),
                (at + 0x0C, 2, x / 10),
                (at + 0x0E, 2, (uint)(ushort)(sx % 4)),
                (at + 0x10, 2, (x * 10) & 0xFFFFu),
                (at + 0x12, 2, (x * 16 + 3) & 0xFFFFu),
                (at + 0x14, 2, (uint)(ushort)(sx / 2)),
                (at + 0x16, 2, x >= 0x8000 ? 0xFFFFu : 0u),
                (at + 0x18, 2, (uint)(ushort)(sx / 2)),
                (at + 0x1A, 2, sar1Carry),
                (at + 0x1C, 2, (x * 2) & 0xFFFFu),
                (at + 0x1E, 2, (x * 10) & 0xFFFFu),
                (at + 0x20, 2, (0u - x) & 0xFFFFu),
                (at + 0x22, 2, x == 0 ? 1u : 0u),
                (at + 0x24, 2, x / 3),
                (at + 0x26, 2, (uint)(ushort)(sx / 2)),
                (at + 0x28, 2, (x >= 0x8000 ? 0xFF00u : 0u) | 7u)]);
        }
        return ResultRegion(0x400, [.. values]);
    }

    /// <summary>The four-pass result region of dataflow_joined_memory: pass p reads the input pair
    /// (x, y) at index p and writes the section outputs at offset 0x80 * p; the absolute stores at
    /// 44h..4Bh are rewritten every pass with the same bytes.</summary>
    private static byte[] JoinedMemoryRegion() {
        (uint X, uint Y)[] inputs = [(0x0000, 0x0000), (0xFFFF, 0x0001), (0x1234, 0x5678),
            (0x8000, 0xFFFF)];
        List<(int Offset, int Size, uint Value)> values = [
            (0x44, 2, 0xCDEF), (0x46, 2, 0x89AB), (0x48, 2, 0xCDEF), (0x4A, 2, 0x89AB)];
        foreach ((int pass, (uint x, uint y)) in inputs.Select((input, i) => (i, input))) {
            int at = pass * 0x80;
            uint carry1 = 0xCDEF + x > 0xFFFF ? 1u : 0u;
            uint carry2 = 0x4567 + x > 0xFFFF ? 1u : 0u;
            uint carryB = 0xA55A + x > 0xFFFF ? 1u : 0u;
            uint low1 = (0xCDEF + x) & 0xFFFF;
            uint high1 = (0x89AB + y + carry1) & 0xFFFF;
            values.AddRange([
                (at + 0x00, 2, low1), (at + 0x02, 2, high1),
                (at + 0x04, 2, (0x4567 + x) & 0xFFFF), (at + 0x06, 2, (0x0123 + y + carry2) & 0xFFFF),
                (at + 0x08, 2, 0xCDEF), (at + 0x0A, 2, 0x89AB),
                (at + 0x0C, 2, low1), (at + 0x0E, 2, high1),
                (at + 0x10, 2, 0xCDEF), (at + 0x12, 2, 0x89AB),
                (at + 0x14, 2, 0xCDEF), (at + 0x16, 2, 0xBEEF),
                (at + 0x18, 2, (0xA55A + x) & 0xFFFF), (at + 0x1A, 2, (0xCAFE + y + carryB) & 0xFFFF),
                (at + 0x1C, 2, 0xCDEF), (at + 0x1E, 2, 0x89AB), (at + 0x22, 2, 0x1234)]);
        }
        // J1 stores the loaded dword at the bounded index (di = bx & 0Fh = 0 -> 60h); J2's and
        // J3's second word stores each wrap to offset 0, J3's 4444h landing last.
        values.AddRange([(0x60, 2, 0xCDEF), (0x62, 2, 0x89AB), (0x00, 2, 0x4444)]);
        return ResultRegion(0x200, [.. values]);
    }

    /// <summary>The seven-pass result region of dataflow_wide_conditions: pass p reads the input
    /// pair (x, y) at index p and the z byte at zvals[p] and writes the section bytes and words at
    /// offset 0x40 * p.</summary>
    private static byte[] WideConditionsRegion() {
        (uint X, uint Y)[] inputs = [(0, 0), (1, 0), (0, 1), (0xFFFFFFFF, 0),
            (0x80000000, 0x7FFFFFFF), (0x00010000, 0x0000FFFF), (0x12345678, 0x12345678)];
        byte[] zs = [0x60, 0x61, 0x7A, 0x7B, 0xFF, 0x00, 0x70];
        List<(int Offset, int Size, uint Value)> values = [];
        foreach ((int pass, ((uint x, uint y), byte z)) in
                inputs.Zip(zs).Select((pair, i) => (i, pair))) {
            int at = pass * 0x40;
            int sx = unchecked((int)x);
            int sy = unchecked((int)y);
            uint lowX = x & 0xFFFF;
            uint lowY = y & 0xFFFF;
            uint sub = (lowX - lowY) & 0xFFFF;
            uint flagByte = (sub >= 0x8000 ? 0x80u : 0u) | (sub == 0 ? 0x40u : 0u)
                | (((lowX ^ lowY ^ sub) & 0x10) != 0 ? 0x10u : 0u)
                | (Parity(sub & 0xFF) ? 0x04u : 0u) | 0x02u | (lowX < lowY ? 1u : 0u);
            bool outside = z < 'a' || z > 'z';
            values.AddRange([
                (at + 0x00, 1, sx < sy ? 1u : 0u),
                (at + 0x01, 1, x < y ? 1u : 0u),
                (at + 0x02, 1, x != y ? 1u : 0u),
                (at + 0x03, 1, x == y ? 1u : 0u),
                (at + 0x04, 1, sx < 0x00010001 ? 1u : 0u),
                (at + 0x05, 1, x == 0 ? 1u : 0u),
                (at + 0x06, 1, outside ? 1u : 0u),
                (at + 0x07, 1, !outside ? 1u : 0u),
                (at + 0x08, 1, z == 0 ? 1u : 0u),
                (at + 0x09, 1, x < y ? 1u : 0u),
                (at + 0x0A, 1, (x >> 16) == (y >> 16) ? 1u : 0u),
                (at + 0x0B, 1, outside ? 1u : 0u),
                (at + 0x0C, 1, (uint)((z - 'a') & 0xFF)),
                (at + 0x0D, 1, x < y ? 1u : 0u),
                (at + 0x0E, 1, (x >> 16) == (y >> 16) ? flagByte : 0u),
                (at + 0x0F, 1, sx < unchecked((int)0x80000001) ? 1u : 0u),
                (at + 0x10, 1, sx < unchecked((int)0xFFFF8000) ? 1u : 0u)]);
        }
        return ResultRegion(7 * 0x40, [.. values]);
    }

    /// <summary>The four-pass result region of dataflow_wide_operations: pass p reads the input
    /// pair (x, y) at index p and writes the section outputs at offset 0x80 * p. The int 64h
    /// observer writes the pair's halves at 30h/32h.</summary>
    private static byte[] WideOperationsRegion() {
        (uint X, uint Y)[] inputs = [(0, 1), (0xFFFF, 0x10001), (0x80000000, 0xFFFFFFFF),
            (0x12345678, 0xABCDEF01)];
        List<(int Offset, int Size, uint Value)> values = [];
        foreach ((int pass, (uint x, uint y)) in inputs.Select((input, i) => (i, input))) {
            int at = pass * 0x80;
            uint plus3 = x + 3;
            values.AddRange([
                (at + 0x00, 4, x & y),
                (at + 0x04, 4, x | y),
                (at + 0x08, 4, x ^ y),
                (at + 0x0C, 4, ~x),
                (at + 0x10, 4, (uint)(unchecked((int)x) >> 1)),
                (at + 0x24, 1, x & 1),
                (at + 0x14, 4, (uint)(unchecked(x * (ulong)y) & 0xFFFFFFFF)),
                (at + 0x18, 4, plus3),
                (at + 0x2E, 1, plus3 & 0xFF),
                (at + 0x30, 4, plus3),
                (at + 0x1C, 4, x << 3),
                (at + 0x20, 4, 0),
                (at + 0x28, 4, x & y),
                (at + 0x34, 4, ~((x & 0xFFFF0000u) | ((x + 1) & 0xFFFFu)))]);
        }
        return ResultRegion(4 * 0x80, [.. values]);
    }

    private static bool Parity(uint value) {
        int bits = 0;
        for (uint v = value; v != 0; v >>= 1) {
            bits += (int)(v & 1);
        }
        return bits % 2 == 0;
    }

    /// <summary>
    /// An expected result region of <paramref name="length"/> bytes: zero, except for the little-endian values given
    /// as (offset, size in bytes, value).
    /// </summary>
    private static byte[] ResultRegion(int length, params (int Offset, int Size, uint Value)[] values) {
        byte[] region = new byte[length];
        foreach ((int offset, int size, uint value) in values) {
            for (int i = 0; i < size; i++) {
                region[offset + i] = (byte)(value >> (8 * i));
            }
        }
        return region;
    }

    private static byte[] ReadMemoryDump(string binName) {
        return File.ReadAllBytes($"Resources/cpuTests/res/MemoryDumps/{binName}.bin");
    }

    private static AsmFixture SpeculativeFixture(string binName, byte[] expectedMemory, SpeculativeArm arm) {
        AsmRunSettings settings = new() { BinName = binName, MaxCycles = 1000 };
        if (arm == SpeculativeArm.Observed) {
            return MemoryFixture(settings, expectedMemory);
        }
        settings = settings with { ConfigureMachine = SelectUnobservedArm, VariantName = "unobserved" };
        return MemoryFixture(settings, expectedMemory);
    }

    /// <summary>Runs data_jump_tables with the first word of the j2_table in the loaded image
    /// replaced by j2_h1's address: the generated index switch's signature guard must fail and
    /// fall back to the loaded-word switch, so index 0 reaches the t1 target.</summary>
    public static AsmFixture DataJumpTablesPatched() {
        AsmRunSettings settings = new() {
            BinName = "data_jump_tables",
            // The image's anchor words at F000:FFEC/FFEE hold j2_table's and j2_h1's addresses.
            ConfigureMachine = machine =>
                machine.Memory.UInt16[0xF000, machine.Memory.UInt16[0xF000, 0xFFEC]] =
                    machine.Memory.UInt16[0xF000, 0xFFEE],
            VariantName = "patched"
        };
        return ResultRegionFixture(settings, DataJumpTablesRegion(true));
    }

    /// <summary>Runs the wrapped-offset trap on the 286 memory model, which raises segment faults:
    /// the word store at offset 0FFFFh faults instead of wrapping, so the read back of es:[10h]
    /// keeps the 0x11 the es store left and the #GP handler counts one fault.</summary>
    private static AsmFixture DataflowAliasTraps286(string binName) {
        AsmRunSettings settings = new() {
            BinName = binName,
            CpuModel = CpuModel.INTEL_80286
        };
        return ResultRegionFixture(settings, ResultRegion(0x58,
            (0x00, 1, 0x11), (0x56, 1, 0x11), (0x57, 1, 0x01)));
    }

    /// <summary>Runs dataflow_double_precision on the 286 memory model, which raises segment faults:
    /// the over-bound read section works because it stays two word reads inside the 64 KB limit, so a
    /// wrong dword join there faults instead of silently wrapping.</summary>
    public static AsmFixture DataflowDoublePrecision386() {
        AsmRunSettings settings = new() {
            BinName = "dataflow_double_precision",
            CpuModel = CpuModel.INTEL_80286,
            VariantName = "386"
        };
        return ResultRegionFixture(settings, DoublePrecisionRegion());
    }

    /// <summary>Runs dataflow_joined_memory on the 286 memory model, which raises segment faults:
    /// the boundary section at ES:FFFE works because it stays two word reads inside the 64 KB
    /// limit, so a wrong dword join there faults instead of silently wrapping.</summary>
    public static AsmFixture DataflowJoinedMemory286() {
        AsmRunSettings settings = new() {
            BinName = "dataflow_joined_memory",
            CpuModel = CpuModel.INTEL_80286,
            VariantName = "286",
            ConfigureMachine = machine => {
                machine.Memory.UInt32[0x2000, 0x0800] = 0x89ABCDEF;
                machine.Memory.UInt32[0x2000, 0x0804] = 0x01234567;
                machine.Memory.UInt16[0x2100, 0xFFFE] = 0xA55A;
                machine.Memory.UInt16[0x2100, 0x0000] = 0xCAFE;
            }
        };
        return ResultRegionFixture(settings, JoinedMemoryRegion());
    }

    private static byte[] DoublePrecisionRegion() {
        return ResultRegion(0x100,
            (0x00, 2, 0x0000), (0x02, 2, 0x0001), (0x04, 2, 0xFFFE), (0x06, 2, 0x0000), (0x08, 2, 0x0001),
            (0x0A, 2, 0xFFFF), (0x0C, 2, 0xFFFE), (0x0E, 2, 0x0001), (0x10, 2, 0x7FFF), (0x12, 2, 0x0000),
            (0x14, 2, 0x0000), (0x16, 4, 0x00010000), (0x1A, 4, 0x00010000), (0x1E, 2, 0x0001),
            (0x20, 2, 0x0001), (0x22, 1, 0x00), (0x23, 2, 0x0001), (0x25, 1, 0x01), (0x26, 2, 0xFFFF),
            (0x40, 2, 0x0001), (0x42, 2, 0x0001), (0x44, 2, 0xFFFF), (0x46, 2, 0x0000), (0x48, 2, 0x0000),
            (0x4A, 2, 0xFFFF), (0x4C, 2, 0x0000), (0x4E, 2, 0x0002), (0x50, 2, 0x8000), (0x52, 2, 0x0000),
            (0x54, 2, 0x0001), (0x56, 4, 0x00010001), (0x5A, 4, 0x00010001), (0x5E, 2, 0x0001),
            (0x60, 2, 0x0002), (0x62, 1, 0x00), (0x63, 2, 0x0001), (0x65, 1, 0x01), (0x66, 2, 0xFFFF),
            (0x80, 2, 0xFFFF), (0x82, 2, 0x7FFF), (0x84, 2, 0x0001), (0x86, 2, 0x8000), (0x88, 2, 0x0000),
            (0x8A, 2, 0x8000), (0x8C, 2, 0x0000), (0x8E, 2, 0x0000), (0x90, 2, 0x0000), (0x92, 2, 0x4000),
            (0x94, 2, 0xFFFF), (0x96, 4, 0x7FFFFFFF), (0x9A, 4, 0x80000000), (0x9E, 2, 0xFFFE),
            (0xA0, 2, 0x7FFF), (0xA2, 1, 0x01), (0xA3, 2, 0x7FFF), (0xA5, 1, 0x01), (0xA6, 2, 0x8000),
            (0xC0, 2, 0x7FFF), (0xC2, 2, 0x1235), (0xC4, 2, 0x8001), (0xC6, 2, 0x1233), (0xC8, 2, 0x8000),
            (0xCA, 2, 0xEDCB), (0xCC, 2, 0x0000), (0xCE, 2, 0x2469), (0xD0, 2, 0x4000), (0xD2, 2, 0x091A),
            (0xD4, 2, 0x7FFF), (0xD6, 4, 0x12357FFF), (0xDA, 4, 0x12357FFF), (0xDE, 2, 0xFFFF),
            (0xE0, 2, 0x1233), (0xE2, 1, 0x00), (0xE3, 2, 0x1235), (0xE5, 1, 0x01), (0xE6, 2, 0xEDCB),
            (0x28, 2, 0x1101), (0x2A, 2, 0x3322), (0x2C, 2, 0x5A5B), (0x2E, 2, 0xA5A5),
            (0x30, 2, 0x1235), (0x32, 2, 0x5678), (0x34, 2, 0x0000), (0x36, 2, 0x0001),
            (0x68, 2, 0x4434), (0x6A, 2, 0x6655), (0x6C, 2, 0xA5A6), (0x6E, 2, 0x0000),
            (0x70, 2, 0x1235), (0x72, 2, 0x5678), (0x74, 2, 0x0101), (0x76, 2, 0x0000),
            (0xA8, 2, 0x3321), (0xAA, 2, 0x5544), (0xAC, 2, 0xA5A4), (0xAE, 2, 0x0000),
            (0xB0, 2, 0x1233), (0xB2, 2, 0x5678), (0xB4, 2, 0xFFFF), (0xB6, 2, 0x0000),
            (0xE8, 2, 0x2210), (0xEA, 2, 0x4434), (0xEC, 2, 0x5A59), (0xEE, 2, 0xA5A6),
            (0xF0, 2, 0x1233), (0xF2, 2, 0x5679), (0xF4, 2, 0x00FE), (0xF6, 2, 0x0101));
    }

    private static byte[] DataJumpTablesRegion(bool j2TablePatched) {
        byte[] region = ResultRegion(0x7E,
            (0x40, 2, 0x1111), (0x42, 2, 0x2222), (0x44, 2, 0x3333), (0x46, 2, 0x4444),
            (0x48, 2, 0x9999), (0x4A, 2, 0xAAAA), (0x4C, 2, 0xBBBB), (0x4E, 2, 0x0001),
            (0x50, 2, 0x0002), (0x52, 2, 0xF0F0), (0x54, 2, 0xF1F1),
            (0x56, 2, 0x0001), (0x58, 2, 0x0001), (0x5A, 2, 0x0001), (0x5C, 2, 0x0001),
            (0x62, 2, 0x0001), (0x64, 2, 0x0001), (0x66, 2, 0x0001), (0x6A, 2, 0x1111),
            (0x74, 2, 0x1155), (0x78, 2, 0x0001), (0x7A, 2, 0x0001), (0x7C, 2, 0x0001));
        region[0x60] = 0x01;
        if (!j2TablePatched) {
            region[0x60] = 0x02;
        }
        return region;
    }

    /// <summary>Runs an idiom showcase fixture, a small flat binary writing its result bytes in low
    /// memory at 0x0400 and up.</summary>
    public static AsmFixture Idiom(string binName, params (int Offset, byte Value)[] expectedBytes) {
        return Idiom(binName, "", expectedBytes);
    }

    /// <summary>Same, with an explicit scenario name when the scenario differs from the binary name
    /// (the relaxation variants share one binary under their own names).</summary>
    public static AsmFixture Idiom(string binName, string scenarioName, params (int Offset, byte Value)[] expectedBytes) {
        return ResultFixture(new AsmRunSettings { BinName = binName, ScenarioName = scenarioName, MaxCycles = 1000 }, result => {
            foreach ((int offset, byte value) in expectedBytes) {
                result.Memory.UInt8[0, offset].Should().Be(value, $"{binName}: result byte at {offset:X4}");
            }
        });
    }

    private static IEnumerable<(int Offset, byte Value)> CallContinuationChecks(SpeculativeArm arm) {
        yield return (0x400, 0x01);
        yield return (0x401, arm == SpeculativeArm.Unobserved ? (byte)0x42 : (byte)0xDD);
        if (arm == SpeculativeArm.Unobserved) {
            yield return (0x402, 0x33);
            // S6: the never-called balanced callee is proven to return by its
            // speculative subgraph, so its continuation is explored and runs.
            yield return (0x406, 0x44);
            // S7: the cmp/je callee is proven to return the same way.
            yield return (0x40D, 0x55);
        }
        yield return (0x405, 0xAA);
    }

    private static byte[] SpeculativeMemory(byte b400, byte b401, byte b402) {
        byte[] expectedMemory = new byte[0x403];
        expectedMemory[0x400] = b400;
        expectedMemory[0x401] = b401;
        expectedMemory[0x402] = b402;
        return expectedMemory;
    }
}
