using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.OperatingSystem;


using Spice86.Core.Emulator.Boot;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.InterruptHandlers.Mscdex;
using Spice86.Core.Emulator.LoadableFile;
using Spice86.Core.Emulator.LoadableFile.Dos;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.ReaderWriter;
using Spice86.Core.Emulator.OperatingSystem.Batch;
using Spice86.Core.Emulator.OperatingSystem.Enums;
using Spice86.Core.Emulator.OperatingSystem.Structures;
using Spice86.Core.Emulator.ReverseEngineer;
using Spice86.Core.Emulator.ReverseEngineer.DataStructure.Array;
using Spice86.Shared.Emulator.Dos;
using Spice86.Shared.Emulator.Errors;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Interfaces;
using Spice86.Shared.Utils;

using System.Collections.Generic;
using System.IO;
using System.Text;

using Stack = CPU.Stack;

/// <summary>
/// Manages the lifecycle of DOS processes, including creation, execution, termination, and environment management, by
/// emulating the behavior of the DOS Program Segment Prefix (PSP) and related process structures.
/// </summary>
/// <remarks>The DosProcessManager provides high-level operations for loading and executing DOS programs (EXE and
/// COM), cloning and terminating processes, and managing process-specific resources such as file handles and
/// environment blocks. It emulates key DOS process management interrupts (such as INT 21h AH=4Bh, 26h, 55h) and ensures
/// correct parent-child relationships, memory allocation, and file handles cleanup.</remarks>
public class DosProcessManager : IDosBatchExecutionHost, ICurrentProcessNameProvider {
    private const byte FarCallOpcode = 0x9A;
    private const byte IntOpcode = 0xCD;
    private const byte Int21Number = 0x21;
    private const byte Int20TerminateNumber = 0x20;
    private const byte FakeTsrFarCallOpcode = 0xEA;
    private const ushort FakeTsrCpmServiceSegment = 0xDEAD;
    private const ushort FakeTsrCpmServiceOffset = 0xFFFF;
    private const ushort CommandTailOffset = 0x80;
    private const byte TerminateVectorNumber = 0x22;
    private const byte CtrlBreakVectorNumber = 0x23;
    private const byte CriticalErrorVectorNumber = 0x24;
    private const byte RetfOpcode = 0xCB;
    // A batch file that loops around a missing program would never give control back.
    private const int MaxConsecutiveBatchLoadFailures = 1000;
    private readonly DosMemoryManager _memoryManager;
    private readonly DosTables _dosTables;
    private readonly DosFileManager _fileManager;
    private readonly DosJobFileTable _jobFileTable;
    private readonly DosDriveManager _driveManager;
    private readonly IMemory _memory;
    private readonly State _state;
    private readonly ILogger _loggerService;
    private readonly DosBatchExecutionEngine _batchExecutionEngine;
    private readonly LoadedImageRegistry _loadedImageRegistry;
    private readonly RecordedRunFacts _recordedRunFacts;

    private readonly Stack<ResidentBlockInfo> _pendingResidentBlocks = new();
    private byte? _nextTerminationExitCode;

    // Parent DS/ES saved when an EXEC LoadAndExecute child is started, keyed by the EXEC child's
    // PSP segment, so the pair is consumed only when that exact child terminates. A caller-managed
    // child (AH=55h) has its own PSP and therefore never consumes another launch's pending pair.
    // Emulator-owned storage: the guest stack below the parent's frame is not safe, because
    // caller-managed child PSPs share the caller stack and can reuse those words.
    private readonly Dictionary<ushort, (ushort Ds, ushort Es)> _execOwnedParentSegments = new();

    /// <summary>
    /// The segment address where the root COMMAND.COM PSP is created.
    /// Follows FreeDOS convention: at 0x60, and with no PSP MCB.
    /// </summary>
    public const ushort CommandComSegment = 0x60;
    private const byte DefaultDosVersionMajor = 5;
    private const byte DefaultDosVersionMinor = 0;
    private const ushort FileTableOffset = 0x18;
    private const ushort Call5StubOffset = 0x50;
    private const ushort RootEnvironmentParagraphOffset = 0x8;
    private const int JobFileTableLength = DosFileManager.MaxOpenFilesPerProcess;
    private const byte StandardFileHandleCount = 5;
    private const byte UnusedFileHandle = 0xFF;
    private const int FcbSize = 16;
    private const int FcbFilenameLength = 11;
    private const int FcbMetadataStartIndex = 12;
    private const byte FcbFilenamePaddingByte = 0x20;
    private const byte FcbUnusedDriveMarker = 0xFF;
    private const ushort FirstFcbInvalidMask = 0x00FF;
    private const ushort SecondFcbInvalidMask = 0xFF00;
    private const ushort ComDefaultStackPointer = 0xFFFE;
    private const int ParagraphSizeBytes = 16;
    private const int ParagraphRoundingMask = ParagraphSizeBytes - 1;
    private const ushort NullSegment = 0x0000;
    private const ushort NullOffset = 0x0000;
    private const ushort SentinelSegment = 0xFFFF;
    private const ushort SentinelOffset = 0xFFFF;
    public const int MaximumEnvironmentScanLength = 32768;
    internal const int EnvironmentKeepFreeBytes = 0x83;
    private const string RootCommandPath = "C:\\COMMAND.COM";
    private const ushort ExecRegisterContractCxValue = 0x00FF;
    private const ushort ExecRegisterContractBpValue = 0x091E;
    private readonly InterruptVectorTable _interruptVectorTable;
    private readonly Stack _stack;
    private readonly DosSwappableDataArea _sda;
    private volatile string _currentProgramName = string.Empty;
    // In FreeDOS this is 18 (sizeof(iregs) = 9 GP registers pushed by PUSH$ALL).
    // Spice86's CfgCpu INT only pushes FLAGS+CS+IP (6 bytes) with no GP register frame,
    // so no subtraction is needed. A non-zero value corrupts the parent's saved SP,
    // causing IRET to pop garbage FLAGS (e.g. carry flag set → SUMMON.COM error path).
    private const int IregsFrameSize = 0;

    /// <summary>
    /// The master environment block that all DOS PSPs inherit.
    /// </summary>
    /// <remarks>
    /// Not stored in emulated memory, so no one can modify it.
    /// </remarks>
    private readonly EnvironmentVariables _environmentVariables;

    /// <summary>
    /// Builds the DOS process manager with the components required to create, clone, and tear down PSPs while managing file handles and environment blocks.
    /// </summary>
    /// <param name="memory">The emulated memory interface used to read and write PSP and environment data.</param>
    /// <param name="stack">The CPU stack, used to get the parent process CS and IP.</param>
    /// <param name="state">The CPU state that is adjusted during EXEC operations.</param>
    /// <param name="dosMemoryManager">Allocates and frees DOS memory control blocks for PSPs and environments.</param>
    /// <param name="dosFileManager">Resolves DOS paths and manages open file tables shared across processes.</param>
    /// <param name="dosDriveManager">Provides drive metadata and current drive context for path resolution.</param>
    /// <param name="driveStatusProvider">Supplies DOS drive-status snapshots shared with the batch command surface.</param>
    /// <param name="mscdex">The MSCDEX CD-ROM handler owned by the DOS kernel, used for IMGMOUNT batch commands.</param>
    /// <param name="mixer">The software audio mixer, used to stream CD audio when an image is mounted.</param>
    /// <param name="activityNotifier">Notifier that surfaces per-drive read/write activity to UI subscribers.</param>
    /// <param name="batchDisplayCommandHandler">Batch-specific display command handler used by screen-related builtins such as CLS.</param>
    /// <param name="loadedImageRegistry">Records every program image the load paths write.</param>
    /// <param name="recordedRunFacts">Records the entries terminates resume at through batch launches.</param>
    /// <param name="envVars">The initial host environment variables to seed the master environment block.</param>
    /// <param name="dosDateTime">The DOS date and time model the batch DATE and TIME commands share with INT 21h.</param>
    /// <param name="loggerService">Logger for emitting diagnostic information during process lifecycle changes.</param>
    public DosProcessManager(IMemory memory, Stack stack, State state,
        DosMemoryManager dosMemoryManager,
        DosTables dosTables,
        DosFileManager dosFileManager, DosDriveManager dosDriveManager,
        IDriveStatusProvider driveStatusProvider,
        Mscdex mscdex,
        ISoundChannelCreator channelCreator,
        IDriveActivityNotifier activityNotifier,
        IBatchDisplayCommandHandler batchDisplayCommandHandler,
        LoadedImageRegistry loadedImageRegistry,
        RecordedRunFacts recordedRunFacts,
        IDictionary<string, string> envVars, DosDateTime dosDateTime, ILogger loggerService) {
        _sda = new(memory, MemoryUtils.ToPhysicalAddress(DosSwappableDataArea.BaseSegment, 0));
        _memory = memory;
        _memoryManager = dosMemoryManager;
        _dosTables = dosTables;
        _stack = stack;
        _fileManager = dosFileManager;
        _jobFileTable = new DosJobFileTable(memory);
        _driveManager = dosDriveManager;
        _state = state;
        _loggerService = loggerService;
        _loadedImageRegistry = loadedImageRegistry;
        _recordedRunFacts = recordedRunFacts;
        _batchExecutionEngine = new DosBatchExecutionEngine(_fileManager,
            _driveManager,
            driveStatusProvider,
            mscdex,
            channelCreator,
            activityNotifier,
            batchDisplayCommandHandler,
            this,
            dosDateTime,
            _loggerService);
        _environmentVariables = new();
        _interruptVectorTable = new(memory);

        if (!envVars.ContainsKey("PATH")) {
            envVars.Add("PATH", $"{_driveManager.CurrentDrive.DosVolume}{DosDriveManager.DirectorySeparatorChar}");
        }

        if (!envVars.ContainsKey("COMSPEC")) {
            envVars.Add("COMSPEC", "Z:\\COMMAND.COM");
        }

        foreach (KeyValuePair<string, string> envVar in envVars) {
            _environmentVariables.Add(envVar.Key, envVar.Value);
        }
    }

