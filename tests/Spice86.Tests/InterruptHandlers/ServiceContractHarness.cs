namespace Spice86.Tests.InterruptHandlers;

using FluentAssertions;

using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.InterruptHandlers.Common.Callback;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.InterruptHandlers;
using Spice86.Core.Emulator.InterruptHandlers.Dos;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.OperatingSystem;
using Spice86.Core.Emulator.ReverseEngineer.Contracts;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.VM.Breakpoint;
using Spice86.Shared.Utils;

/// <summary>
/// Differential harness for interrupt service contracts. A test case is run twice on
/// two fresh machines with the same contract inputs and different values in everything
/// the contract does not declare. The declared outputs must be identical across the two
/// runs and everything not declared as written must be preserved.
/// </summary>
internal static class ServiceContractHarness {
    /// <summary>The selector register of <paramref name="handler"/>, or
    /// <see langword="null"/> for a single-service handler.</summary>
    internal static ServiceSelector? SelectorOf(IInterruptHandler handler) =>
        (handler.Services as HandlerServices.SelectedServices)?.Selector;

    /// <summary>The service entry <paramref name="handler"/> declares for
    /// <paramref name="selectorValue"/>, or <see langword="null"/> when undeclared.</summary>
    internal static InterruptServiceEntry? EntryOf(IInterruptHandler handler, int selectorValue) =>
        handler.Services switch {
            HandlerServices.SingleService single => single.Service,
            HandlerServices.SelectedServices selected =>
                selected.Services.GetValueOrDefault(selectorValue),
            _ => null
        };

    /// <summary>Every service entry <paramref name="handler"/> declares.</summary>
    internal static IEnumerable<InterruptServiceEntry> DeclaredEntries(IInterruptHandler handler) =>
        handler.Services switch {
            HandlerServices.SingleService single => [single.Service],
            HandlerServices.SelectedServices selected => selected.Services.Values,
            _ => []
        };

    private const int UpperWordBitCount = 16;
    private const uint LowerWordMask = 0xFFFF;
    private const int MemorySnapshotEnd = 0x100000;
    private const ushort ScratchSegment = 0x7000;
    private const ushort ScratchOffset = 0x0000;
    private const uint ScratchLinear = ScratchSegment * 16 + ScratchOffset;
    private const ushort ScratchReturnOffset = ScratchOffset + 2;
    private const int StubStepLimit = 100000;

    private enum ServiceRunMode { Callback, Stub }

    private sealed record RegisterField(CpuValues Bit, string Name,
        Func<State, uint> Get, Action<State, uint> Set);

    private static readonly RegisterField[] Fields = [
        new(CpuValues.Al, "AL", s => s.AL, (s, v) => s.AL = (byte)v),
        new(CpuValues.Ah, "AH", s => s.AH, (s, v) => s.AH = (byte)v),
        new(CpuValues.Bl, "BL", s => s.BL, (s, v) => s.BL = (byte)v),
        new(CpuValues.Bh, "BH", s => s.BH, (s, v) => s.BH = (byte)v),
        new(CpuValues.Cl, "CL", s => s.CL, (s, v) => s.CL = (byte)v),
        new(CpuValues.Ch, "CH", s => s.CH, (s, v) => s.CH = (byte)v),
        new(CpuValues.Dl, "DL", s => s.DL, (s, v) => s.DL = (byte)v),
        new(CpuValues.Dh, "DH", s => s.DH, (s, v) => s.DH = (byte)v),
        new(CpuValues.Si, "SI", s => s.SI, (s, v) => s.SI = (ushort)v),
        new(CpuValues.Di, "DI", s => s.DI, (s, v) => s.DI = (ushort)v),
        new(CpuValues.Bp, "BP", s => s.BP, (s, v) => s.BP = (ushort)v),
        new(CpuValues.Sp, "SP", s => s.SP, (s, v) => s.SP = (ushort)v),
        new(CpuValues.EaxHigh, "EAX_HI", s => s.EAX >> UpperWordBitCount,
            (s, v) => s.EAX = (s.EAX & LowerWordMask) | (v << UpperWordBitCount)),
        new(CpuValues.EbxHigh, "EBX_HI", s => s.EBX >> UpperWordBitCount,
            (s, v) => s.EBX = (s.EBX & LowerWordMask) | (v << UpperWordBitCount)),
        new(CpuValues.EcxHigh, "ECX_HI", s => s.ECX >> UpperWordBitCount,
            (s, v) => s.ECX = (s.ECX & LowerWordMask) | (v << UpperWordBitCount)),
        new(CpuValues.EdxHigh, "EDX_HI", s => s.EDX >> UpperWordBitCount,
            (s, v) => s.EDX = (s.EDX & LowerWordMask) | (v << UpperWordBitCount)),
        new(CpuValues.EsiHigh, "ESI_HI", s => s.ESI >> UpperWordBitCount,
            (s, v) => s.ESI = (s.ESI & LowerWordMask) | (v << UpperWordBitCount)),
        new(CpuValues.EdiHigh, "EDI_HI", s => s.EDI >> UpperWordBitCount,
            (s, v) => s.EDI = (s.EDI & LowerWordMask) | (v << UpperWordBitCount)),
        new(CpuValues.EbpHigh, "EBP_HI", s => s.EBP >> UpperWordBitCount,
            (s, v) => s.EBP = (s.EBP & LowerWordMask) | (v << UpperWordBitCount)),
        new(CpuValues.EspHigh, "ESP_HI", s => s.ESP >> UpperWordBitCount,
            (s, v) => s.ESP = (s.ESP & LowerWordMask) | (v << UpperWordBitCount)),
        new(CpuValues.Ds, "DS", s => s.DS, (s, v) => s.DS = (ushort)v),
        new(CpuValues.Es, "ES", s => s.ES, (s, v) => s.ES = (ushort)v),
        new(CpuValues.Fs, "FS", s => s.FS, (s, v) => s.FS = (ushort)v),
        new(CpuValues.Gs, "GS", s => s.GS, (s, v) => s.GS = (ushort)v),
        new(CpuValues.Ss, "SS", s => s.SS, (s, v) => s.SS = (ushort)v),
        new(CpuValues.Cs, "CS", s => s.CS, (s, v) => s.CS = (ushort)v)
    ];

