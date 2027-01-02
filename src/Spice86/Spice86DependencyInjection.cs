namespace Spice86;

using Avalonia;
using Avalonia.Threading;

using CommunityToolkit.Mvvm.Messaging;

using Microsoft.Extensions.Logging;

using Serilog;
using Serilog.Events;

using Spice86.Core.CLI;
using Spice86.Core.CLI.RuntimeOptions;
using Spice86.Core.Emulator;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionExecutor.Expressions;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionRenderer;
using Spice86.Core.Emulator.CPU.CfgCpu.Logging;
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
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.Http;
using Spice86.Core.Emulator.InterruptHandlers.Bios;
using Spice86.Core.Emulator.InterruptHandlers.Bios.Structures;
using Spice86.Core.Emulator.InterruptHandlers.Common.Callback;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.InterruptHandlers.Common.MemoryWriter;
using Spice86.Core.Emulator.InterruptHandlers.Common.RoutineInstall;
using Spice86.Core.Emulator.InterruptHandlers.Dos.Ems;
using Spice86.Core.Emulator.InterruptHandlers.Input.Keyboard;
using Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;
using Spice86.Core.Emulator.InterruptHandlers.SystemClock;
using Spice86.Core.Emulator.InterruptHandlers.Timer;
using Spice86.Core.Emulator.InterruptHandlers.VGA;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.LoadableFile;
using Spice86.Core.Emulator.Mcp;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.Mmu;
using Spice86.Core.Emulator.OperatingSystem;
using Spice86.Core.Emulator.OperatingSystem.Enums;
using Spice86.Core.Emulator.OperatingSystem.Structures;
using Spice86.Core.Emulator.ReverseEngineer;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir;
using Spice86.Core.Emulator.ReverseEngineer.ControlFlowGraph;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Core.Emulator.StateSerialization;
using Spice86.Core.Emulator.StateSerialization.CfgReload;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Core.Emulator.VM.CpuSpeedLimit;
using Spice86.Core.Emulator.VM.DeviceScheduler;
using Spice86.Core.Emulator.VM.Input.Recording;
using Spice86.Logging;
using Spice86.Shared.Diagnostics;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.VM.Breakpoint.Serializable;
using Spice86.Shared.Interfaces;
using Spice86.Shared.Utils;
using Spice86.ViewModels;
using Spice86.ViewModels.Services;
using Spice86.Views;

using System.Reflection;

using ILogger = Microsoft.Extensions.Logging.ILogger;

/// <summary>
/// Class responsible for compile-time dependency injection and runtime emulator lifecycle management
/// </summary>
public class Spice86DependencyInjection : IDisposable {
    private readonly LoggerService _loggerService;
    private readonly McpHttpHost? _mcpHttpTransport;
    private readonly DeviceSchedulerThread? _vgaTimingThread;
    private readonly CfgNodeExecutionCompiler _cfgNodeExecutionCompiler;
    private readonly IShutdownCoordinator _shutdownCoordinator;
    private readonly DebuggerTabRegistry _debuggerTabRegistry;
    private readonly DumpProgressUiService? _dumpProgressUiService;
    private readonly Dos _dos;

    public Machine Machine { get; }
    public ProgramExecutor ProgramExecutor { get; }

    /// <summary>
    /// The single reporter the recorded-data dump logs its phases and steps through. Exposed so the
    /// GUI can show dump progress and tests can subscribe to dump events.
    /// </summary>
    public DumpProgressReporter DumpProgressReporter { get; }

    /// <summary>
    /// The serializer that reads and writes the recorded-data dumps. Exposed so tests can run the
    /// writer directly.
    /// </summary>
    internal EmulatorStateSerializer EmulatorStateSerializer { get; }

    /// <summary>
    /// Gets the headless GUI instance when running in headless mode, or <c>null</c> in UI mode.
    /// </summary>
    public HeadlessGui? HeadlessGui => _gui as HeadlessGui;

    private readonly IGuiVideoPresentation? _gui;
    private readonly IEmulatedClock _emulatedClock;
    private readonly Spice86HttpApiServer? _httpApiServer;

    /// <summary>
    /// Gets shared MCP services used by the modern MCP tool implementation and UI.
    /// </summary>
    internal EmulatorMcpServices McpServices { get; }

    /// <summary>
    /// Gets the function catalogue that tracks function calls and provides information for debugging.
    /// </summary>
    public FunctionCatalogue FunctionCatalogue { get; }


    /// <summary>The mouse state shared between the mouse device, the driver and the GUI.</summary>
    public SharedMouseData SharedMouseData { get; }

    /// <summary>The collector that captures the machine inputs a CFG snapshot partitioning needs.</summary>
    internal GeneratorInputsCollector GeneratorInputsCollector { get; }

    /// <summary>
    /// The single id allocator shared by all CFG nodes. Exposed so tests can verify allocator seeding after reload.
    /// </summary>
    public SequentialIdAllocator CfgIdAllocator { get; }

    private bool _disposed;

    public Spice86DependencyInjection(Configuration configuration)
        : this(configuration, null) {
    }