    private DosProgramSegmentPrefix GetCurrentPsp() =>
        new(_memory, MemoryUtils.ToPhysicalAddress(_sda.CurrentProgramSegmentPrefix, 0));

    /// <inheritdoc />
    public string CurrentProgramName => _currentProgramName;

    private string GetProgramNameFromEnvironment(ushort pspSegment, ushort environmentSegment) {
        if (pspSegment == CommandComSegment) {
            return string.Empty;
        }
        string programPath = ReadEnvironmentProgramPath(environmentSegment);
        if (string.IsNullOrEmpty(programPath)) {
            return string.Empty;
        }
        return Path.GetFileName(programPath).ToUpperInvariant();
    }

    public void TrackResidentBlock(DosMemoryControlBlock block) {
        ushort mcbSegment = (ushort)(block.DataBlockSegment - 1);
        _pendingResidentBlocks.Push(new ResidentBlockInfo(mcbSegment));
    }

    /// <summary>
    /// Gets or sets the return code of the last terminated child process.
    /// </summary>
    /// <remarks>
    /// Stored in the SDA at offset 14h, where real DOS keeps it for INT 21h/4Dh.
    /// The low byte (AL) contains the exit code, and the high byte (AH) contains
    /// the termination type. See <see cref="DosTerminationType"/> for termination types.
    /// </remarks>
    public ushort LastChildReturnCode {
        get => _sda.ReturnCode;
        set => _sda.ReturnCode = value;
    }

    internal DosBatchExecutionEngine BatchExecutionEngine => _batchExecutionEngine;

    internal DosDriveManager DriveManager => _driveManager;

    internal void SetNextTerminationExitCode(byte exitCode) {
        _nextTerminationExitCode = exitCode;
    }

    internal string? GetEnvironmentVariable(string variableName) {
        if (string.IsNullOrWhiteSpace(variableName)) {
            return null;
        }

        List<KeyValuePair<string, string>> entries = ReadEnvironmentEntries(GetCurrentEnvironmentSegment());
        for (int i = 0; i < entries.Count; i++) {
            KeyValuePair<string, string> entry = entries[i];
            if (string.Equals(entry.Key, variableName, StringComparison.OrdinalIgnoreCase)) {
                return entry.Value;
            }
        }

        return null;
    }

    internal IReadOnlyList<KeyValuePair<string, string>> GetEnvironmentVariablesSnapshot() {
        List<KeyValuePair<string, string>> entries = ReadEnvironmentEntries(GetCurrentEnvironmentSegment());
        return entries;
    }

    internal bool TrySetEnvironmentVariable(string variableName, string value) {
        if (string.IsNullOrWhiteSpace(variableName)) {
            return false;
        }

        string normalizedName = variableName.Trim();
        if (normalizedName.Length == 0 || normalizedName.Contains('=')) {
            return false;
        }

        ushort environmentSegment = GetCurrentEnvironmentSegment();
        List<KeyValuePair<string, string>> entries = ReadEnvironmentEntries(environmentSegment);

        bool found = false;
        for (int i = entries.Count - 1; i >= 0; i--) {
            if (string.Equals(entries[i].Key, normalizedName, StringComparison.OrdinalIgnoreCase)) {
                entries.RemoveAt(i);
                found = true;
            }
        }

        if (value.Length > 0) {
            entries.Add(new KeyValuePair<string, string>(normalizedName, value));
        }

        string programPath = ReadEnvironmentProgramPath(environmentSegment);
        if (!TryWriteEnvironmentEntries(environmentSegment, entries, programPath)) {
            return false;
        }

        if (_sda.CurrentProgramSegmentPrefix == CommandComSegment) {
            if (value.Length == 0) {
                if (found) {
                    _environmentVariables.Remove(normalizedName);
                }
            } else {
                _environmentVariables[normalizedName] = value;
            }
        }

        return true;
    }

    string? IDosBatchExecutionHost.GetEnvironmentVariable(string variableName) {
        return GetEnvironmentVariable(variableName);
    }

    IReadOnlyList<KeyValuePair<string, string>> IDosBatchExecutionHost.GetEnvironmentVariablesSnapshot() {
        return GetEnvironmentVariablesSnapshot();
    }

    bool IDosBatchExecutionHost.TrySetEnvironmentVariable(string variableName, string value) {
        return TrySetEnvironmentVariable(variableName, value);
    }

    /// <summary>
    /// Creates the root COMMAND.COM PSP that acts as the parent for all programs.
    /// </summary>
    public DosProgramSegmentPrefix CreateRootCommandComPsp() {
        _sda.CurrentProgramSegmentPrefix = CommandComSegment;
        DosProgramSegmentPrefix rootPsp = GetCurrentPsp();

        rootPsp.Exit[0] = IntOpcode;
        rootPsp.Exit[1] = Int20TerminateNumber;
        // CurrentSize reflects only the PSP itself (16 paragraphs), not all of conventional memory.
        // Programs that read the parent (COMMAND.COM) PSP[0x02] to compute their TSR resident
        // size (DX for INT 21h/31h) must receive a realistic small value, not LastFreeSegment
        // (0x9FFF = 40959 decimal). Using 0x9FFF caused games like Maupiti Island to pass 0x9FFF
        // as DX, which made ModifyBlock fail after expanding the block to maximum, leaving
        // all conventional memory consumed and subsequent allocations impossible.
        rootPsp.CurrentSize = (ushort)(CommandComSegment + DosProgramSegmentPrefix.PspSizeInParagraphs);

        // Root PSP: parent points to itself
        rootPsp.ParentProgramSegmentPrefix = CommandComSegment;
        rootPsp.PreviousPspAddress = new SegmentedAddress(SentinelSegment, SentinelOffset);

        rootPsp.FarCall = FarCallOpcode;
        rootPsp.CpmServiceRequestAddress = new SegmentedAddress(CommandComSegment, Call5StubOffset);
        rootPsp.Service[0] = IntOpcode;
        rootPsp.Service[1] = Int21Number;
        rootPsp.Service[2] = RetfOpcode;

        // Initialize interrupt vectors from IVT so child PSPs inherit proper addresses
        SegmentedAddress int22 = _interruptVectorTable[TerminateVectorNumber];
        rootPsp.TerminateAddress = int22;

        SegmentedAddress int23 = _interruptVectorTable[CtrlBreakVectorNumber];
        rootPsp.BreakAddress = int23;

        SegmentedAddress int24 = _interruptVectorTable[CriticalErrorVectorNumber];
        rootPsp.CriticalErrorAddress = int24;

        rootPsp.MaximumOpenFiles = DosFileManager.MaxOpenFilesPerProcess;
        rootPsp.FileTableAddress = new SegmentedAddress(CommandComSegment, FileTableOffset);

        rootPsp.DosVersionMajor = DefaultDosVersionMajor;
        rootPsp.DosVersionMinor = DefaultDosVersionMinor;

        // Initialize standard file handles in the PSP file handle table
        // (see DosStandardHandle enum for handle assignments)
        for (byte i = 0; i < StandardFileHandleCount; i++) {
            rootPsp.Files[i] = i;
        }
        // Mark remaining handles as unused
        for (int i = StandardFileHandleCount; i < JobFileTableLength; i++) {
            rootPsp.Files[i] = UnusedFileHandle;
        }

        ResetFcb(rootPsp.FirstFileControlBlock);
        ResetFcb(rootPsp.SecondFileControlBlock);
        InitializeRootEnvironment(rootPsp, CreateEnvironmentBlock(RootCommandPath));

        _fileManager.SetDiskTransferAreaAddress(
            CommandComSegment, DosCommandTail.OffsetInPspSegment);

        //We 'executed' COMMAND.COM - setup CPU registers to reflect that, before launching the emulated program.
        SetupCpuRegistersForComFileExecution(CommandComSegment);
        return rootPsp;
    }


    /// <summary>
    /// Implements INT 21h AH=4Bh loading logic: resolves the DOS path, allocates memory, builds a PSP, loads EXE or COM images, updates CPU registers, and optionally executes or returns load metadata.
    /// </summary>
    /// <param name="programName">DOS path to the program to load.</param>
    /// <param name="paramBlock">The EXEC parameter block containing FCB pointers and initial register outputs.</param>
    /// <param name="commandTail">The command tail passed to the child process.</param>
    /// <param name="loadType">Whether to load-only or load-and-execute.</param>
    /// <param name="environmentSegment">Optional environment block to inherit; 0 clones the parent's environment.</param>
    /// <returns>EXEC result metadata indicating success, failure code, and entry register values.</returns>
    public DosExecResult LoadOrLoadAndExecute(string programName, DosExecParameterBlock paramBlock,
        string commandTail, DosExecLoadType loadType, ushort environmentSegment) {
        // Read CS:IP from the stack to get the address where the parent will resume.
        SegmentedAddress callerAddress = _stack.PeekInterruptFrameReturnAddress();
        return LoadOrLoadAndExecuteInternal(programName, paramBlock, commandTail, loadType, environmentSegment, callerAddress.Segment, callerAddress.Offset);
    }

    /// <summary>
    /// Loads the initial DOS program before emulation starts. Uses an explicit return address since there's no valid
    /// stack frame to read the caller's return address from.
    /// </summary>
    /// <param name="programName">DOS path to the program to load.</param>
    /// <param name="paramBlock">The EXEC parameter block containing FCB pointers and initial register outputs.</param>
    /// <param name="commandTail">The command tail passed to the child process.</param>
    /// <param name="environmentSegment">Optional environment block to inherit; 0 clones the parent's environment.</param>
    /// <param name="callerAddress">Address the child resumes at on termination (0:0 for the root batch context, whose pump takes over).</param>
    /// <returns>EXEC result metadata indicating success, failure code, and entry register values.</returns>
    internal DosExecResult LoadInitialProgram(string programName, DosExecParameterBlock paramBlock,
        string commandTail, ushort environmentSegment, SegmentedAddress callerAddress) {
        return LoadOrLoadAndExecuteInternal(programName, paramBlock, commandTail,
            DosExecLoadType.LoadAndExecute, environmentSegment, callerAddress.Segment, callerAddress.Offset);
    }