    private static readonly (CpuValues Bit, ushort Mask, Action<State, bool> Set)[] FlagFields = [
        (CpuValues.Carry, Flags.Carry, (s, v) => s.CarryFlag = v),
        (CpuValues.Parity, Flags.Parity, (s, v) => s.ParityFlag = v),
        (CpuValues.Auxiliary, Flags.Auxiliary, (s, v) => s.AuxiliaryFlag = v),
        (CpuValues.Zero, Flags.Zero, (s, v) => s.ZeroFlag = v),
        (CpuValues.Sign, Flags.Sign, (s, v) => s.SignFlag = v),
        (CpuValues.Overflow, Flags.Overflow, (s, v) => s.OverflowFlag = v),
        (CpuValues.Direction, Flags.Direction, (s, v) => s.DirectionFlag = v)
    ];

    private sealed record RunResult(InterruptServiceEntry Entry,
        IReadOnlyDictionary<RegisterField, uint> Inputs,
        IReadOnlyDictionary<RegisterField, uint> Outputs,
        ushort InputFrameFlags, ushort OutputFrameFlags,
        byte[] MemoryBefore, byte[] MemoryAfter, IReadOnlySet<int> FrameBytes,
        int IoAccesses, int MemoryReads, int MemoryWrites);

    /// <summary>
    /// Runs the service twice on two fresh machines and asserts the contract.
    /// </summary>
    public static void AssertContract(ServiceContractCase testCase) {
        AssertContract(testCase, ServiceRunMode.Callback);
    }

    /// <summary>
    /// Same assertions as <see cref="AssertContract"/>, but the service runs through the
    /// vector's installed in-RAM stub: an <c>int</c> instruction at a scratch address steps
    /// the CPU until the stub's <c>iret</c> returns, so stub code outside the C# callback
    /// is covered too (in particular a stub that set IF would fail).
    /// </summary>
    public static void AssertContractThroughStub(ServiceContractCase testCase) {
        AssertContract(testCase, ServiceRunMode.Stub);
    }

    /// <summary>Runs <paramref name="testCase"/> once through the vector's installed stub and
    /// hands the post-service <see cref="State"/> to <paramref name="assert"/> for explicit
    /// output assertions beyond the differential contract.</summary>
    internal static void RunOnceThroughStub(ServiceContractCase testCase, Action<State> assert) {
        using ServiceContractMachine machine = new(testCase.NeedsEms, testCase.NeedsXms);
        Spice86DependencyInjection spice86 = machine.Spice86;
        IInterruptHandler handler = spice86.Machine.InstalledInterruptHandlers
            .Handlers[testCase.Vector];
        State state = spice86.Machine.CpuState;
        testCase.Setup?.Invoke(machine);
        SetSelector(state, SelectorOf(handler), testCase.SelectorValue);
        spice86.Machine.Memory.UInt8[ScratchLinear] = 0xCD;
        spice86.Machine.Memory.UInt8[ScratchLinear + 1] = testCase.Vector;
        state.CS = ScratchSegment;
        state.IP = ScratchOffset;
        state.InterruptFlag = false;
        InterruptServiceEntry entry = EntryOf(handler, testCase.SelectorValue)
            ?? throw new InvalidOperationException(
                $"int 0x{testCase.Vector:X2} selector 0x{testCase.SelectorValue:X2} has no service entry");
        RunThroughStub(spice86, state, testCase, entry);
        assert(state);
    }

