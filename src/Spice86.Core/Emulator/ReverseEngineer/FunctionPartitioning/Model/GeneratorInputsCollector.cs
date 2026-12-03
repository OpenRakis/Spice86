namespace Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu;
using Spice86.Core.Emulator.InterruptHandlers.Common.Callback;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.LoadableFile;
using Spice86.Core.Emulator.Memory;

using System.Linq;

/// <summary>
/// Captures the <see cref="GeneratorInputs"/> of a machine when a snapshot is built: the one
/// place that reads the installed handlers, the interrupt vector table, the registered
/// callbacks, the loaded images and entry point, the recorded run facts, the changed
/// bytes, the address space and the registered I/O ports.
/// </summary>
internal sealed class GeneratorInputsCollector {
    private readonly InstalledInterruptHandlers _installedInterruptHandlers;
    private readonly InterruptVectorTable _interruptVectorTable;
    private readonly CallbackHandler _callbackHandler;
    private readonly LoadedImageRegistry _loadedImageRegistry;
    private readonly RecordedRunFacts _recordedRunFacts;
    private readonly ChangedMemoryMap _changedMemoryMap;
    private readonly IMemory _memory;
    private readonly IOPortDispatcher _ioPortDispatcher;
    private readonly ushort _programEntryPointSegment;
    private readonly bool _supportsProtectedMode;

    public GeneratorInputsCollector(InstalledInterruptHandlers installedInterruptHandlers,
        InterruptVectorTable interruptVectorTable, CallbackHandler callbackHandler,
        LoadedImageRegistry loadedImageRegistry, RecordedRunFacts recordedRunFacts,
        ChangedMemoryMap changedMemoryMap, IMemory memory, IOPortDispatcher ioPortDispatcher,
        ushort programEntryPointSegment, bool supportsProtectedMode) {
        _installedInterruptHandlers = installedInterruptHandlers;
        _interruptVectorTable = interruptVectorTable;
        _callbackHandler = callbackHandler;
        _loadedImageRegistry = loadedImageRegistry;
        _recordedRunFacts = recordedRunFacts;
        _changedMemoryMap = changedMemoryMap;
        _memory = memory;
        _ioPortDispatcher = ioPortDispatcher;
        _programEntryPointSegment = programEntryPointSegment;
        _supportsProtectedMode = supportsProtectedMode;
    }

    /// <summary>Reads every machine input a snapshot partitioning needs.</summary>
    public GeneratorInputs Capture(ExecutionContextManager executionContextManager) => new(
        HardwareInterruptSetup.Capture(_installedInterruptHandlers, _interruptVectorTable,
            _callbackHandler, _recordedRunFacts,
            executionContextManager.HardwareInterruptDeliveries),
        ProgramImages.Create(_programEntryPointSegment, _loadedImageRegistry.Images),
        _changedMemoryMap.Snapshot(),
        _memory.ReadRam(),
        _ioPortDispatcher.RegisteredHandlers.ToDictionary(
            pair => (ushort)pair.Key, pair => pair.Value.GetType()),
        _loadedImageRegistry.ProgramEntryPoint, _supportsProtectedMode);
}