    /// <summary>
    /// Loads an in-memory COM program (raw x86 bytes) as a child process without reading from the filesystem.
    /// Used by the batch engine for built-in commands (CHOICE, PAUSE) that need to run inside the emulation loop.
    /// </summary>
    /// <param name="comBytes">Raw COM program bytes to load at PSP+100h.</param>
    /// <returns>EXEC result metadata indicating success or failure.</returns>
    internal DosExecResult LoadInitialProgramFromBytes(byte[] comBytes, SegmentedAddress callerAddress) {
        DosExecParameterBlock paramBlock = new(new ByteArrayReaderWriter(new byte[DosExecParameterBlock.Size]), 0);
        return HandleComFileLoading(paramBlock, string.Empty, DosExecLoadType.LoadAndExecute,
            0, callerAddress.Offset, callerAddress.Segment, _sda.CurrentProgramSegmentPrefix,
            "BATCH$$$.COM", LoadedImageKind.InternalBatchProgram,
            comBytes, null, _state.SS, (ushort)(_state.SP - IregsFrameSize));
    }

    internal DosExecResult LoadInitialBootProgram(char driveLetter) {
        char normalizedDriveLetter = char.ToUpperInvariant(driveLetter);
        if (!_driveManager.TryGetFloppyDrive(normalizedDriveLetter, out FloppyDiskDrive? floppyDrive)) {
            return DosExecResult.Fail(DosErrorCode.InvalidDrive);
        }

        byte[]? imageData = floppyDrive.GetCurrentImageData();
        if (imageData == null) {
            return DosExecResult.Fail(DosErrorCode.FileNotFound);
        }

        byte driveNumber = normalizedDriveLetter == 'B' ? (byte)1 : (byte)0;
        PCBootLoader bootLoader = new(_memory, _state, _loadedImageRegistry, _loggerService);
        if (!bootLoader.TryBootFromFloppyImage(imageData, driveNumber, floppyDrive.ImagePath)) {
            return DosExecResult.Fail(DosErrorCode.FormatInvalid);
        }

        _currentProgramName = floppyDrive.ImagePath;
        return DosExecResult.SuccessExecute(_state.CS, _state.IP, _state.SS, _state.SP);
    }

    private DosExecResult LoadOrLoadAndExecuteInternal(string programName, DosExecParameterBlock paramBlock,
        string commandTail, DosExecLoadType loadType, ushort environmentSegment, ushort callerCS, ushort callerIP) {

        ushort parentPspSegment = _sda.CurrentProgramSegmentPrefix;
        if (_loggerService.IsEnabled(LogLevel.Information)) {
            _loggerService.LogInformation("EXEC: Current PSP={CurrentPsp:X4}, will become parent",
                parentPspSegment);
        }

        byte[] fileBytes;
        string programPath;
        if (!TryReadProgramFile(programName, out fileBytes, out programPath)) {
            return DosExecResult.Fail(DosErrorCode.FileNotFound);
        }

        ushort parentSS = _state.SS;
        ushort parentSP = _state.SP;
        // FreeDOS stores (SP - sizeof(iregs)) in the parent PSP's stack field.
        // In Spice86, IregsFrameSize is 0 because CfgCpu has no GP register frame.
        ushort parentReservedSP = (ushort)(parentSP - IregsFrameSize);

        // Allocate environment block FIRST before allocating program memory, as we might decide to take ALL the remaining free memory
        DosMemoryControlBlock? envBlock = null;
        if (!TryAllocateEnvironmentBlock(parentPspSegment, environmentSegment, programPath, out envBlock)) {
            return DosExecResult.Fail(DosErrorCode.InsufficientMemory);
        }

        if (fileBytes.Length >= DosExeFile.MinExeSize) {
            DosExeFile exeFile = new DosExeFile(new ByteArrayReaderWriter(fileBytes));
            if (exeFile.IsValid) {
                return HandleExeFileLoading(paramBlock, commandTail, loadType,
                    environmentSegment, callerIP, callerCS, parentPspSegment, programPath,
                    envBlock, exeFile, parentSS, parentReservedSP);
            }
        }

        return HandleComFileLoading(paramBlock, commandTail, loadType,
            environmentSegment, callerIP, callerCS, parentPspSegment,
            programPath, LoadedImageKind.DosProgram, fileBytes, envBlock, parentSS, parentReservedSP);
    }

    /// <summary>
    /// Reads the program image through the DOS VM, so folder, image and memory drives all resolve the same way.
    /// </summary>
    /// <param name="programName">DOS path of the program to read.</param>
    /// <param name="fileBytes">The program bytes on success.</param>
    /// <param name="programPath">The fully qualified DOS path of the program on success.</param>
    /// <returns><see langword="true"/> when the program was opened on a DOS drive.</returns>
    private bool TryReadProgramFile(string programName, out byte[] fileBytes, out string programPath) {
        fileBytes = [];
        programPath = programName;
        if (!_driveManager.TryOpenRead(programName, out string? fullDosPath, out Stream? fileStream)
            || fileStream is null) {
            return false;
        }
        programPath = fullDosPath ?? programName;
        using (Stream stream = fileStream) {
            using MemoryStream buffer = new();
            stream.CopyTo(buffer);
            fileBytes = buffer.ToArray();
        }
        return true;
    }

    private bool CanOpenProgramFile(string programName) {
        if (!_driveManager.TryOpenRead(programName, out _, out Stream? fileStream) || fileStream is null) {
            return false;
        }
        fileStream.Dispose();
        return true;
    }

    private DosExecResult HandleExeFileLoading(DosExecParameterBlock paramBlock,
        string commandTail, DosExecLoadType loadType, ushort environmentSegment,
        ushort callerIP, ushort callerCS, ushort parentPspSegment, string hostPath,
        DosMemoryControlBlock? envBlock, DosExeFile exeFile,
        ushort parentSS, ushort parentReservedSP) {
        DosMemoryControlBlock? block = _memoryManager.ReserveSpaceForExe(exeFile);
        if (block is null) {
            // Free the environment block we just allocated; coalescing restores the arena capacity
            if (envBlock is not null) {
                _memoryManager.FreeEnvironmentBlock(envBlock.DataBlockSegment, parentPspSegment);
            }
            return DosExecResult.Fail(DosErrorCode.InsufficientMemory);
        }

        SetMemoryBlockOwnership(hostPath, envBlock, block);
        ushort finalEnvironmentSegment = envBlock?.DataBlockSegment ?? environmentSegment;
        InitializePsp(block.DataBlockSegment,
            block.Size, hostPath, commandTail,
            finalEnvironmentSegment, parentPspSegment,
            callerCS, callerIP);
        DosProgramSegmentPrefix exePsp = new(_memory, MemoryUtils.ToPhysicalAddress(block.DataBlockSegment, 0));
        // FreeDOS: parent PSP's ps_stack field stores the parent's current iregs frame (only for LoadAndExecute).
        if (loadType == DosExecLoadType.LoadAndExecute) {
            SaveParentStack(parentPspSegment, block.DataBlockSegment, parentSS, parentReservedSP);
        }
        CopyFcbFromPointer(paramBlock.FirstFcbPointer, exePsp.FirstFileControlBlock);
        CopyFcbFromPointer(paramBlock.SecondFcbPointer, exePsp.SecondFileControlBlock);
        LoadExeFile(exeFile, block.DataBlockSegment, block, loadType == DosExecLoadType.LoadAndExecute);

        ushort loadImageSegment = (ushort)(block.DataBlockSegment + DosProgramSegmentPrefix.PspSizeInParagraphs);
        if (exeFile.MinAlloc == 0 && exeFile.MaxAlloc == 0) {
            ushort imageDistanceInParagraphs = (ushort)(block.Size - exeFile.ProgramSizeInParagraphsPerHeader);
            loadImageSegment = (ushort)(block.DataBlockSegment + imageDistanceInParagraphs);
        }
        SetupAxAndBxWithFcbValuesForExecute(loadType, exePsp);

        RestoreParentPspForLoadOnly(loadType, parentPspSegment);

        DosExecResult exeResult;
        if (loadType == DosExecLoadType.LoadOnly) {
            exeResult = DosExecResult.SuccessLoadOnly((ushort)(exeFile.InitCS + loadImageSegment), exeFile.InitIP,
            (ushort)(exeFile.InitSS + loadImageSegment), exeFile.InitSP);
        } else {
            exeResult = DosExecResult.SuccessExecute((ushort)(exeFile.InitCS + loadImageSegment), exeFile.InitIP,
            (ushort)(exeFile.InitSS + loadImageSegment), exeFile.InitSP);
        }

        // For AL=01 (Load Only), DOS fills the EPB with initial CS:IP and SS:SP.
        FillEPBForLoadOnlyMode(paramBlock, loadType, exeResult);

        _loadedImageRegistry.Register(new LoadedImage(LoadedImageKind.DosProgram, hostPath,
            block.DataBlockSegment,
            MemoryUtils.ToPhysicalAddress(loadImageSegment, 0), exeFile.ProgramSize,
            (ushort)(exeFile.InitSS + loadImageSegment)));

        return exeResult;
    }

