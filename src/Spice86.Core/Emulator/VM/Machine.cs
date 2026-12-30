namespace Spice86.Core.Emulator.VM;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu;
using Spice86.Core.Emulator.Devices.Cmos;
using Spice86.Core.Emulator.Devices.DirectMemoryAccess;
using Spice86.Core.Emulator.Devices.ExternalInput;
using Spice86.Core.Emulator.Devices.Input.Joystick;
using Spice86.Core.Emulator.Devices.Input.Keyboard;
using Spice86.Core.Emulator.Devices.Input.Mouse;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.Devices.Sound.Blaster;
using Spice86.Core.Emulator.Devices.Sound.Midi;
using Spice86.Core.Emulator.Devices.Timer;
using Spice86.Core.Emulator.Devices.Video;
using Spice86.Core.Emulator.InterruptHandlers.Bios;
using Spice86.Core.Emulator.InterruptHandlers.Bios.Structures;
using Spice86.Core.Emulator.InterruptHandlers.Common.Callback;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.InterruptHandlers.Dos.Ems;
using Spice86.Core.Emulator.InterruptHandlers.Dos.Xms;
using Spice86.Core.Emulator.InterruptHandlers.Input.Keyboard;
using Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;
using Spice86.Core.Emulator.InterruptHandlers.Mscdex;
using Spice86.Core.Emulator.InterruptHandlers.SystemClock;
using Spice86.Core.Emulator.InterruptHandlers.Timer;
using Spice86.Core.Emulator.InterruptHandlers.VGA;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.LoadableFile;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.OperatingSystem;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Core.Emulator.VM.Clock;

/// <summary>
/// Centralizes many useful emulator devices and components for machine code overrides.
/// </summary>
public sealed class Machine : IDisposable {
    private bool _disposed;

    /// <summary>True once <see cref="Dispose()"/> released the machine's devices.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>
    /// Memory mapped BIOS values.
    /// </summary>
    public BiosDataArea BiosDataArea { get; }

    /// <summary>
    /// INT11H handler.
    /// </summary>
    public BiosEquipmentDeterminationInt11Handler BiosEquipmentDeterminationInt11Handler { get; }

    /// <summary>
    /// INT9H handler.
    /// </summary>
    public BiosKeyboardInt9Handler BiosKeyboardInt9Handler { get; }

    /// <summary>
    /// Handles all the callbacks, most notably interrupts.
    /// </summary>
    public CallbackHandler CallbackHandler { get; }

    /// <summary>
    /// The emulated CPU.
    /// </summary>
    public CfgCpu CfgCpu { get; }

    /// <summary>
    /// The emulated CPU state.
    /// </summary>
    public State CpuState { get; }

    /// <summary>
    /// The in memory stack used by the CPU
    /// </summary>
    public Stack Stack { get; }

    /// <summary>
    /// DOS Services.
    /// </summary>
    public Dos Dos { get; }

    /// <summary>
    /// The Gravis Ultrasound sound card.
    /// </summary>
    public GravisUltraSound GravisUltraSound { get; }

    /// <summary>
    /// Gives the port read or write to the registered handler.
    /// </summary>
    public IOPortDispatcher IoPortDispatcher { get; }

    /// <summary>
    /// A gameport joystick
    /// </summary>
    public Joystick Joystick { get; }

    /// <summary>
    /// Gets the controller used to manage keyboard input via the Intel 8042 interface.
    /// </summary>
    public Intel8042Controller KeyboardController { get; }

    /// <summary>
    /// The interrupt vector table.
    /// </summary>
    public InterruptVectorTable InterruptVectorTable { get; }

    /// <summary>
    /// The interrupt handlers installed at startup, with their declared services and
    /// installed stub addresses.
    /// </summary>
    public InstalledInterruptHandlers InstalledInterruptHandlers { get; }

    /// <summary>
    /// The observer told about the outcome of every branch probe generated code runs, or
    /// <see langword="null"/> (the default) for none. Only generated code produced as a check build contains
    /// probes. Set it on the emulation thread, or while the emulation is paused.
    /// </summary>
    public Spice86.Core.Emulator.ReverseEngineer.IBranchProbeObserver? BranchProbeObserver { get; set; }