    private static void AssertContract(ServiceContractCase testCase, ServiceRunMode mode) {
        RunResult first = RunCase(testCase, 0, mode);
        RunResult second = RunCase(testCase, 1, mode);
        InterruptServiceEntry entry = first.Entry;
        ServiceContract contract = entry.Contract;
        // A RunsChild service executes a real EXEC that moves CS:IP to the child: the typed
        // invocation is internal to the generated ExecChild path and is never scrambled-run here.
        if (mode == ServiceRunMode.Callback && entry.Implementation is not null
            && entry.Contract.Transfer is not ServiceTransferKind.RunsChild) {
            AssertTypedImplementation(testCase, first);
        }

        foreach (RegisterField field in Fields) {
            if (!contract.Registers.Writes.HasFlag(field.Bit)) {
                continue;
            }
            second.Outputs[field].Should().Be(first.Outputs[field],
                "{0} is in Writes of {1} but differed between the two runs", field.Name, entry.Name);
        }

        ushort frameFlagsMask = FrameFlagsOf(contract.Registers.Writes);
        (second.OutputFrameFlags & frameFlagsMask).Should().Be(first.OutputFrameFlags & frameFlagsMask,
            "frame flags in FlagsWritten of {0} differed between the two runs", entry.Name);

        if (contract.Memory is ServiceMemoryEffect.Write or ServiceMemoryEffect.ReadWrite) {
            int differingOffset = FirstDifference(first.MemoryAfter, second.MemoryAfter, first.FrameBytes);
            differingOffset.Should().Be(-1,
                "memory differed between the two runs of {0} at offset 0x{1:X}", entry.Name,
                Math.Max(differingOffset, 0));
        } else {
            foreach (RunResult run in new[] { first, second }) {
                int differingOffset = FirstDifference(run.MemoryBefore, run.MemoryAfter, run.FrameBytes);
                differingOffset.Should().Be(-1,
                    "Memory of {0} does not allow writes but memory at offset 0x{1:X} changed",
                    entry.Name, Math.Max(differingOffset, 0));
            }
        }

        foreach (RunResult run in new[] { first, second }) {
            foreach (RegisterField field in Fields) {
                if (contract.Registers.Writes.HasFlag(field.Bit)) {
                    continue;
                }
                run.Outputs[field].Should().Be(run.Inputs[field],
                    "{0} is not in Writes of {1} but was not preserved", field.Name, entry.Name);
            }
            ushort preservedMask = (ushort)(0xFF7 & ~frameFlagsMask);
            (run.OutputFrameFlags & preservedMask).Should().Be(run.InputFrameFlags & preservedMask,
                "a frame flag not in FlagsWritten of {0} was not preserved", entry.Name);
            if (!contract.Io) {
                run.IoAccesses.Should().Be(0,
                    "Io of {0} is false but an I/O port was accessed", entry.Name);
            }
            if (contract.Memory is ServiceMemoryEffect.None or ServiceMemoryEffect.Read) {
                run.MemoryWrites.Should().Be(0,
                    "Memory of {0} does not allow writes but a memory write happened", entry.Name);
            }
            if (contract.Memory is ServiceMemoryEffect.None or ServiceMemoryEffect.Write) {
                run.MemoryReads.Should().Be(0,
                    "Memory of {0} does not allow reads but a memory read happened", entry.Name);
            }
        }
    }

    private static int FirstDifference(byte[] first, byte[] second, IReadOnlySet<int> frameBytes) {
        for (int i = 0; i < first.Length; i++) {
            if (frameBytes.Contains(i)) {
                continue;
            }
            if (first[i] != second[i]) {
                return i;
            }
        }
        return -1;
    }

    private static ushort FrameFlagsOf(CpuValues flags) {
        ushort mask = 0;
        foreach ((CpuValues bit, ushort flagMask, _) in FlagFields) {
            if (flags.HasFlag(bit)) {
                mask |= flagMask;
            }
        }
        return mask;
    }