    private DosExecResult HandleComFileLoading(DosExecParameterBlock paramBlock,
        string commandTail, DosExecLoadType loadType, ushort environmentSegment,
        ushort callerIP, ushort callerCS, ushort parentPspSegment, string hostPath,
        LoadedImageKind imageKind,
        byte[] fileBytes, DosMemoryControlBlock? envBlock, ushort parentSS, ushort parentReservedSP) {
        ushort paragraphsNeeded = CalculateParagraphsNeeded(DosProgramSegmentPrefix.PspSize + fileBytes.Length);

        // MS-DOS and FreeDOS: COM files are ALWAYS loaded in the largest available area
        DosMemoryControlBlock largestFree = _memoryManager.FindLargestFree();
        DosMemoryControlBlock? comBlock = largestFree.Size >= paragraphsNeeded
            ? _memoryManager.AllocateMemoryBlock(largestFree.Size)
            : null;

        if (comBlock is null) {
            //Free the environment block we just allocated; coalescing restores the arena capacity
            if (envBlock is not null) {
                _memoryManager.FreeEnvironmentBlock(envBlock.DataBlockSegment, parentPspSegment);
            }
            return DosExecResult.Fail(DosErrorCode.InsufficientMemory);
        }

        SetMemoryBlockOwnership(hostPath, envBlock, comBlock);
        ushort comFinalEnvironmentSegment = envBlock?.DataBlockSegment ?? environmentSegment;
        InitializePsp(comBlock.DataBlockSegment,
            comBlock.Size, hostPath, commandTail,
            comFinalEnvironmentSegment, parentPspSegment,
            callerCS, callerIP);
        DosProgramSegmentPrefix comPsp = new(_memory, MemoryUtils.ToPhysicalAddress(comBlock.DataBlockSegment, 0));
        // FreeDOS: parent PSP's ps_stack field stores the parent's current iregs frame (only for LoadAndExecute).
        if (loadType == DosExecLoadType.LoadAndExecute) {
            SaveParentStack(parentPspSegment, comBlock.DataBlockSegment, parentSS, parentReservedSP);
        }
        CopyFcbFromPointer(paramBlock.FirstFcbPointer, comPsp.FirstFileControlBlock);
        CopyFcbFromPointer(paramBlock.SecondFcbPointer, comPsp.SecondFileControlBlock);

        LoadComFile(fileBytes, comBlock.DataBlockSegment, loadType == DosExecLoadType.LoadAndExecute);

        DosExecResult comResult = loadType == DosExecLoadType.LoadOnly
            ? DosExecResult.SuccessLoadOnly(comBlock.DataBlockSegment, DosProgramSegmentPrefix.PspSize,
                comBlock.DataBlockSegment, ComDefaultStackPointer)
            : DosExecResult.SuccessExecute(comBlock.DataBlockSegment, DosProgramSegmentPrefix.PspSize,
                comBlock.DataBlockSegment, ComDefaultStackPointer);

        RestoreParentPspForLoadOnly(loadType, parentPspSegment);
        FillEPBForLoadOnlyMode(paramBlock, loadType, comResult);
        SetupAxAndBxWithFcbValuesForExecute(loadType, comPsp);

        _loadedImageRegistry.Register(new LoadedImage(imageKind, hostPath,
            comBlock.DataBlockSegment,
            MemoryUtils.ToPhysicalAddress(comBlock.DataBlockSegment, DosProgramSegmentPrefix.PspSize),
            (uint)fileBytes.Length, comBlock.DataBlockSegment));

        return comResult;
    }

    private bool TryAllocateEnvironmentBlock(ushort parentPspSegment, ushort environmentSegment, string hostPath, out DosMemoryControlBlock? envBlock) {
        DosProgramSegmentPrefix parentPsp = new(_memory, MemoryUtils.ToPhysicalAddress(parentPspSegment, 0));
        ushort sourceEnvironmentSegment = environmentSegment != 0 ? environmentSegment : parentPsp.EnvironmentTableSegment;

        byte[] environmentBlock;
        if (sourceEnvironmentSegment != 0) {
            byte[]? copiedEnvironment = CreateEnvironmentBlockFromParent(sourceEnvironmentSegment, hostPath);
            if (copiedEnvironment is null && environmentSegment == 0) {
                // The parent's own environment keeps the historical fallback to default variables.
                copiedEnvironment = CreateEnvironmentBlock(hostPath);
            }

            if (copiedEnvironment is null) {
                // An explicit environment that cannot be copied fails the EXEC instead of being replaced by defaults.
                envBlock = null;
                return false;
            }

            environmentBlock = copiedEnvironment;
        } else {
            environmentBlock = CreateEnvironmentBlock(hostPath);
        }

        int bytesToAllocate = environmentBlock.Length + EnvironmentKeepFreeBytes;
        ushort envParagraphsNeeded = CalculateParagraphsNeeded(bytesToAllocate);

        envBlock = _memoryManager.AllocateMemoryBlock(envParagraphsNeeded);
        if (envBlock == null) {
            return false;
        }

        _memory.LoadData(MemoryUtils.ToPhysicalAddress(envBlock.DataBlockSegment, 0), environmentBlock);
        envBlock.Owner = BuildMcbOwnerName(hostPath);
        return true;
    }

    private static void SetMemoryBlockOwnership(string hostPath, DosMemoryControlBlock? envBlock, DosMemoryControlBlock block) {
        // Mark the MCB with the owning PSP segment, matching DOS 4+ behavior.
        block.PspSegment = block.DataBlockSegment;
        block.Owner = BuildMcbOwnerName(hostPath);

        // Set environment block ownership to the child PSP
        envBlock?.PspSegment = block.DataBlockSegment;
    }

    private void SetupAxAndBxWithFcbValuesForExecute(DosExecLoadType loadType, DosProgramSegmentPrefix psp) {
        ushort fcbCode = ComputeFcbCode(psp);
        if (loadType == DosExecLoadType.LoadAndExecute) {
            _state.AX = fcbCode;
            _state.BX = fcbCode;
        }
    }

    private void RestoreParentPspForLoadOnly(DosExecLoadType loadType, ushort parentPspSegment) {
        if (loadType == DosExecLoadType.LoadOnly) {
            // LoadOnly: restore parent PSP as current
            _sda.CurrentProgramSegmentPrefix = parentPspSegment;
            DosProgramSegmentPrefix parentPsp = GetCurrentPsp();
            _currentProgramName = GetProgramNameFromEnvironment(parentPspSegment, parentPsp.EnvironmentTableSegment);
        }
    }

    private void SaveParentStack(ushort parentPspSegment, ushort childPspSegment, ushort parentSS, ushort parentReservedSP) {
        if (parentPspSegment != CommandComSegment) {
            _execOwnedParentSegments[childPspSegment] = (_state.DS, _state.ES);
        }
        DosProgramSegmentPrefix parentPsp = new(_memory, MemoryUtils.ToPhysicalAddress(parentPspSegment, 0));
        parentPsp.StackPointer = new SegmentedAddress(parentSS, parentReservedSP);
    }

    private static void FillEPBForLoadOnlyMode(DosExecParameterBlock paramBlock, DosExecLoadType loadType, DosExecResult execResult) {
        if (loadType == DosExecLoadType.LoadOnly) {
            paramBlock.InitialCS = execResult.InitialCS;
            paramBlock.InitialIP = execResult.InitialIP;
            paramBlock.InitialSS = execResult.InitialSS;
            paramBlock.InitialSP = execResult.InitialSP;
        }
    }

    /// <summary>
    /// Loads an EXE overlay at a specified segment and applies relocation using the provided factor without altering the current PSP or CPU entry state.
    /// </summary>
    /// <param name="programName">DOS path of the overlay module.</param>
    /// <param name="loadSegment">Segment where the overlay image should be written.</param>
    /// <param name="relocationFactor">Relocation adjustment applied to each relocation entry.</param>
    /// <returns>A result indicating success or the DOS error encountered.</returns>
    public DosExecResult LoadOverlay(string programName, ushort loadSegment, ushort relocationFactor) {
        if (!TryReadProgramFile(programName, out byte[] fileBytes, out string programPath)) {
            return DosExecResult.Fail(DosErrorCode.FileNotFound);
        }

        if (fileBytes.Length < DosExeFile.MinExeSize) {
            return DosExecResult.Fail(DosErrorCode.FormatInvalid);
        }

        DosExeFile exeFile = new DosExeFile(new ByteArrayReaderWriter(fileBytes));
        if (!exeFile.IsValid) {
            return DosExecResult.Fail(DosErrorCode.FormatInvalid);
        }

        // For overlays, load at loadSegment but relocate using relocationFactor
        // This matches FreeDOS behavior
        LoadExeFileInMemoryAndApplyRelocations(exeFile, loadSegment, relocationFactor);

        _loadedImageRegistry.Register(new LoadedImage(LoadedImageKind.DosOverlay, programPath,
            loadSegment, MemoryUtils.ToPhysicalAddress(loadSegment, 0), exeFile.ProgramSize));

        // For overlays, DOS doesn't return anything in the parameter block
        // Just return success with AX=0 and DX=0
        return DosExecResult.SuccessLoadOverlay();
    }