    internal Spice86DependencyInjection(Configuration configuration, MainWindow? mainWindow) {
        Spice86LoggerState loggerState = new();
        LoggerService loggerService = new(loggerState, CreateLoggerConfiguration);
        _loggerService = loggerService;
        SetLoggingLevel(loggerState, configuration);
        DosRuntimeState dosRuntimeState = RuntimeOptionsMapper.CreateDosRuntimeState(configuration);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Spice86 starting...");
        }

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Set logging level...");
        }

        // Create folder for emulator state serialization / deserialization
        EmulatorStateSerializationFolderFactory emulatorStateSerializationFolderFactory = new(_loggerService);
        EmulatorStateSerializationFolder emulatorStateSerializationFolder =
            emulatorStateSerializationFolderFactory.ComputeFolder(configuration);

        IPauseHandler pauseHandler = new PauseHandler(loggerService);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Pause handler created...");
        }


        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Wall clock created...");
        }

        EmulationStateDataReader emulationStateDataReader = new(emulatorStateSerializationFolder, loggerService);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Recorded data reader created...");
        }

        ExecutionAddresses executionAddresses = emulationStateDataReader.ReadExecutionDataFromFileOrCreate();

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Execution data read...");
        }

        State state = new(configuration.CpuModel);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("State created...");
        }

        // Create breakpoint holders before EmulatorBreakpointsManager to avoid circular dependency
        AddressReadWriteBreakpoints memoryReadWriteBreakpoints = new();
        AddressReadWriteBreakpoints ioReadWriteBreakpoints = new();

        ICyclesLimiter cyclesLimiter = CycleLimiterFactory.Create(state, configuration);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Cycles limiter created...");
        }

        IOPortDispatcher ioPortDispatcher = new(
            ioReadWriteBreakpoints, state,
            loggerService, configuration.FailOnUnhandledPort);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("IO port dispatcher created...");
        }

        Ram ram = new(A20Gate.EndOfHighMemoryArea);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("RAM created...");
        }

        A20Gate a20Gate = new(configuration.A20Gate);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("A20 gate created...");
        }

        IMmu mmu = RealModeMmuFactory.FromCpuModel(configuration.CpuModel);

        Memory memory = new(memoryReadWriteBreakpoints,
            ram, a20Gate,
            mmu,
            initializeResetVector: configuration.InitializeDOS is true);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Memory bus created...");
        }

        EmulatorBreakpointsManager emulatorBreakpointsManager = new(pauseHandler, state, memory,
            memoryReadWriteBreakpoints, ioReadWriteBreakpoints);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Emulator breakpoints manager created...");
        }

        var biosDataArea =
            new BiosDataArea(memory, conventionalMemorySizeKb:
                (ushort)Math.Clamp(ram.Size / 1024, 0, 640));

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("BIOS data area created...");
        }

        DateTimeOffset clockStartTime = configuration.ClockStartTime ?? DateTimeOffset.UtcNow;
        IEmulatedClock emulatedClock = configuration.InstructionTimeScale != null
            ? new CyclesClock(state, configuration.InstructionTimeScale.Value, configuration.ClockJitterSeed, clockStartTime, loggerService)
            : new EmulatedClock(configuration.ClockJitterSeed, clockStartTime, loggerService);
        emulatedClock.SetTimeMultiplier(configuration.TimeMultiplier);
        _emulatedClock = emulatedClock;
        // Register clock and limiter to pause/resume events. Capture the clock through a local rather than the
        // field so the event delegates do not close over this Spice86DependencyInjection instance: the pause
        // handler can be rooted independently (e.g. by the MCP host service graph), and a closure over 'this'
        // would keep the whole Machine graph alive after disposal.
        pauseHandler.Pausing += () => emulatedClock.OnPause();
        pauseHandler.Resumed += () => emulatedClock.OnResume();

        DeviceScheduler emulationLoopScheduler = new(_emulatedClock, loggerService, "Emulation loop");
        FloppyDiskTimingService floppyDiskTimingService = new(state, _emulatedClock, emulationLoopScheduler, FloppyDiskSpeed.Maximum);

        var dualPic = new DualPic(ioPortDispatcher, state, loggerService, configuration.FailOnUnhandledPort);
        GeneratedCodeSelection.Resolved generatedCodeSelection =
            GeneratedCodeSelection.Resolve(configuration.GeneratedCode);
        InstalledInterruptHandlers installedInterruptHandlers =
            new(dualPic.EnumerateHardwareInterruptVectorNumbers());
        ServiceCallEvents serviceCallEvents = installedInterruptHandlers.ServiceCallEvents;

        if (configuration.InitializeDOS is false) {
            loggerService.LogInformation("Masking all PIC IRQs...");
            for (uint irq = 0; irq < 16; irq++) {
                dualPic.SetIrqMask(irq, true);
            }
        }

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Dual PIC created...");
        }

        RealTimeClock realTimeClock = new(state, ioPortDispatcher, dualPic,
            emulationLoopScheduler, _emulatedClock, configuration.FailOnUnhandledPort, loggerService);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("RTC/CMOS created...");
        }

        CallbackHandler callbackHandler = new(state, loggerService);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Callback handler created...");
        }

        InterruptVectorTable interruptVectorTable = new(memory);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Interrupt vector table created...");
        }

        Stack stack = new(memory, state);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Stack created...");
        }

        IEnumerable<FunctionInformation> functionInformationsData =
            emulationStateDataReader.ReadGhidraSymbolsFromFileOrCreate();

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Function information data read...");
        }

        FunctionCatalogue functionCatalogue = new FunctionCatalogue(
            functionInformationsData);
        FunctionCatalogue = functionCatalogue;

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Function catalogue created...");
        }

        FunctionHandler functionHandler = new(memory, state,
            functionCatalogue, configuration.UseCodeOverrideOption, loggerService);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Function handler created...");
        }

        // Create CPU heavy logger if enabled
        AsmRenderingConfig asmRenderingConfig = AsmRenderingConfig.Create(configuration.AsmRenderingStyle);
        NodeToString nodeToString = new NodeToString(asmRenderingConfig);
        CpuHeavyLogger? cpuHeavyLogger = null;
        if (configuration.CpuHeavyLog) {
            IReadOnlyList<CompiledLogExpression> compiledLogExpressions = BuildCompiledLogExpressions(
                configuration, state, memory);
            cpuHeavyLogger = new CpuHeavyLogger(emulatorStateSerializationFolder, configuration.CpuHeavyLogDumpFile, nodeToString, state, asmRenderingConfig, compiledLogExpressions);
            if (loggerService.IsEnabled(LogLevel.Information)) {
                loggerService.LogInformation("CPU heavy logger created. Logging to: {LogFile}",
                    configuration.CpuHeavyLogDumpFile ?? Path.Join(emulatorStateSerializationFolder.Folder, "cpu_heavy.log"));
            }
        }

        CfgNodeExecutionCompilerMonitor cfgNodeExecutionCompilerMonitor = new(loggerService);
        CfgNodeExecutionCompiler cfgNodeExecutionCompiler = new(cfgNodeExecutionCompilerMonitor, loggerService, configuration.JitMode,
            configuration.JitGeneratorIr ? new GeneratorIrRoundTrip() : new IdentityExecutionAstRewriter(),
            configuration.JitGeneratorIr);
        _cfgNodeExecutionCompiler = cfgNodeExecutionCompiler;

        SequentialIdAllocator cfgIdAllocator = new();
        CfgIdAllocator = cfgIdAllocator;
        CfgCpu cfgCpu = new(memory, state, ioPortDispatcher, callbackHandler,
            dualPic, emulatorBreakpointsManager, pauseHandler, functionCatalogue,
            configuration.UseCodeOverrideOption, configuration.FailOnInvalidOpcode, configuration.AllowIvtAddress0, configuration.HltStopsEmulation, configuration.EnableSpeculativeCfgExploration, loggerService, loggerState, cfgNodeExecutionCompiler, cfgIdAllocator, cpuHeavyLogger);
        DiscoveryQueue discoveryQueue = cfgCpu.CfgNodeFeeder.DiscoveryQueue;
        discoveryQueue.EntryPointDecoded += cfgCpu.ExecutionContextManager.RegisterEntryPoint;

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("CfgCpu created...");
        }

        // IO devices
        var timerInt8Handler = new TimerInt8Handler(dualPic, biosDataArea);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Timer int8 handler created...");
        }

        DmaBus dmaSystem =
            new(memory, state, ioPortDispatcher,
                configuration.FailOnUnhandledPort, loggerService);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("DMA controller created...");
        }

        VideoState videoState = new();
        VgaIoPortHandler vgaIoPortHandler = new(state, ioPortDispatcher,
            loggerService, videoState, _emulatedClock, configuration.FailOnUnhandledPort);
        VgaBlinkState vgaBlinkState = new();
        IVgaRenderer256Color renderer256Color = VgaRenderer256ColorSimd.CreateBestRenderer();
        Renderer vgaRenderer = new(memory, videoState, vgaBlinkState, loggerService, renderer256Color);

        bool isSyncRendering = configuration.RenderingMode == RenderingMode.Sync;

        // In sync mode, VGA events go on the emulation loop's scheduler.
        // In async mode, a separate scheduler is created for the UI thread.
        DeviceScheduler vgaScheduler = isSyncRendering
            ? emulationLoopScheduler
            : new DeviceScheduler(_emulatedClock, loggerService, "VGA");

        VgaTimingEngine vgaTimingEngine = new(videoState, vgaScheduler,
            _emulatedClock, vgaRenderer, vgaBlinkState);
        VgaRom vgaRom = new(loggerService);
        memory.RegisterMapping(VgaRom.Segment << 4, vgaRom.Size, vgaRom);
        VgaFunctionality vgaFunctionality = new VgaFunctionality(memory,
            interruptVectorTable, ioPortDispatcher,
            biosDataArea, vgaRom, videoState,
            bootUpInTextMode: configuration.InitializeDOS is not false);
        VgaBios vgaBios = new VgaBios(memory, cfgCpu, stack,
            state, serviceCallEvents, vgaFunctionality, biosDataArea, loggerService);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Video card support classes created...");
        }

        BiosEquipmentDeterminationInt11Handler biosEquipmentDeterminationInt11Handler = new(memory,
            cfgCpu, stack, state, serviceCallEvents, loggerService);
        SystemBiosInt12Handler systemBiosInt12Handler = new(memory, cfgCpu, stack,
            state, serviceCallEvents, biosDataArea, loggerService);

        // memoryAsmWriter is common to InterruptInstaller and
        // AssemblyRoutineInstaller so that they both write at the
        // same address (Bios Segment F000)
        LoadedImageRegistry loadedImageRegistry = new();
        MemoryAsmWriter memoryAsmWriter = new(memory,
            new SegmentedAddress(
                configuration.ProvidedAsmHandlersSegment, 0),
            callbackHandler) {
            ImageRegistry = loadedImageRegistry
        };

        SharedMouseData sharedMouseData = new();
        SharedMouseData = sharedMouseData;

        // The facts DOS and the mouse driver record during the run: a CFG reload merges the facts
        // of the dumped run back in before the program runs again.
        RecordedRunFacts recordedRunFacts = new();

        SystemBiosInt15Handler systemBiosInt15Handler = new(configuration, memory,
            cfgCpu, stack, state, serviceCallEvents, a20Gate, biosDataArea, emulationLoopScheduler,
            ioPortDispatcher, loggerService, configuration.InitializeDOS is not false);
        SystemBiosInt14Handler systemBiosInt14Handler = new(memory,
            cfgCpu, stack, state, serviceCallEvents, biosDataArea, ioPortDispatcher, loggerService);
        SystemBiosInt17Handler systemBiosInt17Handler = new(memory,
            cfgCpu, stack, state, serviceCallEvents, biosDataArea, loggerService);

        SystemClockInt1AHandler systemClockInt1AHandler = new(memory, biosDataArea,
            realTimeClock, cfgCpu, stack, state, serviceCallEvents, loggerService);
        RtcInt70Handler rtcInt70Handler = new(memory, cfgCpu, stack, state, serviceCallEvents,
            dualPic, biosDataArea, ioPortDispatcher, loggerService);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("BIOS interrupt handlers created...");
        }

        AudioRuntimeOptions audioRuntimeOptions = RuntimeOptionsMapper.ToAudioRuntimeOptions(configuration);

        SoftwareMixer mixer = new(audioRuntimeOptions.AudioEngine, pauseHandler);
        DriveActivityNotifier driveActivityNotifier = new();
        var midiDevice = new Midi(configuration, mixer, state,
            ioPortDispatcher, audioRuntimeOptions.Mt32RomsPath,
            configuration.FailOnUnhandledPort, loggerService);
        PcSpeaker pcSpeaker = new(mixer, state, ioPortDispatcher,
            loggerService, emulationLoopScheduler, _emulatedClock, configuration.FailOnUnhandledPort);

        PitTimer pitTimer = new(ioPortDispatcher, state, dualPic, pcSpeaker, emulationLoopScheduler, _emulatedClock,
            loggerService, configuration.FailOnUnhandledPort);

        pcSpeaker.AttachPitControl(pitTimer);
        loggerService.LogInformation("PIT created...");

        loggerService.LogInformation("SoundBlaster configured with {SBConfig}", audioRuntimeOptions);

        Opl3Fm opl = new(audioRuntimeOptions, mixer, state, _emulatedClock, ioPortDispatcher,
            configuration.FailOnUnhandledPort, loggerService);

        SoundBlaster soundBlaster = new(ioPortDispatcher,
            state, dmaSystem, dualPic, mixer, opl, loggerService,
            emulationLoopScheduler, _emulatedClock,
            audioRuntimeOptions);
        GravisUltraSound gravisUltraSound = new(state, ioPortDispatcher,
            configuration.FailOnUnhandledPort, loggerService);

        loggerService.LogInformation("Sound devices created...");

        MemoryDumpOptions memoryDumpOptions = RuntimeOptionsMapper.ToMemoryDumpOptions(dosRuntimeState);
        MemoryDataExporter memoryDataExporter = new(memory, callbackHandler, memoryDumpOptions);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Memory data exporter created...");
        }

        ListingExporter listingExporter = new(cfgCpu, nodeToString);

        ChangedMemoryMap changedMemoryMap = new(memory, memoryReadWriteBreakpoints, loadedImageRegistry);
        InterruptInstaller interruptInstaller = new(interruptVectorTable, memoryAsmWriter,
            functionCatalogue, loggerState, installedInterruptHandlers);
        AssemblyRoutineInstaller assemblyRoutineInstaller =
            new AssemblyRoutineInstaller(memoryAsmWriter, functionCatalogue);

        ExecutionAddressesExtractor executionAddressesExtractor = new(cfgCpu, executionAddresses);
        CfgBlockGraphExporter cfgBlockGraphExporter = new();
        CfgFunctionPartitioner cfgFunctionPartitioner = new();
        GeneratorInputsCollector generatorInputsCollector = new(installedInterruptHandlers,
            interruptVectorTable, callbackHandler, loadedImageRegistry, recordedRunFacts,
            changedMemoryMap, memory, ioPortDispatcher, configuration.ProgramEntryPointSegment);
        GeneratorInputsCollector = generatorInputsCollector;
        CfgCpuSnapshotBuilder cfgCpuSnapshotBuilder = new(cfgBlockGraphExporter, cfgFunctionPartitioner,
            functionCatalogue, generatorInputsCollector, loggerService);
        CfgBlocksJsonExporter cfgBlocksJsonExporter = new(cfgCpuSnapshotBuilder);
        GeneratorOptions generatorOptions = generatedCodeSelection.ToOptions();
        CfgCSharpDumper cfgCSharpDumper = new(new CfgCSharpGenerator(generatorOptions,
            maxLinesPerFile: CfgCSharpGenerator.MaxLinesPerFile), loggerService);
        DumpProgressReporter dumpProgressReporter = new(loggerService, new SystemTimeProvider());
        DumpProgressReporter = dumpProgressReporter;
        InputRecording inputRecording = new(isEnabled: configuration.ReproducibleRun is not null);
        EmulationStateDataWriter emulationStateDataWriter = new(state, executionAddressesExtractor, memoryDataExporter,
            listingExporter, cfgCpuSnapshotBuilder, changedMemoryMap, cfgBlocksJsonExporter, cfgCSharpDumper, cfgCpu.ExecutionContextManager, functionCatalogue, emulatorStateSerializationFolder, emulatorBreakpointsManager,
            configuration, cfgCpu.CfgNodeFeeder.NodeIndex, discoveryQueue, recordedRunFacts, inputRecording, dumpProgressReporter, loggerService);
        EmulatorStateSerializer emulatorStateSerializer = new(emulatorStateSerializationFolder,
            emulationStateDataReader, emulationStateDataWriter);
        EmulatorStateSerializer = emulatorStateSerializer;

        SerializableUserBreakpointCollection deserializedUserBreakpoints =
            emulationStateDataReader.ReadBreakpointsFromFileOrCreate();

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Emulator state serializer created...");
        }

        BiosKeyboardBuffer biosKeyboardBuffer = new BiosKeyboardBuffer(memory, biosDataArea);
        KeyboardInt16Handler keyboardInt16Handler = new(
            memory, ioPortDispatcher, biosDataArea, cfgCpu, stack, state, serviceCallEvents, loggerService,
            biosKeyboardBuffer);

        ExpandedMemoryManager? emsManager = null;
        if (configuration.Ems is not false || configuration.Xms is not false) {
            emsManager = new ExpandedMemoryManager(memory, cfgCpu, stack, state, serviceCallEvents, loggerService);
        }

        DosOptions dosOptions = RuntimeOptionsMapper.ToDosOptions(configuration, dosRuntimeState);
        Dos dos = new Dos(dosOptions, memory, cfgCpu, stack,
            state, biosKeyboardBuffer,
            keyboardInt16Handler, biosDataArea, vgaFunctionality,
            new Dictionary<string, string> {
                { "BLASTER", soundBlaster.BlasterString } }, ioPortDispatcher, loggerService,
            floppyDiskTimingService,
            mixer, driveActivityNotifier, a20Gate, memoryAsmWriter, callbackHandler, emsManager,
            loadedImageRegistry, emulatedClock, serviceCallEvents, recordedRunFacts);

        _dos = dos;

        if (configuration.Xms is not false && loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("DOS XMS driver created...");
        }

        EmulatorMcpServices emulatorMcpServices = new(memory, state, functionCatalogue, cfgCpu,
            ioPortDispatcher, vgaRenderer, pauseHandler, emsManager, dos.Xms,
            emulatorBreakpointsManager, cfgBlocksJsonExporter, emulatorStateSerializer, loggerService);

        DmaChannel fdcDmaChannel = dmaSystem.GetChannel(2)
            ?? throw new InvalidOperationException("DMA channel 2 unavailable for Floppy Disk Controller.");
        FloppyDiskTransferService floppyDiskTransferService = new(dos.DosDriveManager, fdcDmaChannel, driveActivityNotifier, floppyDiskTimingService);
        _ = new FloppyDiskController(state, ioPortDispatcher,
            configuration.FailOnUnhandledPort, loggerService, dualPic, floppyDiskTransferService);
        SystemBiosInt13Handler systemBiosInt13Handler = new(memory,
            cfgCpu, stack, state, serviceCallEvents, dos.DosDriveManager, driveActivityNotifier, floppyDiskTimingService, loggerService);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Floppy controller and BIOS disk handler created...");
        }

        ManualDumpRunner manualDumpRunner = new();
        MainWindowServices? mainWindowServices = null;
        InputReplay inputReplay = new(emulationStateDataReader.ReadInputRecordingOrEmpty(configuration.ReplayInput));
        InputEventHub inputEventHub;

        if (mainWindow != null) {
            UIDispatcher uiDispatcher = new UIDispatcher(Dispatcher.UIThread);
            HostStorageProvider hostStorageProvider = new HostStorageProvider(
                mainWindow.StorageProvider, emulatorStateSerializer, manualDumpRunner);
            TextClipboard textClipboard = new TextClipboard(mainWindow.Clipboard);

            PerformanceTracker performanceTracker = new PerformanceTracker(new SystemTimeProvider());
            PerformanceViewModel performanceViewModel = new PerformanceViewModel(
                state, pauseHandler, uiDispatcher, performanceTracker);

            IExceptionHandler exceptionHandler = configuration.HeadlessMode switch {
                null => new MainWindowExceptionHandler(pauseHandler),
                _ => new HeadlessModeExceptionHandler(uiDispatcher)
            };

            EmulatorDisplayViewModel displayViewModel = new EmulatorDisplayViewModel(uiDispatcher, pauseHandler, sharedMouseData, loggerService);
            vgaFunctionality.VideoModeChanged += displayViewModel.OnVideoModeChanged;

            inputEventHub = new(_emulatedClock, state, inputRecording, inputReplay, displayViewModel, displayViewModel);

            _gui = displayViewModel;
            mainWindowServices = new MainWindowServices(mainWindow, uiDispatcher, hostStorageProvider,
                textClipboard, displayViewModel, performanceViewModel, exceptionHandler);
        } else {
            HeadlessGui headlessGui = new HeadlessGui();
            _gui = headlessGui;
            inputEventHub = new InputEventHub(_emulatedClock, state, inputRecording, inputReplay, headlessGui, headlessGui);
        }

        InputReplayDriver inputReplayDriver = new(
            inputReplay, configuration.ReplayInputBy, inputEventHub,
            emulatorBreakpointsManager, emulationLoopScheduler);

        EmulationLoop emulationLoop = new(
            functionHandler, cfgCpu,
            state, emulationLoopScheduler, emulatorBreakpointsManager,
            pauseHandler, inputEventHub, cyclesLimiter, loggerService);

        // In async mode, a dedicated thread pumps VGA timing events.
        _vgaTimingThread = isSyncRendering
            ? null
            : new DeviceSchedulerThread(vgaScheduler, _emulatedClock, pauseHandler, "VGA Timing");
        VgaCard vgaCard = new(_gui, vgaRenderer, vgaIoPortHandler, vgaRenderer.VideoMemory, loggerService);
        vgaCard.SubscribeToEvents();

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("VGA card created...");
        }

        Intel8042Controller intel8042Controller = new(
            state, ioPortDispatcher, a20Gate, dualPic, emulationLoopScheduler,
            configuration.FailOnUnhandledPort, loggerService, inputEventHub);
        BiosKeyboardInt9Handler biosKeyboardInt9Handler = new(memory, biosDataArea,
            stack, state, serviceCallEvents, cfgCpu, dualPic, systemBiosInt15Handler,
            intel8042Controller, biosKeyboardBuffer, loggerService);
        Mouse mouse = new(state, sharedMouseData, dualPic,
            configuration.Mouse, loggerService, configuration.FailOnUnhandledPort, _emulatedClock, emulationLoopScheduler,
            inputEventHub);
        MouseDriver mouseDriver = new(state, sharedMouseData, memory, mouse,
            vgaFunctionality, loggerService,
            discoveryQueue,
            recordedRunFacts,
            configuration.InitializeDOS is false ? new MouseDriverState() : new MouseDriverState(memory, AllocateMouseDriverStateSegment(_dos.MemoryManager, _dos.ProcessManager)),
            inputEventHub);
        Joystick joystick = new(state, ioPortDispatcher,
            configuration.FailOnUnhandledPort, loggerService);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Input devices created...");
        }

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Emulation loop created...");
        }

        var dummyInt1CHandler = new DummyInt1CHandler();

        BiosMouseInt74Handler mouseIrq12Handler = new(dualPic, memory,
            discoveryQueue);
        if (configuration.InitializeDOS is not false) {
            // Register the BIOS interrupt handlers
            interruptInstaller.InstallInterruptHandler(vgaBios);
            interruptInstaller.InstallInterruptHandler(dummyInt1CHandler);
            interruptInstaller.InstallInterruptHandler(timerInt8Handler);
            interruptInstaller.InstallInterruptHandler(biosKeyboardInt9Handler);
            interruptInstaller.InstallInterruptHandler(biosEquipmentDeterminationInt11Handler);
            interruptInstaller.InstallInterruptHandler(systemBiosInt12Handler);
            interruptInstaller.InstallInterruptHandler(systemBiosInt14Handler);
            interruptInstaller.InstallInterruptHandler(systemBiosInt15Handler);
            interruptInstaller.InstallInterruptHandler(systemBiosInt17Handler);
            interruptInstaller.InstallInterruptHandler(keyboardInt16Handler);
            interruptInstaller.InstallInterruptHandler(systemClockInt1AHandler);
            interruptInstaller.InstallInterruptHandler(systemBiosInt13Handler);
            interruptInstaller.InstallInterruptHandler(rtcInt70Handler);
            interruptInstaller.InstallInterruptHandler(mouseIrq12Handler);
            InstallDefaultInterruptHandlers(interruptInstaller, dualPic, biosDataArea, loggerService);
        }

        emulatorMcpServices.InputEventHub = inputEventHub;
        emulatorMcpServices.SoundBlaster = soundBlaster;
        emulatorMcpServices.Opl3Fm = opl;
        emulatorMcpServices.PcSpeaker = pcSpeaker;
        emulatorMcpServices.Midi = midiDevice;
        emulatorMcpServices.VgaFunctionality = vgaFunctionality;
        emulatorMcpServices.BiosDataArea = biosDataArea;
        emulatorMcpServices.InterruptVectorTable = interruptVectorTable;
        emulatorMcpServices.Dos = dos;

        IDiscSwapper? capturedDiscSwapper = null;
        DrivesMenuViewModel? capturedDrivesMenuViewModel = null;
        if (mainWindowServices is not null) {
            capturedDiscSwapper = dos;
            DrivesMenuViewModel drivesMenuViewModel = new(
                dos, dos, dos,
                mainWindowServices.HostStorageProvider, new NullDriveEventNotifier(), driveActivityNotifier,
                dos, dos);
            drivesMenuViewModel.StartPolling();
            capturedDrivesMenuViewModel = drivesMenuViewModel;
        }

        if (configuration.InitializeDOS is not false) {
            // Register the DOS interrupt handlers
            interruptInstaller.InstallInterruptHandler(dos.DosInt22Handler);
            interruptInstaller.InstallInterruptHandler(dos.DosInt20Handler);
            interruptInstaller.InstallInterruptHandler(dos.DosInt21Handler);
            interruptInstaller.InstallInterruptHandler(dos.DosInt23Handler);
            interruptInstaller.InstallInterruptHandler(dos.DosInt24Handler);
            interruptInstaller.InstallInterruptHandler(dos.DosInt2FHandler);
            interruptInstaller.InstallInterruptHandler(dos.DosInt25Handler);
            interruptInstaller.InstallInterruptHandler(dos.DosInt26Handler);
            interruptInstaller.InstallInterruptHandler(dos.DosInt27Handler);
            interruptInstaller.InstallInterruptHandler(dos.DosInt28Handler);
            interruptInstaller.InstallInterruptHandler(dos.DosInt2aHandler);
            if (dos.Ems is not null) {
                interruptInstaller.InstallInterruptHandler(dos.Ems);
            }

            var mouseInt33Handler = new MouseInt33Handler(memory,
                cfgCpu, stack, state, serviceCallEvents, loggerService, mouseDriver, mouse);
            interruptInstaller.InstallInterruptHandler(mouseInt33Handler);

            SegmentedAddress mouseDriverAddress =
                assemblyRoutineInstaller.InstallAssemblyRoutine(mouseDriver, "provided_mouse_driver");
            // The assembler writes the driver's initial pointer directly, without a switcher notification.
            if (mouseDriver.CurrentCall is { } driverCall) {
                discoveryQueue.RegisterCallTarget(driverCall.CallSite, driverCall.Target);
            }
            // External IRQs may never fire. Queue their roots before connecting IRQ 12 to
            // the driver. Exploration of that edge supplies the call site registered above.
            discoveryQueue.QueueKnownSafeHandlers(installedInterruptHandlers.HardwareAddresses);
            mouseIrq12Handler.SetMouseDriverAddress(mouseDriverAddress);
        }

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Disk operating system created...");
        }

        Machine machine = new Machine(biosDataArea, biosEquipmentDeterminationInt11Handler,
            biosKeyboardInt9Handler,
            callbackHandler,
            cfgCpu, state, stack, dos, gravisUltraSound, ioPortDispatcher,
            joystick, intel8042Controller, interruptVectorTable, keyboardInt16Handler,
            emulatorBreakpointsManager, memory, midiDevice, pcSpeaker,
            dualPic, soundBlaster, systemBiosInt12Handler,
            systemBiosInt15Handler, systemClockInt1AHandler, realTimeClock,
            pitTimer,
            timerInt8Handler,
            vgaCard, videoState, vgaIoPortHandler,
            vgaRenderer, vgaBios, vgaRom,
            dmaSystem, opl, mixer, mouse, mouseDriver,
            vgaFunctionality, pauseHandler, inputEventHub, emulationLoopScheduler,
            installedInterruptHandlers);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Machine created...");
        }

        if (configuration.HttpApiPort != 0) {
            _httpApiServer = new Spice86HttpApiServer(state, memory, pauseHandler, loggerService, configuration.HttpApiPort);
        }

        DictionaryUtils.AddAll(functionCatalogue.FunctionInformations,
            ReadFunctionOverrides(configuration, machine, loggerService));

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Function overrides added...");
        }

        ShutdownCoordinator shutdownCoordinator = new(
            _vgaTimingThread,
            _emulatedClock,
            _httpApiServer,
            cfgNodeExecutionCompiler,
            machine,
            loggerService);

        _shutdownCoordinator = shutdownCoordinator;

        ProgramLoadOptions programLoadOptions = RuntimeOptionsMapper.ToProgramLoadOptions(configuration, dosRuntimeState);
        ProgramBootstrapper programBootstrapper = new ProgramBootstrapper(
            programLoadOptions, memory, state, dos.DosInt21Handler, loadedImageRegistry, loggerService);
        ExecutionPolicyOptions executionPolicyOptions = RuntimeOptionsMapper.ToExecutionPolicyOptions(configuration);
        ExecutionPolicy executionPolicy = new ExecutionPolicy(
            executionPolicyOptions, memory, cfgCpu, state, pauseHandler,
            emulatorBreakpointsManager, emulationLoop, emulatorStateSerializer, loggerService);
        ProgramExecutor createdProgramExecutor = new(
            programBootstrapper, executionPolicy, emulationLoop,
            emulatorStateSerializer, shutdownCoordinator, inputReplayDriver, loggerService);

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Program executor created...");
        }

        // Reload a previously dumped CFG graph into live state, if requested and available. Must run
        // before CfgCpu.SignalEntry (later, in EmulationLoop) so resumed execution reconnects to the
        // reloaded graph instead of building a disconnected one. Reconstruction parses each node's own
        // stored bytes, so it does not depend on the program image already being loaded in memory; that
        // image only matters later, when resumed execution memory-matches a reloaded node.
        ReloadCfgGraphIfRequested(configuration, emulationStateDataReader, cfgCpu, state,
            cfgNodeExecutionCompiler, loggerService, cfgIdAllocator, changedMemoryMap, recordedRunFacts);

        McpHttpHost? mcpHttpTransport = null;

        // Collect additional MCP tool assemblies and services from override supplier
        IEnumerable<Assembly>? additionalToolAssemblies = null;
        IEnumerable<object>? additionalMcpServices = null;
        if (configuration.OverrideSupplier is IMcpToolSupplier mcpToolSupplier) {
            additionalToolAssemblies = mcpToolSupplier.GetMcpToolAssemblies();
            additionalMcpServices = mcpToolSupplier.GetMcpServices();
        }

        if (configuration.McpHttpPort != 0) {
            mcpHttpTransport = new McpHttpHost(loggerService);
            try {
                mcpHttpTransport.Start(emulatorMcpServices, configuration.McpHttpPort, additionalToolAssemblies, additionalMcpServices);
                if (loggerService.IsEnabled(LogLevel.Information)) {
                    loggerService.LogInformation("MCP HTTP transport started on port {Port}", mcpHttpTransport.Port);
                }
            } catch (Exception ex) when (ex is InvalidOperationException or IOException) {
                loggerService.LogWarning(ex, "Failed to configure MCP HTTP transport on port {Port}; MCP HTTP will be unavailable", configuration.McpHttpPort);
                mcpHttpTransport.Stop();
                mcpHttpTransport = null;
            }
        }

        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("BIOS and DOS interrupt handlers created...");
        }

        _debuggerTabRegistry = new DebuggerTabRegistry();
        Machine = machine;
        ProgramExecutor = createdProgramExecutor;
        McpServices = emulatorMcpServices;
        _mcpHttpTransport = mcpHttpTransport;
        pauseHandler.Pausing += () => inputEventHub.ReleaseAllKeys();

        if (mainWindowServices is not null) {
            _dumpProgressUiService = new DumpProgressUiService(
                dumpProgressReporter, mainWindowServices.UiDispatcher, mainWindowServices.Window);
            EmulatorSession session = new EmulatorSession(
                createdProgramExecutor, mainWindowServices.UiDispatcher, mainWindowServices.ExceptionHandler,
                loggerService);
            McpStatusViewModel mcpStatusViewModel = new McpStatusViewModel(
                emulatorMcpServices, configuration.McpHttpPort);

            MainWindowViewModel mainWindowViewModel = new MainWindowViewModel(
                mainWindowServices.DisplayViewModel, session, mainWindowServices.PerformanceViewModel,
                mcpStatusViewModel,
                capturedDrivesMenuViewModel, capturedDiscSwapper,
                configuration, mainWindowServices.UiDispatcher, mainWindowServices.TextClipboard, loggerState,
                pauseHandler,
                inputEventHub, cyclesLimiter, mainWindowServices.HostStorageProvider, dos.ProcessManager,
                manualDumpRunner, loggerService);

            mainWindowViewModel.OnWindowDeactivated = () => inputEventHub.ReleaseAllKeys();
            IMessenger messenger = WeakReferenceMessenger.Default;

            BreakpointsTabPlugin breakpointsTabPlugin = new(state, pauseHandler, messenger,
                emulatorBreakpointsManager, mainWindowServices.UiDispatcher, mainWindowServices.TextClipboard,
                memory);
            breakpointsTabPlugin.Register(_debuggerTabRegistry);

            BreakpointsViewModel breakpointsViewModel = _debuggerTabRegistry.Get<BreakpointsViewModel>(DebuggerTabId.Breakpoints);
            breakpointsViewModel.RestoreBreakpoints(deserializedUserBreakpoints);

            DisassemblyTabPlugin disassemblyTabPlugin = new(emulatorBreakpointsManager, memory,
                state, functionCatalogue.FunctionInformations, breakpointsViewModel, pauseHandler,
                mainWindowServices.UiDispatcher, messenger, mainWindowServices.TextClipboard, loggerService);
            disassemblyTabPlugin.Register(_debuggerTabRegistry);

            DevicesTabPlugin devicesTabPlugin = new(videoState.DacRegisters.ArgbPalette,
                mainWindowServices.UiDispatcher, vgaRenderer, videoState, vgaTimingEngine,
                mainWindowServices.HostStorageProvider, midiDevice);
            devicesTabPlugin.Register(_debuggerTabRegistry);

            DosTabPlugin dosTabPlugin = new(dos.MemoryManager, dos.Ems, dos.Xms,
                dos.DosSwappableDataArea, memory, pauseHandler);
            dosTabPlugin.Register(_debuggerTabRegistry);

            CpuTabPlugin cpuTabPlugin = new(state, memory, pauseHandler, mainWindowServices.UiDispatcher);
            cpuTabPlugin.Register(_debuggerTabRegistry);

            CfgCpuTabPlugin cfgCpuTabPlugin = new(mainWindowServices.UiDispatcher,
                cfgCpu.ExecutionContextManager, pauseHandler, nodeToString, asmRenderingConfig,
                cfgBlockGraphExporter);
            cfgCpuTabPlugin.Register(_debuggerTabRegistry);

            StructureViewModelFactory structureViewModelFactory = new(configuration,
                state, loggerService, pauseHandler);

            MemoryTabPlugin memoryTabPlugin = new(memory, memoryDataExporter, state, stack,
                breakpointsViewModel, pauseHandler, messenger, mainWindowServices.UiDispatcher,
                mainWindowServices.TextClipboard, mainWindowServices.HostStorageProvider,
                structureViewModelFactory, dos.Ems, dos.Xms);
            memoryTabPlugin.Register(_debuggerTabRegistry);

            DebugWindowViewModel debugWindowViewModel = new(
                WeakReferenceMessenger.Default, mainWindowServices.UiDispatcher, pauseHandler,
                _debuggerTabRegistry);

            SoftwareMixerViewModel mixerViewModel = new(mixer, soundBlaster, opl);

            if (Application.Current is not null) {
                Application.Current.Resources[nameof(DebugWindowViewModel)] =
                    debugWindowViewModel;
                Application.Current.Resources[nameof(SoftwareMixerViewModel)] =
                    mixerViewModel;
                Application.Current.Resources[nameof(McpStatusViewModel)] =
                    mainWindowViewModel.McpStatusViewModel;
            }
            mainWindowServices.Window.DataContext = mainWindowViewModel;
        }
    }

    /// <summary>The UI-only services built together when a <see cref="MainWindow"/> exists.</summary>
    private sealed record MainWindowServices(MainWindow Window, UIDispatcher UiDispatcher,
        HostStorageProvider HostStorageProvider, TextClipboard TextClipboard,
        EmulatorDisplayViewModel DisplayViewModel, PerformanceViewModel PerformanceViewModel,
        IExceptionHandler ExceptionHandler);

    private readonly byte[] _defaultIrqs = [3, 4, 5, 7, 10, 11];

    private void InstallDefaultInterruptHandlers(InterruptInstaller interruptInstaller, DualPic dualPic,
        BiosDataArea biosDataArea, LoggerService loggerService) {
        _loggerService.LogInformation("Installing default interrupt handlers for IRQs {IRQs}...",
            string.Join(", ", _defaultIrqs));
        foreach (byte irq in _defaultIrqs) {
            interruptInstaller.InstallInterruptHandler(new DefaultIrqHandler(dualPic, irq, biosDataArea,
                loggerService));
        }
    }

    public void HeadlessModeStart() {
        if (_loggerService.IsEnabled(LogLevel.Information)) {
            _loggerService.LogInformation("Finally starting headless mode...");
        }

        ProgramExecutor.Run();
    }

    /// <summary>
    ///     Allocates the emulated memory block that holds the live INT 33h mouse driver state, in an upper
    ///     memory block when upper memory is available, like the real mouse drivers do (cutemouse AllocUMB).
    ///     The allocation uses the best-fit-high-then-low strategy: try upper memory blocks first, then
    ///     fall back to conventional memory. The block is preceded by a permanent fake PSP that owns it, so
    ///     process cleanup cannot free the driver state when a program exits.
    /// </summary>
    /// <param name="memoryManager">The emulated DOS memory manager.</param>
    /// <param name="processManager">The emulated DOS process manager, used to create the fake PSP.</param>
    /// <returns>The segment of the allocated driver state, after the fake PSP.</returns>
    private static ushort AllocateMouseDriverStateSegment(DosMemoryManager memoryManager, DosProcessManager processManager) {
        ushort paragraphs = DosProgramSegmentPrefix.PspSizeInParagraphs + (MouseDriverState.Size + 15) / 16;
        DosMemoryAllocationStrategy previousStrategy = memoryManager.AllocationStrategy;
        memoryManager.AllocationStrategy = DosMemoryAllocationStrategy.BestFitHighThenLow;
        DosMemoryControlBlock block = memoryManager.AllocateMemoryBlock(paragraphs)
            ?? throw new InvalidOperationException("No memory block available for the mouse driver state.");
        memoryManager.AllocationStrategy = previousStrategy;
        processManager.CreateFakeTsrPsp(block.DataBlockSegment, paragraphs);
        return (ushort)(block.DataBlockSegment + DosProgramSegmentPrefix.PspSizeInParagraphs);
    }

    private static void SetLoggingLevel(Spice86LoggerState loggerState, Configuration configuration) {
        if (configuration.SilencedLogs) {
            loggerState.AreLogsSilenced = true;
        } else if (configuration.WarningLogs) {
            loggerState.LogLevelSwitch.MinimumLevel = LogEventLevel.Warning;
        } else if (configuration.VerboseLogs) {
            loggerState.LogLevelSwitch.MinimumLevel = LogEventLevel.Verbose;
        }
    }

    private static Serilog.LoggerConfiguration CreateLoggerConfiguration(Spice86LoggerState loggerState) {
        Serilog.LoggerConfiguration configuration = Spice86LoggerConfigurationFactory.Create(loggerState);
        configuration.WriteTo.Async(conf => conf.Console(outputTemplate: Spice86LoggerConfigurationFactory.LogFormat));
        configuration.WriteTo.Async(conf2 => conf2.Debug(outputTemplate: Spice86LoggerConfigurationFactory.LogFormat));
        configuration.WriteTo.Async(conf3 =>
            conf3.File("logs/log-.txt", outputTemplate: Spice86LoggerConfigurationFactory.LogFormat, rollingInterval: Serilog.RollingInterval.Day));
        return configuration;
    }

    private static void ReloadCfgGraphIfRequested(Configuration configuration,
        EmulationStateDataReader emulationStateDataReader, CfgCpu cfgCpu, State state,
        CfgNodeExecutionCompiler cfgNodeExecutionCompiler, ILogger loggerService,
        SequentialIdAllocator cfgIdAllocator, ChangedMemoryMap changedMemoryMap,
        RecordedRunFacts recordedRunFacts) {
        if (!configuration.ReloadCfgGraph) {
            return;
        }
        CfgReloadDump? reloadDump = emulationStateDataReader.ReadCfgReloadFromFileOrNull();
        if (reloadDump == null) {
            return;
        }
        new CfgGraphReloader(cfgCpu, state, cfgNodeExecutionCompiler, cfgIdAllocator, recordedRunFacts).Reload(reloadDump);
        if (reloadDump.WatchedAreas is not null || reloadDump.ChangedRanges is not null) {
            changedMemoryMap.Restore(ChangedMemorySnapshot.FromReloadDump(reloadDump));
        }
        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("CFG graph reloaded from dump...");
        }
    }

    private static IReadOnlyList<CompiledLogExpression> BuildCompiledLogExpressions(
        Configuration configuration, State state, IMemory memory) {
        if (configuration.CpuHeavyLogExpressions == null
            || configuration.CpuHeavyLogExpressions.Length == 0) {
            return Array.Empty<CompiledLogExpression>();
        }
        LogExpressionCompiler compiler = new(state, memory);
        List<CompiledLogExpression> result = new(configuration.CpuHeavyLogExpressions.Length);
        foreach (string namedExpr in configuration.CpuHeavyLogExpressions) {
            result.Add(compiler.Compile(namedExpr));
        }
        return result;
    }

    private static Dictionary<SegmentedAddress, FunctionInformation> GenerateFunctionInformations(
        ILogger loggerService, Configuration configuration, Machine machine) {
        Dictionary<SegmentedAddress, FunctionInformation> res = new();
        if (configuration.OverrideSupplier == null) {
            return res;
        }

        if (loggerService.IsEnabled(LogLevel.Trace)) {
            loggerService.LogTrace("Override supplied: {OverrideSupplier}",
                configuration.OverrideSupplier);
        }

        foreach (KeyValuePair<SegmentedAddress, FunctionInformation> element in
                 configuration.OverrideSupplier.GenerateFunctionInformations(
                     loggerService, configuration, configuration.ProgramEntryPointSegment,
                     machine)) {
            res.Add(element.Key, element.Value);
        }

        return res;
    }

    private static Dictionary<SegmentedAddress, FunctionInformation> ReadFunctionOverrides(
        Configuration configuration, Machine machine, ILogger loggerService) {
        if (configuration.OverrideSupplier != null) {
            return GenerateFunctionInformations(loggerService, configuration, machine);
        }

        return new Dictionary<SegmentedAddress, FunctionInformation>();
    }

    /// <inheritdoc cref="IDisposable" />
    public void Dispose() {
        // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing) {
        if (!_disposed) {
            if (disposing) {
                // Release host files DOS still has open so they can be deleted on Windows.
                _dos.CloseAllOpenFiles();

                _debuggerTabRegistry.Dispose();
                _dumpProgressUiService?.Dispose();
                _mcpHttpTransport?.Stop();

                ProgramExecutor.Dispose();

                // Dispose HeadlessGui BEFORE Machine to stop the rendering timer
                // before the Renderer is disposed. This prevents a race condition
                // where the timer callback tries to render with a disposed Renderer.
                if (_gui is HeadlessGui headlessGui) {
                    headlessGui.Dispose();
                }

                _shutdownCoordinator.Shutdown();
                _loggerService.Dispose();
            }

            _disposed = true;
        }
    }
}