    private static RunResult RunCase(ServiceContractCase testCase, int runIndex, ServiceRunMode mode) {
        using ServiceContractMachine machine = new(testCase.NeedsEms, testCase.NeedsXms);
        Spice86DependencyInjection spice86 = machine.Spice86;

        Action? callback = null;
        IInterruptHandler? handler;
        InterruptServiceEntry? entry;
        if (testCase.CallbackNumber is { } callbackNumber) {
            Callback? registered = spice86.Machine.CallbackHandler.AllRunnables
                .OfType<Callback>().FirstOrDefault(runnable => runnable.Index == callbackNumber);
            if (registered is null) {
                throw new InvalidOperationException(
                    $"No callback registered for number 0x{callbackNumber:X3}");
            }
            entry = HardwareInterruptSetup.ServiceEntryOf(registered.Runnable)
                ?? throw new InvalidOperationException(
                    $"No service entry declared for callback 0x{callbackNumber:X3}");
            callback = registered.Runnable;
            handler = null;
        } else {
            if (!spice86.Machine.InstalledInterruptHandlers.Handlers.TryGetValue(testCase.Vector,
                    out handler)) {
                throw new InvalidOperationException($"No handler installed on vector 0x{testCase.Vector:X2}");
            }
            entry = EntryOf(handler, testCase.SelectorValue);
            if (entry is null) {
                throw new InvalidOperationException(
                    $"No service entry declared for {testCase} (handler selector is {SelectorOf(handler)})");
            }
        }
        ServiceSelector? selector = handler is null ? null : SelectorOf(handler);
        if (testCase.Al != InterruptServiceAttribute.NoAl) {
            entry = entry.Variants.FirstOrDefault(variant => variant.Al == testCase.Al)
                ?? throw new InvalidOperationException(
                    $"No AL=0x{testCase.Al:X2} variant declared for {testCase}");
        }

        if (callback is null && mode != ServiceRunMode.Stub && handler is not InterruptHandler) {
            throw new InvalidOperationException(
                $"Handler on vector 0x{testCase.Vector:X2} ({handler?.GetType().Name}) does not derive " +
                "from InterruptHandler and cannot be run by the harness");
        }

        State state = spice86.Machine.CpuState;
        Random random = new(testCase.Vector * 131071 + testCase.SelectorValue * 131 + runIndex);
        RandomizeInputs(state, random);
        FillContractReads(state, selector, testCase.SelectorValue, entry.Contract);
        testCase.Setup?.Invoke(machine);
        // A Setup that invokes services (like EMS handle allocation) leaves the
        // selector register at its own result value; a real `int` caller sets it
        // right before the instruction, so the run does too.
        SetSelector(state, selector, testCase.SelectorValue);
        SelectorValue(state, selector).Should().Be((uint)testCase.SelectorValue,
            "the selector register must hold the case value when {0} runs",
            entry.Name);
        if (testCase.Al != InterruptServiceAttribute.NoAl) {
            state.AL = (byte)testCase.Al;
        }

        ushort inputFrameFlags;
        ushort frameBaseOffset;
        if (mode == ServiceRunMode.Stub) {
            // A real `int` at a scratch address pushes the frame itself.
            spice86.Machine.Memory.UInt8[ScratchLinear] = 0xCD;
            spice86.Machine.Memory.UInt8[ScratchLinear + 1] = testCase.Vector;
            state.CS = ScratchSegment;
            state.IP = ScratchOffset;
            // The `int` pushes the flags as it finds them; IF is cleared here so the
            // recorded input flags are the word the frame will hold.
            state.InterruptFlag = false;
            inputFrameFlags = state.Flags.FlagRegister16;
            frameBaseOffset = (ushort)(state.SP - Stack.InterruptFrameSize);
        } else {
            spice86.Machine.Stack.PushInterruptFrame(new SegmentedAddress(0xF000, 0x0100));
            inputFrameFlags = spice86.Machine.Stack.PeekInterruptFrameFlags();
            frameBaseOffset = state.SP;
        }
        // The frame is 6 bytes at consecutive offsets; each is translated separately
        // because the offset can wrap (SP below 6 wraps to the segment top). The DOS
        // int 21 entry hook also saves the caller's DS and ES in the 4 bytes just below
        // the frame; when the case's handler saves the caller stack, those 4 bytes are
        // call-mechanism bytes like the frame.
        int savedSegmentBytes = handler is DosInt21Handler && DosInt21Handler.SavesCallerStack((byte)testCase.SelectorValue) ? 4 : 0;
        HashSet<int> frameBytes = new();
        for (int i = -savedSegmentBytes; i < Stack.InterruptFrameSize; i++) {
            frameBytes.Add((int)MemoryUtils.ToPhysicalAddress(state.SS,
                (ushort)(frameBaseOffset + i)));
        }

        IReadOnlyDictionary<RegisterField, uint> inputs = SnapshotRegisters(state);
        byte[] memoryBefore = SnapshotMemory(spice86.Machine.Memory);

        int ioAccesses = 0;
        int memoryReads = 0;
        int memoryWrites = 0;
        // Stub mode also fetches instructions through the monitored memory reads; those
        // addresses are subtracted at the end of the run.
        List<uint> readAddresses = new();
        HashSet<uint> fetchedBytes = new();
        BreakPoint ioBreakpoint = new UnconditionalBreakPoint(BreakPointType.IO_ACCESS,
            (_, _) => ioAccesses++, false);
        // The pushed interrupt frame is the call mechanism, not an effect of the
        // service: the Run() dispatch peeks the return address and flag writes on
        // the frame land inside these 6 bytes.
        HashSet<long> excludedAddresses = new(frameBytes.Select(frameByte => (long)frameByte));
        if (mode == ServiceRunMode.Stub) {
            // The `int` instruction reads the 4-byte IVT entry; that is the call
            // mechanism, not a memory read of the service.
            for (int i = 0; i < 4; i++) {
                excludedAddresses.Add(testCase.Vector * 4 + i);
            }
        }
        BreakPoint memoryReadBreakpoint = new UnconditionalBreakPoint(BreakPointType.MEMORY_READ,
            (_, address) => {
                if (address < MemorySnapshotEnd && !excludedAddresses.Contains(address)) {
                    readAddresses.Add((uint)address);
                }
            }, false);
        BreakPoint memoryWriteBreakpoint = new UnconditionalBreakPoint(BreakPointType.MEMORY_WRITE,
            (_, address) => {
                if (address < MemorySnapshotEnd && !excludedAddresses.Contains(address)) {
                    memoryWrites++;
                }
            }, false);
        EmulatorBreakpointsManager breakpoints = spice86.Machine.EmulatorBreakpointsManager;
        breakpoints.ToggleBreakPoint(ioBreakpoint, true);
        breakpoints.ToggleBreakPoint(memoryReadBreakpoint, true);
        breakpoints.ToggleBreakPoint(memoryWriteBreakpoint, true);
        // The `int` instruction clears IF; a precise service must leave it clear,
        // so no hardware interrupt can be delivered inside a typed service call.
        state.InterruptFlag = false;
        try {
            if (mode == ServiceRunMode.Stub) {
                RunThroughStub(spice86, state, testCase, entry);
            } else if (callback is not null) {
                callback();
            } else if (handler is InterruptHandler interruptHandler) {
                interruptHandler.Run();
            } else {
                throw new InvalidOperationException(
                    $"Handler on vector 0x{testCase.Vector:X2} does not derive from InterruptHandler and cannot be run");
            }
        } finally {
            breakpoints.ToggleBreakPoint(ioBreakpoint, false);
            breakpoints.ToggleBreakPoint(memoryReadBreakpoint, false);
            breakpoints.ToggleBreakPoint(memoryWriteBreakpoint, false);
        }
        if (mode == ServiceRunMode.Stub) {
            // Instruction fetch is a monitored memory read too: every instruction the
            // feeder parses lands in the previous-instruction index, including graph
            // successors it linked but never executed (branch targets inside the stub).
            foreach (CfgInstruction instruction in spice86.Machine.CfgCpu.CfgNodeFeeder
                         .InstructionsFeeder.PreviousInstructions.GetAll()) {
                for (uint address = instruction.Address.Linear;
                     address < instruction.Address.Linear + instruction.Length; address++) {
                    fetchedBytes.Add(address);
                }
            }
        }
        state.InterruptFlag.Should().BeFalse(
            "{0} ran with IF clear, the state an `int` leaves; a precise service that set IF "
            + "would deliver a hardware interrupt inside a typed call", entry.Name);
        memoryReads = readAddresses.Count(address => !fetchedBytes.Contains(address));
        ushort outputFrameFlags = mode == ServiceRunMode.Stub ? state.Flags.FlagRegister16 : spice86.Machine.Stack.PeekInterruptFrameFlags();

        return new RunResult(entry,
            inputs,
            SnapshotRegisters(state),
            inputFrameFlags,
            outputFrameFlags,
            memoryBefore,
            SnapshotMemory(spice86.Machine.Memory),
            frameBytes,
            ioAccesses,
            memoryReads,
            memoryWrites);
    }