    /// <summary>
    /// The observer told about every instruction start generated code runs, or <see langword="null"/>
    /// (the default) for none. Only generated code produced with instruction probes contains them. Set it
    /// on the emulation thread, or while the emulation is paused.
    /// </summary>
    public Spice86.Core.Emulator.ReverseEngineer.IInstructionProbeObserver? InstructionProbeObserver { get; set; }

    /// <summary>
    /// INT16H handler.
    /// </summary>
    public KeyboardInt16Handler KeyboardInt16Handler { get; }

    /// <summary>
    /// Contains all the breakpoints
    /// </summary>
    public EmulatorBreakpointsManager EmulatorBreakpointsManager { get; }

    /// <summary>
    /// The memory bus.
    /// </summary>
    public IMemory Memory { get; }

    /// <summary>
    /// The General MIDI or MT-32 device.
    /// </summary>
    public Midi MidiDevice { get; }

    /// <summary>
    /// PC Speaker device.
    /// </summary>
    public PcSpeaker PcSpeaker { get; }

    /// <summary>
    /// The dual programmable interrupt controllers.
    /// </summary>
    public DualPic DualPic { get; }

    /// <summary>
    /// The Sound Blaster card.
    /// </summary>
    public SoundBlaster SoundBlaster { get; }

    /// <summary>
    /// INT12H handler.
    /// </summary>
    public SystemBiosInt12Handler SystemBiosInt12Handler { get; }

    /// <summary>
    /// INT15H handler.
    /// </summary>
    public SystemBiosInt15Handler SystemBiosInt15Handler { get; }

    /// <summary>
    /// INT1A handler.
    /// </summary>
    public SystemClockInt1AHandler SystemClockInt1AHandler { get; }

    /// <summary>
    /// The Real-Time Clock (RTC) and CMOS RAM device.
    /// </summary>
    public RealTimeClock RealTimeClock { get; }

    /// <summary>
    /// The Programmable Interval Timer.
    /// </summary>
    public PitTimer Timer { get; }

    /// <summary>
    /// INT8H handler.
    /// </summary>
    public TimerInt8Handler TimerInt8Handler { get; }

    /// <summary>
    /// The VGA Card.
    /// </summary>
    public VgaCard VgaCard { get; }

    /// <summary>
    /// The VGA Registers
    /// </summary>
    public IVideoState VgaRegisters { get; set; }

    /// <summary>
    /// The VGA port handler
    /// </summary>
    public IIOPortHandler VgaIoPortHandler { get; }

    /// <summary>
    /// The class that handles converting video memory to a bitmap
    /// </summary>
    public readonly IVgaRenderer VgaRenderer;

    /// <summary>
    /// The Video BIOS interrupt handler.
    /// </summary>
    public IVideoInt10Handler VideoInt10Handler { get; }

    /// <summary>
    /// The Video Rom containing fonts and other data.
    /// </summary>
    public VgaRom VgaRom { get; }

    /// <summary>
    /// The DMA system (primary and secondary controllers).
    /// </summary>
    public DmaBus DmaSystem { get; }

    /// <summary>
    /// The OPL FM Synth chip.
    /// </summary>
    public Opl3Fm OPL { get; }

    /// <summary>
    /// The internal software mixer for all sound channels.
    /// </summary>
    public SoftwareMixer SoftwareMixer { get; }

    /// <summary>
    /// The size of the conventional memory in kilobytes.
    /// </summary>
    public const uint ConventionalMemorySizeKb = 640;

    /// <summary>
    /// The mouse device hardware abstraction.
    /// </summary>
    public IMouseDevice MouseDevice { get; }

    /// <summary>
    /// The mouse driver.
    /// </summary>
    public IMouseDriver MouseDriver { get; }

    /// <summary>
    /// Defines all VGA high level functions, such as writing text to the screen.
    /// </summary>
    public IVgaFunctionality VgaFunctions { get; set; }

    /// <summary>
    /// The pause handler for the emulation thread
    /// </summary>
    public IPauseHandler PauseHandler { get; }

    /// <summary>
    /// The emulation-loop event scheduler. Used by generated/override code to advance scheduled device
    /// events (e.g. the PIT raising IRQ0) at external-event boundaries, since override code runs without
    /// returning to the interpreter run loop that normally pumps the scheduler.
    /// </summary>
    public DeviceScheduler.DeviceScheduler EmulationLoopScheduler { get; }