    /// <summary>
    /// Terminates the current DOS process, records the return code for the parent, restores interrupt vectors, and optionally frees memory depending on the termination type.
    /// </summary>
    /// <param name="exitCode">The DOS exit code to report to the parent in AL.</param>
    /// <param name="terminationType">The termination category stored in AH (normal, error, TSR).</param>
    public void TerminateProcess(byte exitCode, DosTerminationType terminationType) {
        // Store the return code for parent to retrieve via INT 21h AH=4Dh
        // Format: AH = termination type, AL = exit code
        byte returnedExitCode = exitCode;
        if (_nextTerminationExitCode is byte nextTerminationExitCode) {
            returnedExitCode = nextTerminationExitCode;
            _nextTerminationExitCode = null;
        }
        LastChildReturnCode = (ushort)(((ushort)terminationType << 8) | returnedExitCode);

        ushort currentPspSegment = _sda.CurrentProgramSegmentPrefix;
        DosProgramSegmentPrefix currentPsp = GetCurrentPsp();
        ushort parentPspSegment = currentPsp.ParentProgramSegmentPrefix;
        DosMemoryControlBlock? residentBlock = null;
        ushort? residentNextSegment = null;

        if (_pendingResidentBlocks.Count > 0) {
            ResidentBlockInfo residentBlockInfo = _pendingResidentBlocks.Pop();
            residentBlock = new DosMemoryControlBlock(_memory, MemoryUtils.ToPhysicalAddress(residentBlockInfo.McbSegment, 0));
        }

        // Check if parent is the root COMMAND.COM PSP - if so, we shouldn't try to return to it
        // because it has no valid stack or execution context. Instead, we halt like a normal program exit.
        bool parentIsRootCommandCom = parentPspSegment == CommandComSegment;

        // Close non-standard handles only when the process fully terminates; TSR keeps them resident
        if (terminationType != DosTerminationType.TSR) {
            CloseProcessFileHandles(currentPspSegment);
        }

        // TSR keeps program resident; others free memory.
        if (terminationType != DosTerminationType.TSR) {
            _memoryManager.FreeProcessMemory(currentPspSegment);
            _dosTables.ReleaseJobFileTable(currentPspSegment);
        } else {
            _memoryManager.FreeEnvironmentBlock(currentPsp.EnvironmentTableSegment, currentPspSegment);
            if (residentBlock is not null) {
                residentBlock.PspSegment = currentPspSegment;
                residentNextSegment = (ushort)(residentBlock.DataBlockSegment + residentBlock.Size);
                currentPsp.CurrentSize = residentNextSegment.Value;
            }
        }

        // Get interrupt vectors from current PSP before PopCurrentPspSegment call
        SegmentedAddress terminateAddr = currentPsp.TerminateAddress;
        SegmentedAddress breakAddr = currentPsp.BreakAddress;
        SegmentedAddress criticalErrorAddr = currentPsp.CriticalErrorAddress;
        // Restore interrupt vectors from those values
        RestoreInterruptVector(TerminateVectorNumber, terminateAddr);
        RestoreInterruptVector(CtrlBreakVectorNumber, breakAddr);
        RestoreInterruptVector(CriticalErrorVectorNumber, criticalErrorAddr);

        // Set current PSP to the parent
        _sda.CurrentProgramSegmentPrefix = parentPspSegment;

        DosProgramSegmentPrefix parentPsp = GetCurrentPsp();
        _currentProgramName = GetProgramNameFromEnvironment(parentPspSegment, parentPsp.EnvironmentTableSegment);

        if (residentNextSegment.HasValue) {
            parentPsp.CurrentSize = residentNextSegment.Value;
        }

        // FreeDOS return_user: restore SS:SP from parent's ps_stack, patch with child's ps_isv22.
        SegmentedAddress parentStackPtr = parentPsp.StackPointer;
        _state.SS = parentStackPtr.Segment;
        _state.SP = parentStackPtr.Offset;
        if (_execOwnedParentSegments.Remove(currentPspSegment, out (ushort Ds, ushort Es) parentSegments)) {
            _state.DS = parentSegments.Ds;
            _state.ES = parentSegments.Es;
        } else {
            _state.DS = parentPspSegment;
            _state.ES = parentPspSegment;
        }
        // Patch the iregs frame with child's TerminateAddress (INT 22h vector).
        _stack.Poke16(0, terminateAddr.Offset);
        _stack.Poke16(2, terminateAddr.Segment);

        if (_loggerService.IsEnabled(LogLevel.Information)) {
            _loggerService.LogInformation("TERMINATE: restored parent context SS:SP={0:X4}:{1:X4}, return CS:IP={2}",
                _state.SS, _state.SP, _stack.PeekInterruptFrameReturnAddress());
        }

        if (parentIsRootCommandCom) {
            _batchExecutionEngine.RestoreStandardHandlesAfterLaunch();

            if (!ResumeBatchExecutionFromRoot()) {
                // Halt emulation; COMMAND.COM has no execution context.
                _state.AX = (ushort)(LastChildReturnCode & 0x00FF);
                _state.IsRunning = false;
            } else {
                _recordedRunFacts.RecordTerminateResume(_state.IpSegmentedAddress);
            }
        }
    }

    private bool ResumeBatchExecutionFromRoot() {
        bool hasLaunchRequest = _batchExecutionEngine.TryContinue(LastChildReturnCode, out LaunchRequest launchRequest);
        if (TryLoadNextBatchProgram(hasLaunchRequest, ref launchRequest, out string? firstFailure, out int failureCount)) {
            return true;
        }
        if (failureCount == MaxConsecutiveBatchLoadFailures) {
            throw new UnrecoverableException(
                $"The batch file was stopped after {failureCount} programs in a row could not be loaded. The first failure: {firstFailure}");
        }
        return false;
    }

    /// <summary>
    /// Loads the first program of the generated AUTOEXEC.BAT that DOS can load.
    /// </summary>
    /// <param name="launchRequest">The launch request of the loaded program.</param>
    /// <param name="firstFailure">Why the first program that failed to load did so, or <c>null</c> when none failed.</param>
    /// <returns><c>false</c> when no program was loaded.</returns>
    internal bool TryLoadStartupProgram(out LaunchRequest launchRequest, out string? firstFailure) {
        bool hasLaunchRequest = _batchExecutionEngine.TryStart(out launchRequest);
        return TryLoadNextBatchProgram(hasLaunchRequest, ref launchRequest, out firstFailure, out _);
    }

    /// <summary>
    /// Goes on with the next batch line when a program cannot be loaded, as COMMAND.COM does.
    /// Drops the rest of the batch file after <see cref="MaxConsecutiveBatchLoadFailures"/> failures.
    /// </summary>
    private bool TryLoadNextBatchProgram(bool hasLaunchRequest, ref LaunchRequest launchRequest,
        out string? firstFailure, out int failureCount) {
        firstFailure = null;
        failureCount = 0;
        while (hasLaunchRequest) {
            string? failure = LoadBatchProgramFromRoot(launchRequest);
            if (failure is null) {
                return true;
            }

            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning("BATCH: {Failure}", failure);
            }
            firstFailure ??= failure;
            failureCount++;
            if (failureCount == MaxConsecutiveBatchLoadFailures) {
                _batchExecutionEngine.HandleExit();
                return false;
            }
            hasLaunchRequest = _batchExecutionEngine.TryContinue(LastChildReturnCode, out launchRequest);
        }