    private static void RunThroughStub(Spice86DependencyInjection spice86, State state,
        ServiceContractCase testCase, InterruptServiceEntry entry) {
        int steps = 0;
        while ((state.CS != ScratchSegment || state.IP != ScratchReturnOffset)
               && steps < StubStepLimit) {
            spice86.Machine.CfgCpu.ExecuteNext();
            steps++;
            state.InterruptFlag.Should().BeFalse(
                "the stub of {0} set IF; a hardware interrupt could be delivered "
                + "inside a typed call", entry.Name);
        }
        (state.CS == ScratchSegment && state.IP == ScratchReturnOffset).Should().BeTrue(
            "the stub of {0} did not return to the scratch address within {1} steps",
            entry.Name, StubStepLimit);
    }

    /// <summary>Runs a <see cref="ServiceTransferKind.Terminates"/> service through the vector's
    /// installed stub and asserts it never reaches the <c>int</c>'s return address: terminating
    /// the harness's root program stops the machine instead of returning to the caller.</summary>
    internal static void AssertTerminatesThroughStub(byte vector, int selectorValue) {
        using ServiceContractMachine machine = new(false, false);
        Spice86DependencyInjection spice86 = machine.Spice86;
        IInterruptHandler handler = spice86.Machine.InstalledInterruptHandlers
            .Handlers[vector];
        InterruptServiceEntry entry = EntryOf(handler, selectorValue)
            ?? throw new InvalidOperationException(
                $"int 0x{vector:X2} selector 0x{selectorValue:X2} has no service entry");
        entry.Contract.Transfer.Should().Be(ServiceTransferKind.Terminates,
            "the declared kind of {0}", entry.Name);
        State state = spice86.Machine.CpuState;
        SetSelector(state, SelectorOf(handler), selectorValue);
        spice86.Machine.Memory.UInt8[ScratchLinear] = 0xCD;
        spice86.Machine.Memory.UInt8[ScratchLinear + 1] = vector;
        state.CS = ScratchSegment;
        state.IP = ScratchOffset;
        state.InterruptFlag = false;
        int steps = 0;
        while (state.IsRunning
               && (state.CS != ScratchSegment || state.IP != ScratchReturnOffset)
               && steps < StubStepLimit) {
            spice86.Machine.CfgCpu.ExecuteNext();
            steps++;
        }
        (state.CS == ScratchSegment && state.IP == ScratchReturnOffset).Should().BeFalse(
            "the Terminates service {0} returned to the int's return address", entry.Name);
        state.IsRunning.Should().BeFalse(
            "terminating the harness's root program stops the machine");
    }