    /// <summary>
    /// Input events queued by UI and headless producers for processing on the emulation thread.
    /// Generated/override code pumps this at external-event boundaries because it does not return to the
    /// interpreter loop between instructions.
    /// </summary>
    public InputEventHub InputEventHub { get; }

    /// <summary>
    /// The program images loaded so far. Its <see cref="LoadedImageRegistry.ImageLoaded"/> event is raised on the
    /// thread that loads a program, after it is in memory and before its first instruction runs.
    /// </summary>
    public LoadedImageRegistry LoadedImages { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="Machine"/> class.
    /// </summary>
    public Machine(BiosDataArea biosDataArea,
        BiosEquipmentDeterminationInt11Handler biosEquipmentDeterminationInt11Handler,
        BiosKeyboardInt9Handler biosKeyboardInt9Handler,
        CallbackHandler callbackHandler,
        CfgCpu cfgCpu,
        State cpuState,
        Stack stack,
        Dos dos,
        GravisUltraSound gravisUltraSound,
        IOPortDispatcher ioPortDispatcher,
        Joystick joystick,
        Intel8042Controller keyboardController,
        InterruptVectorTable interruptVectorTable,
        KeyboardInt16Handler keyboardInt16Handler,
        EmulatorBreakpointsManager emulatorBreakpointsManager,
        IMemory memory,
        Midi midiDevice,
        PcSpeaker pcSpeaker,
        DualPic dualPic,
        SoundBlaster soundBlaster,
        SystemBiosInt12Handler systemBiosInt12Handler,
        SystemBiosInt15Handler systemBiosInt15Handler,
        SystemClockInt1AHandler systemClockInt1AHandler,
        RealTimeClock realTimeClock,
        PitTimer timer,
        TimerInt8Handler timerInt8Handler,
        VgaCard vgaCard,
        IVideoState vgaRegisters,
        IIOPortHandler vgaIoPortHandler,
        IVgaRenderer vgaRenderer,
        IVideoInt10Handler videoInt10Handler,
        VgaRom vgaRom,
        DmaBus dmaSystem,
        Opl3Fm opl,
        SoftwareMixer mixer,
        IMouseDevice mouseDevice,
        IMouseDriver mouseDriver,
        IVgaFunctionality vgaFunctions,
        IPauseHandler pauseHandler,
        InputEventHub inputEventHub,
        DeviceScheduler.DeviceScheduler emulationLoopScheduler,
        InstalledInterruptHandlers installedInterruptHandlers,
        LoadedImageRegistry loadedImages) {
        BiosDataArea = biosDataArea;
        BiosEquipmentDeterminationInt11Handler = biosEquipmentDeterminationInt11Handler;
        BiosKeyboardInt9Handler = biosKeyboardInt9Handler;
        CallbackHandler = callbackHandler;
        CfgCpu = cfgCpu;
        CpuState = cpuState;
        Stack = stack;
        Dos = dos;
        GravisUltraSound = gravisUltraSound;
        IoPortDispatcher = ioPortDispatcher;
        Joystick = joystick;
        KeyboardController = keyboardController;
        InterruptVectorTable = interruptVectorTable;
        KeyboardInt16Handler = keyboardInt16Handler;
        EmulatorBreakpointsManager = emulatorBreakpointsManager;
        Memory = memory;
        MidiDevice = midiDevice;
        PcSpeaker = pcSpeaker;
        DualPic = dualPic;
        SoundBlaster = soundBlaster;
        SystemBiosInt12Handler = systemBiosInt12Handler;
        SystemBiosInt15Handler = systemBiosInt15Handler;
        SystemClockInt1AHandler = systemClockInt1AHandler;
        RealTimeClock = realTimeClock;
        Timer = timer;
        TimerInt8Handler = timerInt8Handler;
        VgaCard = vgaCard;
        VgaRegisters = vgaRegisters;
        VgaIoPortHandler = vgaIoPortHandler;
        VgaRenderer = vgaRenderer;
        VideoInt10Handler = videoInt10Handler;
        VgaRom = vgaRom;
        DmaSystem = dmaSystem;
        OPL = opl;
        SoftwareMixer = mixer;
        MouseDevice = mouseDevice;
        MouseDriver = mouseDriver;
        VgaFunctions = vgaFunctions;
        PauseHandler = pauseHandler;
        InputEventHub = inputEventHub;
        EmulationLoopScheduler = emulationLoopScheduler;
        InstalledInterruptHandlers = installedInterruptHandlers;
        LoadedImages = loadedImages;
    }

    /// <summary>
    /// Captures the state of the chosen devices, so that <see cref="RestoreDeviceState"/> can put them back
    /// later. The CPU registers and the main memory are not part of it.
    /// </summary>
    /// <remarks>
    /// Covered devices: the interrupt controllers, the programmable interval timer, the VGA card (registers, DAC,
    /// video memory planes and latches), the mouse device with the INT 33h mouse driver, the DMA controllers, the
    /// Sound Blaster, the A20 line, the XMS and EMS drivers when DOS loaded them, the state the DOS kernel keeps
    /// outside emulated memory, MSCDEX with the CD-ROM drives, and the date and time of the emulated clock. The
    /// other devices are not covered.
    /// <see cref="MachineDevices.DosOpenFiles"/> adds the DOS open file table. It is not in
    /// <see cref="MachineDevices.All"/>, as it opens and closes host files.
    /// Call this on the emulation thread between two instructions, or while the emulation is paused.
    /// </remarks>
    /// <param name="devices">Devices to capture.</param>
    /// <returns>
    /// The captured state, with a <c>null</c> member for each device left out or not present in the machine.
    /// </returns>
    public MachineDeviceState CaptureDeviceState(MachineDevices devices = MachineDevices.All) {
        DualPicState? pic = null;
        if ((devices & MachineDevices.Pic) != 0) {
            pic = DualPic.CaptureState();
        }
        PitTimerState? pit = null;
        if ((devices & MachineDevices.Pit) != 0) {
            pit = Timer.CaptureState();
        }
        VgaState? vga = null;
        if ((devices & MachineDevices.Vga) != 0) {
            vga = VgaCard.CaptureState();
        }
        DosState? dos = null;
        if ((devices & MachineDevices.Dos) != 0) {
            dos = Dos.CaptureState();
        }
        DosOpenFilesState? dosOpenFiles = null;
        if ((devices & MachineDevices.DosOpenFiles) != 0) {
            dosOpenFiles = Dos.FileManager.CaptureOpenFiles();
        }
        MouseDeviceState? mouseDevice = null;
        MouseDriverState? mouseDriver = null;
        if ((devices & MachineDevices.Mouse) != 0) {
            mouseDevice = MouseDevice.CaptureState();
            mouseDriver = MouseDriver.CaptureState();
        }
        DmaBusState? dma = null;
        if ((devices & MachineDevices.Dma) != 0) {
            dma = DmaSystem.CaptureState();
        }
        SoundBlasterState? soundBlaster = null;
        if ((devices & MachineDevices.SoundBlaster) != 0) {
            soundBlaster = SoundBlaster.CaptureState();
        }
        A20GateState? a20Gate = null;
        if ((devices & MachineDevices.A20Gate) != 0) {
            a20Gate = Memory.A20Gate.CaptureState();
        }
        XmsState? xms = null;
        if ((devices & MachineDevices.Xms) != 0) {
            xms = Dos.Xms?.CaptureState();
        }
        EmsState? ems = null;
        if ((devices & MachineDevices.Ems) != 0) {
            ems = Dos.Ems?.CaptureState();
        }
        EmulatedClockState? clock = null;
        if ((devices & MachineDevices.Clock) != 0) {
            clock = RealTimeClock.Clock.CaptureState();
        }
        MscdexState? cdRom = null;
        if ((devices & MachineDevices.CdRom) != 0) {
            cdRom = Dos.Mscdex.CaptureState();
        }
        return new MachineDeviceState(pic, pit, vga, dos, mouseDevice, mouseDriver, dma, soundBlaster, a20Gate,
            xms, ems, clock, dosOpenFiles, cdRom);
    }

    /// <summary>
    /// Restores the devices a captured state holds, and leaves the others as they are.
    /// </summary>
    /// <remarks>
    /// Call this on the emulation thread between two instructions, or while the emulation is paused. On a machine
    /// whose clock counts CPU cycles, a caller that also sets <see cref="State.Cycles"/> sets it first.
    /// When the state holds the DOS open file table and the caller also restores host files, it follows the order
    /// given for <see cref="DosFileManager.RestoreOpenFiles"/>. The table is restored right after the CD-ROM drives,
    /// as a file can be on the captured disc. When a file cannot be opened, the CD-ROM drives go back to their
    /// state before the call and the other devices stay as they are.
    /// </remarks>
    /// <param name="state">State captured by <see cref="CaptureDeviceState"/>.</param>
    /// <exception cref="InvalidOperationException">
    /// The state holds an XMS or EMS driver state and this machine's DOS did not load that driver,
    /// its DOS allocation strategy or code page is refused, a CD-ROM drive has no image at the state's index, or its
    /// open files cannot be restored. No device is changed in these cases, but another problem in a state that was
    /// changed after the capture can stop the restore partway.
    /// </exception>
    /// <exception cref="KeyNotFoundException">
    /// A drive of the DOS state or a CD-ROM drive is not mounted. No device is changed.
    /// </exception>
    public void RestoreDeviceState(MachineDeviceState state) {
        EnsureCanRestore(state);
        RestoreCdRomAndOpenFiles(state);
        if (state.Pic is { } pic) {
            DualPic.RestoreState(pic);
        }
        if (state.Pit is { } pit) {
            Timer.RestoreState(pit);
        }
        if (state.Vga is { } vga) {
            VgaCard.RestoreState(vga);
        }
        if (state.Dos is { } dos) {
            Dos.RestoreState(dos);
        }
        if (state.MouseDevice is { } mouseDevice) {
            MouseDevice.RestoreState(mouseDevice);
        }
        if (state.MouseDriver is { } mouseDriver) {
            MouseDriver.RestoreState(mouseDriver);
        }
        if (state.Dma is { } dma) {
            DmaSystem.RestoreState(dma);
        }
        if (state.SoundBlaster is { } soundBlaster) {
            SoundBlaster.RestoreState(soundBlaster);
        }
        if (state.A20Gate is { } a20Gate) {
            Memory.A20Gate.RestoreState(a20Gate);
        }
        if (state.Xms is { } xms) {
            Dos.Xms?.RestoreState(xms);
        }
        if (state.Ems is { } ems) {
            Dos.Ems?.RestoreState(ems);
        }
        if (state.Clock is { } clock) {
            RealTimeClock.Clock.RestoreState(clock);
        }
    }

    /// <summary>
    /// Runs before the other devices are restored, as opening the files can fail because of the host. The captured
    /// discs go in first, as the files on them are opened again from the disc in the drive.
    /// </summary>
    private void RestoreCdRomAndOpenFiles(MachineDeviceState state) {
        MscdexState cdRomBefore = Dos.Mscdex.CaptureState();
        if (state.CdRom is { } cdRom) {
            Dos.Mscdex.RestoreState(cdRom);
        }
        if (state.DosOpenFiles is not { } dosOpenFiles) {
            return;
        }
        try {
            Dos.FileManager.RestoreOpenFiles(dosOpenFiles);
        } catch (InvalidOperationException) when (state.CdRom is not null) {
            Dos.Mscdex.RestoreState(cdRomBefore);
            throw;
        }
    }

    private void EnsureCanRestore(MachineDeviceState state) {
        if (state.Xms is not null && Dos.Xms is null) {
            throw new InvalidOperationException("The state holds an XMS driver state and this machine has no XMS driver.");
        }
        if (state.Ems is not null && Dos.Ems is null) {
            throw new InvalidOperationException("The state holds an EMS driver state and this machine has no EMS driver.");
        }
        if (state.Dos is { } dos) {
            Dos.EnsureCanRestore(dos);
        }
        if (state.Clock is { } clock) {
            RealTimeClock.Clock.EnsureCanRestore(clock);
        }
        if (state.CdRom is { } cdRom) {
            Dos.Mscdex.EnsureCanRestore(cdRom);
        }
    }

    /// <summary>
    /// Releases all resources.
    /// </summary>
    /// <param name="disposing">true to release both managed and unmanaged resources; false to release only unmanaged resources.</param>
    private void Dispose(bool disposing) {
        if (!_disposed) {
            if (disposing) {
                MidiDevice.Dispose();
                OPL.Dispose();
                PcSpeaker.Dispose();
                SoftwareMixer.Dispose();
                RealTimeClock.Dispose();
            }
            _disposed = true;
        }
    }

    /// <inheritdoc />
    public void Dispose() {
        // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}