        return false;
    }

    /// <returns>Why the program could not be loaded, or <c>null</c> when it was loaded.</returns>
    private string? LoadBatchProgramFromRoot(LaunchRequest launchRequest) {
        // COMMAND.COM searches for the program first, so a missing program does not overwrite its output file.
        if (launchRequest is ProgramLaunchRequest program && !CanOpenProgramFile(program.ProgramName)) {
            return FailBatchLoad(launchRequest, DosErrorCode.FileNotFound);
        }

        if (!_batchExecutionEngine.ApplyRedirectionForLaunch(launchRequest)) {
            SetBatchLoadErrorCode(DosErrorCode.PathNotFound);
            return $"a redirection of {DescribeLaunch(launchRequest)} could not be applied";
        }

        DosExecResult result = LoadBatchLaunchRequest(launchRequest);
        if (result.Success) {
            return null;
        }

        _batchExecutionEngine.RestoreStandardHandlesAfterLaunch();
        return FailBatchLoad(launchRequest, result.ErrorCode);
    }

    private string FailBatchLoad(LaunchRequest launchRequest, DosErrorCode errorCode) {
        SetBatchLoadErrorCode(errorCode);
        return $"loading {DescribeLaunch(launchRequest)} failed with DOS error {errorCode}";
    }

    private void SetBatchLoadErrorCode(DosErrorCode errorCode) {
        LastChildReturnCode = (ushort)(((ushort)DosTerminationType.CriticalError << 8) | (byte)errorCode);
    }

    private static string DescribeLaunch(LaunchRequest launchRequest) {
        return launchRequest switch {
            ProgramLaunchRequest program => $"{program.ProgramName} {program.CommandTail}".TrimEnd(),
            BootLaunchRequest boot => $"the boot sector of drive {boot.DriveLetter}",
            _ => "an internal program"
        };
    }

    /// <summary>
    /// Loads the program described by a launch request produced by the batch engine.
    /// </summary>
    /// <remarks>
    /// Call only from the root batch pump or a managed shell callback. Managed shell callbacks have no active
    /// interrupt frame, so this method reserves the return frame that a child termination consumes.
    /// </remarks>
    /// <param name="launchRequest">The launch request to load.</param>
    /// <returns>EXEC result metadata indicating success, failure code, and entry register values.</returns>
    internal DosExecResult LoadBatchLaunchRequest(LaunchRequest launchRequest) {
        bool managedShellCaller = _sda.CurrentProgramSegmentPrefix != CommandComSegment;
        SegmentedAddress callerAddress = managedShellCaller
            ? new SegmentedAddress(_sda.CurrentProgramSegmentPrefix, InternalPrograms.StubReturnOffset)
            : SegmentedAddress.ZERO;
        ushort parentSP = _state.SP;
        if (managedShellCaller && launchRequest is not BootLaunchRequest) {
            // Managed shell callbacks have no INT frame for the child's terminating IRET to consume.
            _stack.PushInterruptFrame(callerAddress);
        }

        DosExecResult result = LoadBatchLaunchRequestInternal(launchRequest, callerAddress);
        if (!result.Success) {
            _state.SP = parentSP;
        }
        return result;
    }

    private DosExecResult LoadBatchLaunchRequestInternal(LaunchRequest launchRequest, SegmentedAddress callerAddress) {
        if (launchRequest is BootLaunchRequest bootLaunchRequest) {
            return LoadInitialBootProgram(bootLaunchRequest.DriveLetter);
        }

        if (launchRequest is InternalProgramLaunchRequest internalProgramLaunchRequest) {
            return LoadInitialProgramFromBytes(internalProgramLaunchRequest.ComProgramBytes, callerAddress);
        }

        if (launchRequest is ProgramLaunchRequest programLaunchRequest) {
            DosExecParameterBlock paramBlock = new(new ByteArrayReaderWriter(new byte[DosExecParameterBlock.Size]), 0);
            return LoadInitialProgram(programLaunchRequest.ProgramName, paramBlock,
                programLaunchRequest.CommandTail, paramBlock.EnvironmentSegment, callerAddress);
        }

        return DosExecResult.Fail(DosErrorCode.FormatInvalid);
    }

    /// <summary>
    /// Gets the command tail carried in the current PSP.
    /// </summary>
    public string CurrentCommandTail => GetCurrentPsp().DosCommandTail.Command;

    /// <summary>
    /// Implements INT 21h, AH=26h by cloning the current PSP to a new segment and patching the parent pointer, DOS version fields, and INT 22h/23h/24h vectors so the child inherits the caller’s termination context.
    /// </summary>
    /// <param name="newPspSegment">The segment address where the new PSP will be created.</param>
    public void CreateNewPsp(ushort newPspSegment) {
        ushort currentPspSegment = _sda.CurrentProgramSegmentPrefix;

        uint currentPspAddress = MemoryUtils.ToPhysicalAddress(currentPspSegment, 0);
        uint newPspAddress = MemoryUtils.ToPhysicalAddress(newPspSegment, 0);

        byte[] pspData = _memory.ReadRam(DosProgramSegmentPrefix.MaxLength, currentPspAddress);
        _memory.LoadData(newPspAddress, pspData);

        DosProgramSegmentPrefix currentPsp = GetCurrentPsp();
        DosProgramSegmentPrefix newPsp = new(_memory, newPspAddress);

        newPsp.Exit[0] = IntOpcode;
        newPsp.Exit[1] = Int20TerminateNumber;

        newPsp.ParentProgramSegmentPrefix = currentPspSegment;
        newPsp.EnvironmentTableSegment = currentPsp.EnvironmentTableSegment;

        newPsp.TerminateAddress = _interruptVectorTable[TerminateVectorNumber];
        newPsp.BreakAddress = _interruptVectorTable[CtrlBreakVectorNumber];
        newPsp.CriticalErrorAddress = _interruptVectorTable[CriticalErrorVectorNumber];

        newPsp.DosVersionMajor = DefaultDosVersionMajor;
        newPsp.DosVersionMinor = DefaultDosVersionMinor;
    }

    /// <summary>
    /// Implements INT 21h, AH=55h by cloning the current PSP to the target segment, wiring parent links, refreshing INT 22h/23h/24h vectors, rebuilding the file table, and clearing FCBs and command tail to FreeDOS defaults.
    /// </summary>
    public void CreateChildPsp(ushort childSegment, ushort sizeInParagraphs) {
        ushort parentPspSegment = _sda.CurrentProgramSegmentPrefix;
        uint childPspAddress = MemoryUtils.ToPhysicalAddress(childSegment, 0);
        uint parentPspAddress = MemoryUtils.ToPhysicalAddress(parentPspSegment, 0);

        DosProgramSegmentPrefix parentPsp = new(_memory, parentPspAddress);

        // FreeDOS child_psp starts from a memcpy of the current PSP, then patches fields.
        CloneCurrentPspTo(childSegment);
        DosProgramSegmentPrefix childPsp = new(_memory, childPspAddress);

        // Update vectors like FreeDOS new_psp.
        SaveInterruptVectors(childPsp);

        // Parent/previous links.
        childPsp.ParentProgramSegmentPrefix = parentPspSegment;
        childPsp.PreviousPspAddress = new SegmentedAddress(parentPspSegment, 0);

        // Size/next segment (ps_size in FreeDOS).
        childPsp.CurrentSize = sizeInParagraphs;

        // File table layout and cloning (start unused then clone handles).
        childPsp.MaximumOpenFiles = DosFileManager.MaxOpenFilesPerProcess;
        childPsp.FileTableAddress = new SegmentedAddress(childSegment, FileTableOffset);
        InheritFileTable(parentPspSegment, childPsp);

        // FCBs cleared (FreeDOS resets to drive 0, space-filled names).
        ResetFcb(childPsp.FirstFileControlBlock);
        ResetFcb(childPsp.SecondFileControlBlock);

        // Command tail cleared (ctCount=0, CR sentinel set via Command setter).
        childPsp.DosCommandTail.Command = string.Empty;

        // Environment/stack mirror parent.
        childPsp.EnvironmentTableSegment = parentPsp.EnvironmentTableSegment;
        childPsp.StackPointer = parentPsp.StackPointer;

        // Keep INT 21h entry and CP/M far call consistent with FreeDOS child_psp.
        childPsp.FarCall = FarCallOpcode;
        childPsp.CpmServiceRequestAddress = new SegmentedAddress(childSegment, Call5StubOffset);
        childPsp.Service[0] = IntOpcode;
        childPsp.Service[1] = Int21Number;
        childPsp.Service[2] = RetfOpcode;
    }

    /// <summary>
    /// Creates a permanent fake PSP at the given segment so the memory block that holds it gets a system
    /// owner that outlives every program: process cleanup frees memory by PSP owner, and no program ever
    /// owns the fake PSP. Used for resident driver memory, like our ms-dos mouse driver.
    /// </summary>
    /// <param name="pspSegment">Segment of the fake PSP; the MCB just before it becomes owned by this segment.</param>
    /// <param name="sizeInParagraphs">Size of the fake PSP in paragraphs.</param>
    internal void CreateFakeTsrPsp(ushort pspSegment, ushort sizeInParagraphs) {
        uint pspAddress = MemoryUtils.ToPhysicalAddress(pspSegment, 0);
        _memory.LoadData(pspAddress, new byte[DosProgramSegmentPrefix.MaxLength]);

        new DosMemoryControlBlock(_memory, MemoryUtils.ToPhysicalAddress((ushort)(pspSegment - 1), 0)).PspSegment = pspSegment;

        DosProgramSegmentPrefix fakePsp = new(_memory, pspAddress);
        fakePsp.Exit[0] = IntOpcode;
        fakePsp.Exit[1] = Int20TerminateNumber;
        fakePsp.CurrentSize = sizeInParagraphs;
        fakePsp.FarCall = FakeTsrFarCallOpcode;
        fakePsp.CpmServiceRequestAddress = new SegmentedAddress(FakeTsrCpmServiceSegment, FakeTsrCpmServiceOffset);
        fakePsp.ParentProgramSegmentPrefix = _sda.CurrentProgramSegmentPrefix;
        fakePsp.PreviousPspAddress = new SegmentedAddress(SentinelSegment, SentinelOffset);
        SaveInterruptVectors(fakePsp);
        fakePsp.DosVersionMajor = DefaultDosVersionMajor;
        fakePsp.DosVersionMinor = DefaultDosVersionMinor;
        fakePsp.MaximumOpenFiles = JobFileTableLength;
        fakePsp.FileTableAddress = new SegmentedAddress(pspSegment, FileTableOffset);
        for (int handle = 0; handle < JobFileTableLength; handle++) {
            fakePsp.Files[handle] = UnusedFileHandle;
        }

        byte[] commandTail = _memory.ReadRam(
            DosProgramSegmentPrefix.MaxLength - CommandTailOffset,
            MemoryUtils.ToPhysicalAddress(_sda.CurrentProgramSegmentPrefix, CommandTailOffset));
        _memory.LoadData(pspAddress + CommandTailOffset, commandTail);
    }

    private void RestoreInterruptVector(byte vectorNumber, SegmentedAddress storedFarPointer) {
        if (storedFarPointer != SegmentedAddress.ZERO) {
            _interruptVectorTable[vectorNumber] = storedFarPointer;
        }
    }

    private void SaveInterruptVectors(DosProgramSegmentPrefix psp) {
        psp.TerminateAddress = _interruptVectorTable[TerminateVectorNumber];
        psp.BreakAddress = _interruptVectorTable[CtrlBreakVectorNumber];
        psp.CriticalErrorAddress = _interruptVectorTable[CriticalErrorVectorNumber];
    }

    /// <summary>
    /// Copies the first <see cref="JobFileTableLength"/> handles of the parent job file table into the child PSP table.
    /// Each inherited handle takes a reference on the shared system file table entry. Files opened with the
    /// no-inherit flag are not inherited.
    /// </summary>
    private void InheritFileTable(ushort parentPspSegment, DosProgramSegmentPrefix childPsp) {
        ushort parentSize = _jobFileTable.GetSize(parentPspSegment);
        for (ushort handle = 0; handle < JobFileTableLength; handle++) {
            childPsp.Files[handle] = UnusedFileHandle;
            if (handle >= parentSize) {
                continue;
            }
            byte systemFileTableIndex = _jobFileTable.GetEntry(parentPspSegment, handle);
            if (systemFileTableIndex >= _fileManager.OpenFiles.Length) {
                continue;
            }
            if (_fileManager.OpenFiles[systemFileTableIndex] is DosFile dosFile
                && (dosFile.Flags & (byte)FileAccessMode.Private) != 0) {
                continue;
            }
            if (_fileManager.AddHandleReference(systemFileTableIndex)) {
                childPsp.Files[handle] = systemFileTableIndex;
            }
        }
    }

    private void CloseProcessFileHandles(ushort pspSegment) {
        ushort size = _jobFileTable.GetSize(pspSegment);
        for (ushort handle = 0; handle < size; handle++) {
            byte systemFileTableIndex = _jobFileTable.GetEntry(pspSegment, handle);
            if (systemFileTableIndex == UnusedFileHandle) {
                continue;
            }
            _fileManager.ReleaseHandleReference(systemFileTableIndex);
            _jobFileTable.SetEntry(pspSegment, handle, UnusedFileHandle);
        }
    }

    private static void ResetFcb(UInt8Array fcb) {
        fcb[0] = 0;
        for (int i = 1; i is <= FcbFilenameLength and < FcbSize; i++) {
            fcb[i] = FcbFilenamePaddingByte;
        }
        for (int i = FcbMetadataStartIndex; i < FcbSize; i++) {
            fcb[i] = 0;
        }
    }

    private void CopyFcbFromPointer(SegmentedAddress pointer, UInt8Array destination) {
        // FreeDOS treats 0000:0000 and FFFF:FFFF as "no FCB" markers.
        if (IsNoFcbPointer(pointer)) {
            return;
        }

        uint source = MemoryUtils.ToPhysicalAddress(pointer.Segment, pointer.Offset);
        for (int i = 0; i < FcbSize; i++) {
            destination[i] = _memory.UInt8[source + (uint)i];
        }
    }

    private static bool IsNoFcbPointer(SegmentedAddress pointer) {
        return (pointer.Segment == NullSegment && pointer.Offset == NullOffset)
            || (pointer.Segment == SentinelSegment && pointer.Offset == SentinelOffset);
    }

    private void CloneCurrentPspTo(ushort destinationSegment) {
        ushort currentPspSegment = _sda.CurrentProgramSegmentPrefix;
        uint currentPspAddress = MemoryUtils.ToPhysicalAddress(currentPspSegment, 0);
        uint destinationAddress = MemoryUtils.ToPhysicalAddress(destinationSegment, 0);

        // FreeDOS new_psp copies the entire PSP structure before patching.
        byte[] pspData = _memory.ReadRam(DosProgramSegmentPrefix.PspSize, currentPspAddress);
        _memory.LoadData(destinationAddress, pspData);
    }

    private void ClearPspMemory(ushort pspSegment) {
        uint destinationAddress = MemoryUtils.ToPhysicalAddress(pspSegment, 0);
        byte[] zeros = new byte[DosProgramSegmentPrefix.PspSize];
        _memory.LoadData(destinationAddress, zeros);
    }

    private void InitializeRootEnvironment(DosProgramSegmentPrefix rootPsp, byte[] environmentBlock) {
        // Root environment at fixed offset, outside MCB chain.
        ushort environmentSegment = CommandComSegment + RootEnvironmentParagraphOffset;
        int capacityBytes = (DosProgramSegmentPrefix.PspSizeInParagraphs - RootEnvironmentParagraphOffset) * 16;
        byte[] buffer = new byte[capacityBytes];
        Array.Copy(environmentBlock, buffer, Math.Min(environmentBlock.Length, capacityBytes));
        uint environmentAddress = MemoryUtils.ToPhysicalAddress(environmentSegment, 0);
        _memory.LoadData(environmentAddress, buffer);
        rootPsp.EnvironmentTableSegment = environmentSegment;
    }

    private static ushort CalculateParagraphsNeeded(int lengthInBytes) {
        int paragraphs = (lengthInBytes + ParagraphRoundingMask) / ParagraphSizeBytes;
        paragraphs = paragraphs == 0 ? 1 : paragraphs;
        return (ushort)paragraphs;
    }

    private static string BuildMcbOwnerName(string programPath) {
        string name = Path.GetFileNameWithoutExtension(programPath).ToUpperInvariant();
        // MCB owner field is 8 bytes with null terminator.
        if (name.Length > 7) {
            name = name[..7];
        }

        return name;
    }

    private ushort ComputeFcbCode(DosProgramSegmentPrefix psp) {
        ushort code = 0;

        byte drive1 = psp.FirstFileControlBlock[0];
        if (!IsFcbDriveValid(drive1)) {
            code |= FirstFcbInvalidMask;
        }

        byte drive2 = psp.SecondFileControlBlock[0];
        if (!IsFcbDriveValid(drive2)) {
            code |= SecondFcbInvalidMask;
        }

        return code;
    }

    private bool IsFcbDriveValid(byte driveByte) {
        if (driveByte == 0) {
            return true;
        }

        if (driveByte == FcbUnusedDriveMarker) {
            return false;
        }

        int zeroBasedIndex = driveByte - 1;
        return _driveManager.HasDriveAtIndex(zeroBasedIndex);
    }

    private void InitializePsp(ushort pspSegment, ushort blockSizeInParagraphs, string programHostPath,
        string? arguments, ushort environmentSegment, ushort parentPspSegment,
        ushort callerCS, ushort callerIP) {
        ClearPspMemory(pspSegment);
        // Establish parent-child PSP relationship and set as current PSP
        _sda.CurrentProgramSegmentPrefix = pspSegment;
        _currentProgramName = Path.GetFileName(programHostPath).ToUpperInvariant();
        DosProgramSegmentPrefix psp = GetCurrentPsp();

        psp.Exit[0] = IntOpcode;
        psp.Exit[1] = Int20TerminateNumber;
        // CurrentSize points to the first segment AFTER the allocated block, matching MS-DOS behavior
        psp.CurrentSize = (ushort)(pspSegment + blockSizeInParagraphs);

        psp.FarCall = FarCallOpcode;
        psp.CpmServiceRequestAddress = new SegmentedAddress(pspSegment, Call5StubOffset);
        psp.Service[0] = IntOpcode;
        psp.Service[1] = Int21Number;
        psp.Service[2] = RetfOpcode;
        psp.DosVersionMajor = DefaultDosVersionMajor;
        psp.DosVersionMinor = DefaultDosVersionMinor;

        // This sets INT 22h to point to the CALLER'S return address
        psp.TerminateAddress = new SegmentedAddress(callerCS, callerIP);

        psp.BreakAddress = _interruptVectorTable[CtrlBreakVectorNumber];
        psp.CriticalErrorAddress = _interruptVectorTable[CriticalErrorVectorNumber];

        psp.ParentProgramSegmentPrefix = parentPspSegment;
        psp.MaximumOpenFiles = DosFileManager.MaxOpenFilesPerProcess;
        // file table address points to file table at offset FileTableOffset inside this PSP
        psp.FileTableAddress = new SegmentedAddress(pspSegment, FileTableOffset);
        psp.PreviousPspAddress = new SegmentedAddress(parentPspSegment, 0);

        InheritFileTable(parentPspSegment, psp);

        DosProgramSegmentPrefix parentPsp = new(_memory, MemoryUtils.ToPhysicalAddress(parentPspSegment, 0));

        ResetFcb(psp.FirstFileControlBlock);
        ResetFcb(psp.SecondFileControlBlock);

        psp.DosCommandTail.Command = DosCommandTail.PrepareCommandlineString(arguments);

        // Assign the environment segment (already allocated by caller, or parent's environment if 0)
        SetupEnvironmentForProcess(programHostPath, environmentSegment, psp, parentPsp);

        _fileManager.SetDiskTransferAreaAddress(
            pspSegment, DosCommandTail.OffsetInPspSegment);
    }

    private void SetupEnvironmentForProcess(string programHostPath,
        ushort environmentSegment, DosProgramSegmentPrefix psp,
        DosProgramSegmentPrefix parentPsp) {
        if (environmentSegment != 0) {
            // Caller supplied an environment segment (already allocated); use it directly and mark ownership.
            psp.EnvironmentTableSegment = environmentSegment;
            ushort mcbSegment = (ushort)(environmentSegment - 1);
            DosMemoryControlBlock existing = new(_memory, MemoryUtils.ToPhysicalAddress(mcbSegment, 0));
            if (existing.IsValid) {
                existing.Owner = BuildMcbOwnerName(programHostPath);
            }
            return;
        }

        // No environment provided, inherit parent's environment segment directly (no allocation)
        ushort sourceEnvironmentSegment = parentPsp.EnvironmentTableSegment;
        psp.EnvironmentTableSegment = sourceEnvironmentSegment;
    }

    private byte[] CreateEnvironmentBlock(string programPath) {
        using MemoryStream ms = new();

        // Add each environment variable as NAME=VALUE followed by a null terminator
        foreach (KeyValuePair<string, string> envVar in _environmentVariables) {
            string envString = $"{envVar.Key}={envVar.Value}";
            byte[] envBytes = Encoding.ASCII.GetBytes(envString);
            ms.Write(envBytes, 0, envBytes.Length);
            ms.WriteByte(0); // Null terminator for this variable
        }

        // Add final null byte to mark end of environment block
        ms.WriteByte(0);

        WriteAdditionalStringCountWord(ms);

        // Write the resolved DOS path of the program to the environment block
        byte[] programPathBytes = Encoding.ASCII.GetBytes(programPath);
        ms.Write(programPathBytes, 0, programPathBytes.Length);
        ms.WriteByte(0); // Null terminator for program path

        return ms.ToArray();
    }

    private static void WriteAdditionalStringCountWord(MemoryStream ms) {
        // MS-DOS format: after the double null, write a WORD with value 1 to indicate
        // that one additional string (the program path) follows.
        // This is the correct DOS format
        ms.WriteByte(1); // Low byte of WORD
        ms.WriteByte(0);   // High byte of WORD
    }

    private ushort GetCurrentEnvironmentSegment() {
        DosProgramSegmentPrefix currentPsp = GetCurrentPsp();
        return currentPsp.EnvironmentTableSegment;
    }

    private List<KeyValuePair<string, string>> ReadEnvironmentEntries(ushort environmentSegment) {
        List<KeyValuePair<string, string>> entries = new();
        if (environmentSegment == 0) {
            return entries;
        }

        uint baseAddress = MemoryUtils.ToPhysicalAddress(environmentSegment, 0);
        int capacity = GetEnvironmentCapacityBytes(environmentSegment);
        int index = 0;
        while (index + 1 < capacity) {
            byte current = _memory.UInt8[baseAddress + (uint)index];
            if (current == 0) {
                byte next = _memory.UInt8[baseAddress + (uint)(index + 1)];
                if (next == 0) {
                    break;
                }

                index++;
                continue;
            }

            int end = index;
            while (end < capacity && _memory.UInt8[baseAddress + (uint)end] != 0) {
                end++;
            }

            if (end >= capacity) {
                break;
            }

            byte[] data = _memory.ReadRam((uint)(end - index), baseAddress + (uint)index);
            string entry = Encoding.ASCII.GetString(data);
            int separator = entry.IndexOf('=');
            if (separator > 0) {
                string key = entry[..separator];
                string value = entry[(separator + 1)..];

                bool replaced = false;
                for (int i = 0; i < entries.Count; i++) {
                    if (string.Equals(entries[i].Key, key, StringComparison.OrdinalIgnoreCase)) {
                        entries[i] = new KeyValuePair<string, string>(key, value);
                        replaced = true;
                        break;
                    }
                }

                if (!replaced) {
                    entries.Add(new KeyValuePair<string, string>(key, value));
                }
            }

            index = end + 1;
        }

        return entries;
    }

    private string ReadEnvironmentProgramPath(ushort environmentSegment) {
        if (environmentSegment == 0) {
            return string.Empty;
        }

        uint baseAddress = MemoryUtils.ToPhysicalAddress(environmentSegment, 0);
        int capacity = GetEnvironmentCapacityBytes(environmentSegment);

        int index = 0;
        while (index + 1 < capacity) {
            byte current = _memory.UInt8[baseAddress + (uint)index];
            byte next = _memory.UInt8[baseAddress + (uint)(index + 1)];
            if (current == 0 && next == 0) {
                index += 2;
                break;
            }

            index++;
        }

        if (index + 2 > capacity) {
            return string.Empty;
        }

        index += 2;
        if (index >= capacity) {
            return string.Empty;
        }

        int start = index;
        while (index < capacity && _memory.UInt8[baseAddress + (uint)index] != 0) {
            index++;
        }

        if (index <= start || index > capacity) {
            return string.Empty;
        }

        byte[] bytes = _memory.ReadRam((uint)(index - start), baseAddress + (uint)start);
        return Encoding.ASCII.GetString(bytes);
    }

    private bool TryWriteEnvironmentEntries(ushort environmentSegment,
        IReadOnlyList<KeyValuePair<string, string>> entries,
        string programPath) {
        if (environmentSegment == 0) {
            return false;
        }

        using MemoryStream memoryStream = new();
        for (int i = 0; i < entries.Count; i++) {
            KeyValuePair<string, string> entry = entries[i];
            string line = $"{entry.Key}={entry.Value}";
            byte[] lineBytes = Encoding.ASCII.GetBytes(line);
            memoryStream.Write(lineBytes, 0, lineBytes.Length);
            memoryStream.WriteByte(0);
        }

        memoryStream.WriteByte(0);
        WriteAdditionalStringCountWord(memoryStream);
        if (!string.IsNullOrWhiteSpace(programPath)) {
            byte[] pathBytes = Encoding.ASCII.GetBytes(programPath);
            memoryStream.Write(pathBytes, 0, pathBytes.Length);
        }
        memoryStream.WriteByte(0);

        int capacity = GetEnvironmentCapacityBytes(environmentSegment);
        byte[] data = memoryStream.ToArray();
        if (data.Length > capacity) {
            return false;
        }

        uint baseAddress = MemoryUtils.ToPhysicalAddress(environmentSegment, 0);
        _memory.LoadData(baseAddress, new byte[capacity]);
        _memory.LoadData(baseAddress, data, data.Length);
        return true;
    }

    private int GetEnvironmentCapacityBytes(ushort environmentSegment) {
        if (environmentSegment == CommandComSegment + RootEnvironmentParagraphOffset) {
            return (DosProgramSegmentPrefix.PspSizeInParagraphs - RootEnvironmentParagraphOffset) * ParagraphSizeBytes;
        }

        ushort mcbSegment = (ushort)(environmentSegment - 1);
        DosMemoryControlBlock memoryControlBlock = new(_memory, MemoryUtils.ToPhysicalAddress(mcbSegment, 0));
        if (memoryControlBlock.IsValid && memoryControlBlock.DataBlockSegment == environmentSegment) {
            return memoryControlBlock.Size * ParagraphSizeBytes;
        }

        return MaximumEnvironmentScanLength;
    }

    /// <summary>
    /// Copies the source environment variables up to and including the double null terminator,
    /// or returns null when no terminator is found within the scan bound.
    /// </summary>
    private byte[]? CreateEnvironmentBlockFromParent(ushort environmentSegment, string programPath) {
        using MemoryStream ms = new();

        uint environmentBaseAddress = MemoryUtils.ToPhysicalAddress(environmentSegment, 0);
        int offset = 0;
        bool doubleNullFound = false;

        while (offset + 1 < MaximumEnvironmentScanLength) {
            byte current = _memory.UInt8[environmentBaseAddress + (uint)offset];
            byte next = _memory.UInt8[environmentBaseAddress + (uint)(offset + 1)];

            ms.WriteByte(current);
            offset++;

            if (current == 0 && next == 0) {
                ms.WriteByte(next);
                doubleNullFound = true;
                break;
            }
        }

        if (!doubleNullFound) {
            return null;
        }

        WriteAdditionalStringCountWord(ms);

        byte[] programPathBytes = Encoding.ASCII.GetBytes(programPath);
        ms.Write(programPathBytes, 0, programPathBytes.Length);
        ms.WriteByte(0);

        return ms.ToArray();
    }

    private void LoadComFile(byte[] com, ushort pspSegment, bool isLoadAndExecute) {
        uint physicalLoadAddress = MemoryUtils.ToPhysicalAddress(pspSegment, DosProgramSegmentPrefix.PspSize);
        _memory.LoadData(physicalLoadAddress, com);

        if (isLoadAndExecute) {
            SetupCpuRegistersForComFileExecution(pspSegment);
            if (_loggerService.IsEnabled(LogLevel.Trace)) {
                _loggerService.LogTrace("COM load register state CS:IP={Cs}:{Ip} DS=ES=SS={Segment} SP={Sp}",
                    ConvertUtils.ToHex16(_state.CS), ConvertUtils.ToHex16(_state.IP), ConvertUtils.ToHex16(pspSegment), ConvertUtils.ToHex16(_state.SP));
            }
        }
    }

    private void SetupCpuRegistersForComFileExecution(ushort pspSegment) {
        _state.CS = pspSegment;
        _state.IP = DosProgramSegmentPrefix.PspSize;
        // Make DS and ES point to the PSP
        _state.DS = pspSegment;
        _state.ES = pspSegment;
        _state.SS = pspSegment;
        _state.SP = ComDefaultStackPointer; // Expected stack pointer value
                                            // INT 21h AH=4Bh register contract documented in RBIL
        _state.DX = pspSegment;
        _state.CX = ExecRegisterContractCxValue;
        _state.BP = ExecRegisterContractBpValue;
        _state.DI = 0;

        _state.InterruptFlag = true;
    }

    private void LoadExeFile(DosExeFile exeFile, ushort pspSegment, DosMemoryControlBlock block, bool updateCpuState) {
        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("Read header: {ReadHeader}", exeFile);
        }
        ushort pspLoadSegment = block.DataBlockSegment;
        // The program image is loaded immediately above the PSP, which is the start of
        // the memory block that we just allocated.
        // Jump over the PSP to get the EXE image segment.
        ushort loadImageSegment = (ushort)(pspLoadSegment + DosProgramSegmentPrefix.PspSizeInParagraphs);

        // Adjust image load segment when PSP and exe image gets splitted due to load into high memory
        if (exeFile.MinAlloc == 0 && exeFile.MaxAlloc == 0) {
            ushort imageDistanceInParagraphs = (ushort)(block.Size - exeFile.ProgramSizeInParagraphsPerHeader);
            loadImageSegment = (ushort)(pspLoadSegment + imageDistanceInParagraphs);
        }
        LoadExeFileInMemoryAndApplyRelocations(exeFile, loadImageSegment, loadImageSegment);
        if (updateCpuState) {
            SetupCpuForExe(exeFile, loadImageSegment, pspSegment);
        }
    }

    private void LoadExeFileInMemoryAndApplyRelocations(DosExeFile exeFile, ushort loadImageSegment, ushort relocationSegment) {
        uint physicalLoadAddress = MemoryUtils.ToPhysicalAddress(loadImageSegment, 0);
        _memory.LoadData(physicalLoadAddress, exeFile.ProgramImage, (int)exeFile.ProgramSize);
        foreach (SegmentedAddress address in exeFile.RelocationTable) {
            // Read value from memory, add the relocation segment offset and write back
            uint addressToEdit = MemoryUtils.ToPhysicalAddress(address.Segment, address.Offset)
                + physicalLoadAddress;
            _memory.UInt16[addressToEdit] += relocationSegment;
        }
    }

    private void SetupCpuForExe(DosExeFile exeFile, ushort loadSegment, ushort pspSegment) {
        // MS-DOS uses the values in the file header to set the SP and SS registers and
        // adjusts the initial value of the SS register by adding the start-segment
        // address to it.
        _state.SS = (ushort)(exeFile.InitSS + loadSegment);
        _state.SP = exeFile.InitSP;

        // Make DS and ES point to the PSP
        _state.DS = pspSegment;
        _state.ES = pspSegment;

        // INT 21h AH=4Bh register contract documented in RBIL
        _state.DX = pspSegment;
        _state.CX = ExecRegisterContractCxValue;
        _state.BP = ExecRegisterContractBpValue;
        _state.DI = 0;

        _state.InterruptFlag = true;

        // Finally, MS-DOS reads the initial CS and IP values from the program's file
        // header, adjusts the CS register value by adding the start-segment address to
        // it, and transfers control to the program at the adjusted address.
        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("SetupCpuForExe: InitCS={InitCS:X4}, InitIP={InitIP:X4}, loadSegment={LoadSegment:X4}, final CS={FinalCS:X4}",
                exeFile.InitCS, exeFile.InitIP, loadSegment, (ushort)(exeFile.InitCS + loadSegment));
        }
        SetEntryPoint((ushort)(exeFile.InitCS + loadSegment), exeFile.InitIP);
    }

    private void SetEntryPoint(ushort cs, ushort ip) {
        _state.CS = cs;
        _state.IP = ip;
    }

    private readonly record struct ResidentBlockInfo(ushort McbSegment);
}