    internal static void RandomizeInputs(State state, Random random) {
        state.EAX = (uint)random.Next();
        state.EBX = (uint)random.Next();
        state.ECX = (uint)random.Next();
        state.EDX = (uint)random.Next();
        state.ESI = (uint)random.Next();
        state.EDI = (uint)random.Next();
        state.EBP = (uint)random.Next();
        state.DS = (ushort)random.Next(0x10000);
        state.ES = (ushort)random.Next(0x10000);
        state.FS = (ushort)random.Next(0x10000);
        state.GS = (ushort)random.Next(0x10000);
        foreach ((_, _, Action<State, bool> set) in FlagFields) {
            set(state, random.Next(2) == 0);
        }
    }

    internal static void FillContractReads(State state, ServiceSelector? selector, int selectorValue,
        ServiceContract contract) {
        foreach (RegisterField field in Fields.Where(field => contract.Registers.Reads.HasFlag(field.Bit))) {
            field.Set(state, 0);
        }
        foreach ((CpuValues bit, _, Action<State, bool> set) in FlagFields) {
            if (contract.Registers.Reads.HasFlag(bit)) {
                set(state, false);
            }
        }
        SetSelector(state, selector, selectorValue);
    }

    internal static void SetSelector(State state, ServiceSelector? selector, int selectorValue) {
        switch (selector) {
            case ServiceSelector.Ah:
                state.AH = (byte)selectorValue;
                break;
            case ServiceSelector.Al:
                state.AL = (byte)selectorValue;
                break;
            case ServiceSelector.Ax:
                state.AX = (ushort)selectorValue;
                break;
        }
    }

    internal static uint SelectorValue(State state, ServiceSelector? selector) {
        return selector switch {
            ServiceSelector.Ah => state.AH,
            ServiceSelector.Al => state.AL,
            ServiceSelector.Ax => state.AX,
            _ => 0
        };
    }

    private static Dictionary<RegisterField, uint> SnapshotRegisters(State state) {
        Dictionary<RegisterField, uint> values = new();
        foreach (RegisterField field in Fields) {
            values[field] = field.Get(state);
        }
        return values;
    }

    internal static byte[] SnapshotMemory(IMemory memory) {
        byte[] snapshot = new byte[MemorySnapshotEnd];
        IList<byte> view = memory.GetSlice(0, MemorySnapshotEnd);
        for (int i = 0; i < snapshot.Length; i++) {
            snapshot[i] = view[i];
        }
        return snapshot;
    }

    private sealed record TypedRun(InterruptServiceEntry Entry, object? Result,
        IReadOnlyDictionary<RegisterField, uint> Outputs, ushort OutputFlags,
        byte[] MemoryAfter, IReadOnlySet<int> FrameBytes);

    /// <summary>Invokes the case's typed <see cref="InterruptServiceEntry.Implementation"/> twice on
    /// fresh machines prepared exactly like the first contract run: the argument values come from the
    /// prepared <see cref="State"/> the way generated code binds <see cref="InterruptServiceEntry.Inputs"/>,
    /// then every register and flag - the declared inputs included, since they are stale where a typed
    /// call runs - is set to a different pattern per run. The return values and the memory must be
    /// identical, and the outputs the return value maps to must equal the contract run's.</summary>
    private static void AssertTypedImplementation(ServiceContractCase testCase, RunResult run) {
        TypedRun first = RunTyped(testCase, 0x5A5A5A5A, true);
        TypedRun second = RunTyped(testCase, 0xA5A5A5A5, false);
        InterruptServiceEntry entry = first.Entry;
        second.Result.Should().Be(first.Result,
            "the typed implementation of {0} read machine state behind its declared Inputs",
            entry.Name);
        int differingOffset = FirstDifference(first.MemoryAfter, second.MemoryAfter, first.FrameBytes);
        differingOffset.Should().Be(-1,
            "the typed implementation of {0} accessed memory through machine state behind its "
            + "declared Inputs; the runs differ at offset 0x{1:X}",
            entry.Name, Math.Max(differingOffset, 0));
        foreach (RegisterField field in Fields.Where(field =>
                     entry.Contract.Registers.Writes.HasFlag(field.Bit))) {
            first.Outputs[field].Should().Be(run.Outputs[field],
                "the typed output of {0} mapped to {1} differs from the service's output",
                entry.Name, field.Name);
        }
        ushort flagMask = FrameFlagsOf(entry.Contract.Registers.Writes);
        (first.OutputFlags & flagMask).Should().Be(run.OutputFrameFlags & flagMask,
            "the typed output of {0} mapped to frame flags differs from the service's output",
            entry.Name);
    }

    private static TypedRun RunTyped(ServiceContractCase testCase, uint scrambleWord,
        bool scrambleFlag) {
        using ServiceContractMachine machine = new(testCase.NeedsEms, testCase.NeedsXms);
        Spice86DependencyInjection spice86 = machine.Spice86;
        (object target, InterruptServiceEntry entry, InterruptHandler? handler,
            ServiceSelector? selector) = ResolveTypedTarget(spice86, testCase);
        State state = spice86.Machine.CpuState;
        // Same prepared inputs as the first contract run.
        Random random = new(testCase.Vector * 131071 + testCase.SelectorValue * 131);
        RandomizeInputs(state, random);
        FillContractReads(state, selector, testCase.SelectorValue, entry.Contract);
        testCase.Setup?.Invoke(machine);
        SetSelector(state, selector, testCase.SelectorValue);
        if (testCase.Al != InterruptServiceAttribute.NoAl) {
            state.AL = (byte)testCase.Al;
        }
        if (entry.Implementation is not { } implementation) {
            throw new InvalidOperationException($"{testCase}: no typed implementation to invoke");
        }
        object?[] arguments = entry.Inputs
            .Select((input, index) => ArgumentOf(entry, target, state, input,
                implementation.GetParameters()[index].ParameterType))
            .ToArray();
        Scramble(state, scrambleWord, scrambleFlag);
        // The same invocation shape as CSharpOverrideHelper.ServiceCallCore.
        state.InterruptFlag = false;
        spice86.Machine.Stack.PushInterruptFrame(new SegmentedAddress(0xF000, 0x0100));
        // The typed invocation shape calls the entry hook unconditionally, like
        // ServiceCallRunner.ServiceCallCore, so the DOS int 21 handler always saves the
        // caller's DS and ES in the 4 bytes below the frame: call-mechanism bytes.
        int savedSegmentBytes = handler is DosInt21Handler ? 4 : 0;
        HashSet<int> frameBytes = new();
        for (int i = -savedSegmentBytes; i < Stack.InterruptFrameSize; i++) {
            frameBytes.Add((int)MemoryUtils.ToPhysicalAddress(state.SS, (ushort)(state.SP + i)));
        }
        handler?.OnInterruptEntry();
        object? result = implementation.Invoke(target, arguments);
        ApplyOutputs(state, entry, result);
        IReadOnlyDictionary<RegisterField, uint> outputs = SnapshotRegisters(state);
        ushort outputFlags = state.Flags.FlagRegister16;
        spice86.Machine.Stack.Pop16();
        spice86.Machine.Stack.Pop16();
        spice86.Machine.Stack.Pop16();
        return new TypedRun(entry, result, outputs, outputFlags,
            SnapshotMemory(spice86.Machine.Memory), frameBytes);
    }

    /// <summary>The object generated code invokes the implementation on: the vector's handler, or the
    /// callback runnable's target instance.</summary>
    private static (object Target, InterruptServiceEntry Entry, InterruptHandler? Handler,
        ServiceSelector? Selector) ResolveTypedTarget(Spice86DependencyInjection spice86,
        ServiceContractCase testCase) {
        if (testCase.CallbackNumber is { } callbackNumber) {
            Callback? registered = spice86.Machine.CallbackHandler.AllRunnables
                .OfType<Callback>().FirstOrDefault(runnable => runnable.Index == callbackNumber)
                ?? throw new InvalidOperationException(
                    $"No callback registered for number 0x{callbackNumber:X3}");
            InterruptServiceEntry callbackEntry = HardwareInterruptSetup.ServiceEntryOf(registered.Runnable)
                ?? throw new InvalidOperationException(
                    $"No service entry declared for callback 0x{callbackNumber:X3}");
            return (registered.Runnable.Target
                    ?? throw new InvalidOperationException(
                        $"callback 0x{callbackNumber:X3} has no instance to invoke"),
                callbackEntry, null, null);
        }
        if (!spice86.Machine.InstalledInterruptHandlers.Handlers.TryGetValue(testCase.Vector,
                out IInterruptHandler? handler)) {
            throw new InvalidOperationException(
                $"No handler installed on vector 0x{testCase.Vector:X2}");
        }
        InterruptServiceEntry? entry = EntryOf(handler, testCase.SelectorValue)
            ?? throw new InvalidOperationException(
                $"No service entry declared for {testCase}");
        if (testCase.Al != InterruptServiceAttribute.NoAl) {
            entry = entry.Variants.FirstOrDefault(variant => variant.Al == testCase.Al)
                ?? throw new InvalidOperationException(
                    $"No AL=0x{testCase.Al:X2} variant declared for {testCase}");
        }
        return (handler, entry, handler as InterruptHandler, SelectorOf(handler));
    }

    /// <summary>The value a generated typed call passes for the <paramref name="input"/> binding,
    /// read from the prepared <paramref name="state"/>.</summary>
    private static object? ArgumentOf(InterruptServiceEntry entry, object target, State state,
        CpuValues input, Type parameterType) {
        if (input == (CpuValues.Ds | CpuValues.Dx)
            && entry.StringArgument is not ServiceStringArgument.None) {
            if (target.GetType().GetProperty("StringDecoder")?.GetValue(target)
                is not DosStringDecoder decoder) {
                throw new InvalidOperationException(
                    $"{entry.Name}: a string argument needs a StringDecoder on the handler");
            }
            return decoder.GetDosString(state.DS, state.DX,
                (char)(entry.StringArgument.Terminator() ?? 0));
        }
        if (parameterType == typeof(bool)) {
            return RawValueOf(state, input) != 0;
        }
        uint raw = RawValueOf(state, input);
        if (parameterType.IsEnum) {
            return Enum.ToObject(parameterType, raw);
        }
        return Convert.ChangeType(raw, parameterType);
    }

    /// <summary>The register or flag value <paramref name="mask"/> covers in
    /// <paramref name="state"/> (0 or 1 for a flag). The byte index of a
    /// <see cref="RegisterField"/> inside its 32-bit register is its bit index modulo four:
    /// the <see cref="CpuValues"/> layout gives each register four consecutive bits, one
    /// per byte.</summary>
    private static uint RawValueOf(State state, CpuValues mask) {
        uint value = 0;
        bool found = false;
        int firstByte = BitOperations.TrailingZeroCount((ulong)mask) % 4;
        foreach (RegisterField field in Fields) {
            if (field.Bit >= CpuValues.Es) {
                if (mask.HasFlag(field.Bit)) {
                    return field.Get(state);
                }
                continue;
            }
            if ((mask & field.Bit) == field.Bit) {
                int byteIndex = BitOperations.TrailingZeroCount((ulong)field.Bit) % 4 - firstByte;
                value |= field.Get(state) << (byteIndex * 8);
                found = true;
            }
        }
        if (found) {
            return value;
        }
        foreach ((CpuValues bit, ushort flagMask, _) in FlagFields) {
            if (mask.HasFlag(bit)) {
                return (uint)((state.Flags.FlagRegister16 & flagMask) != 0 ? 1 : 0);
            }
        }
        throw new InvalidOperationException($"no state value for input mask {mask}");
    }

    /// <summary>Writes the typed result of the invocation into the registers and flags its
    /// contract declares, the way the printed call assigns <c>Results</c> (flags through the
    /// stacked frame end in <see cref="Flags.FlagRegister16"/> the same way).</summary>
    private static void ApplyOutputs(State state, InterruptServiceEntry entry, object? result) {
        IReadOnlyList<TypedParameter> outputs = ServiceCallSignature.Outputs(entry.Contract);
        for (int i = 0; i < outputs.Count; i++) {
            if ((result is ITuple tuple ? tuple[i] : result) is { } item) {
                SetRawValue(state, outputs[i].Mask, item);
            }
        }
    }

    private static void SetRawValue(State state, CpuValues mask, object value) {
        uint raw = value is bool flag ? (uint)(flag ? 1 : 0) : Convert.ToUInt32(value);
        bool found = false;
        int firstByte = BitOperations.TrailingZeroCount((ulong)mask) % 4;
        foreach (RegisterField field in Fields) {
            if (field.Bit >= CpuValues.Es) {
                if (mask.HasFlag(field.Bit)) {
                    field.Set(state, raw);
                    return;
                }
                continue;
            }
            if ((mask & field.Bit) == field.Bit) {
                int byteIndex = BitOperations.TrailingZeroCount((ulong)field.Bit) % 4 - firstByte;
                field.Set(state, raw >> (byteIndex * 8));
                found = true;
            }
        }
        if (found) {
            return;
        }
        foreach ((CpuValues bit, _, Action<State, bool> set) in FlagFields) {
            if (mask.HasFlag(bit)) {
                set(state, Convert.ToBoolean(value));
                return;
            }
        }
        throw new InvalidOperationException($"no state value for output mask {mask}");
    }

    /// <summary>Overwrites every register and flag with the run's pattern - the declared inputs
    /// included: where a typed call runs in generated code those registers are stale, so an
    /// implementation that still reads them must produce different results. SS:SP and CS keep
    /// their prepared values so the stack frame and flow stay valid.</summary>
    private static void Scramble(State state, uint word, bool flagValue) {
        foreach (RegisterField field in Fields) {
            if (field.Bit is CpuValues.Ss or CpuValues.Cs or CpuValues.Sp) {
                continue;
            }
            field.Set(state, word);
        }
        foreach ((_, _, Action<State, bool> set) in FlagFields) {
            set(state, flagValue);
        }
    }
}
