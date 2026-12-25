namespace Spice86.Core.Emulator.Function;

using System.Text;

using Microsoft.Extensions.Logging;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.CPU.Exceptions;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.Mmu;
using Spice86.Shared.Emulator.Errors;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Utils;

/// <summary>
/// Handles function calls for the emulator machine.
/// </summary>
public class FunctionHandler {
    private const int MaxCallStackDepth = 1000;

    private readonly ILogger _loggerService;

    private readonly FunctionCallStack _callerStack = new();

    private readonly State _state;

    private readonly IMemory _memory;

    private readonly FunctionCatalogue _functionCatalogue;

    /// <summary>
    /// Initializes a new instance of the <see cref="FunctionHandler"/> class.
    /// </summary>
    /// <param name="memory">The memory bus.</param>
    /// <param name="state">The CPU state.</param>
    /// <param name="functionCatalogue">List of all functions.</param>
    /// <param name="useCodeOverride">Whether or not to call overrides.</param>
    /// <param name="loggerService">The logger service implementation.</param>
    public FunctionHandler(
        IMemory memory,
        State state,
        FunctionCatalogue functionCatalogue,
        bool useCodeOverride,
        ILogger loggerService) {
        _memory = memory;
        _state = state;
        _loggerService = loggerService;
        _functionCatalogue = functionCatalogue;
        UseCodeOverride = useCodeOverride;
    }


    /// <summary>
    /// Calls an interrupt handler.
    /// </summary>
    /// <param name="entryAddress">The address of the entry point.</param>
    /// <param name="expectedReturnAddress">The expected address of return.</param>
    /// <param name="call">Instruction that initiated the call.</param>
    /// <param name="vectorNumber">The vector number of the interrupt handler.</param>
    public void ICall(SegmentedAddress entryAddress, SegmentedAddress expectedReturnAddress, CfgInstruction? call, byte vectorNumber) {
        Call(CallType.INTERRUPT, entryAddress, expectedReturnAddress, call, $"interrupt_handler_{ConvertUtils.ToHex(vectorNumber)}");
    }

    /// <summary>
    /// Calls a function
    /// </summary>
    /// <param name="callType">The type of the call.</param>
    /// <param name="entryAddress">The address of the entry point.</param>
    /// <param name="expectedReturnAddress">The expected address of return.</param>
    /// <param name="call">Instruction that initiated the call.</param>
    public void Call(CallType callType, SegmentedAddress entryAddress, SegmentedAddress? expectedReturnAddress, CfgInstruction? call) {
        Call(callType, entryAddress, expectedReturnAddress, call, null);
    }

    /// <summary>
    /// Calls a function
    /// </summary>
    /// <param name="callType">The type of the call.</param>
    /// <param name="entryAddress">The address of the entry point.</param>
    /// <param name="expectedReturnAddress">The expected address of return.</param>
    /// <param name="call">Instruction that initiated the call.</param>
    /// <param name="name">Name to give to the function.</param>
    public void Call(CallType callType, SegmentedAddress entryAddress, SegmentedAddress? expectedReturnAddress, CfgInstruction? call, string? name) {
        FunctionInformation currentFunction = _functionCatalogue.GetOrCreateFunctionInformation(entryAddress, name);
        if (UseCodeOverride && currentFunction.FunctionOverride is not null) {
            OverrideUntilControlReturnsToInterpreter(currentFunction, expectedReturnAddress);
            // No need to register the function call, no associated ret was executed.
            return;
        }
        FunctionInformation? callerInfo = _functionCatalogue.GetFunctionInformation(CurrentFunctionCall);
        FunctionCall currentFunctionCall = new(callType, entryAddress, expectedReturnAddress, CurrentStackAddress, call);
        _callerStack.Push(currentFunctionCall);
        if (_callerStack.Count > MaxCallStackDepth) {
            _loggerService.LogWarning(
                "CALL STACK DEPTH EXCEEDED {MaxDepth}! Something is very wrong with the emulated code. Function tracking will be reset. Further returns may be flagged as misaligned.",
                MaxCallStackDepth);
            _callerStack.Clear();
        }
        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("{Depth} Calling {CurrentFunction} from {Caller}", _callerStack.Count, currentFunction, callerInfo);
        }

        currentFunction.Enter(callerInfo);
    }

    /// <summary>
    /// Returns a string representation of the call stack.
    /// </summary>
    /// <returns>A string representation of the call stack.</returns>
    public string DumpCallStack() {
        StringBuilder res = new();
        foreach (FunctionCall functionCall in _callerStack.FromTopToBottom) {
            SegmentedAddress? returnAddress = functionCall.ExpectedReturnAddress;
            FunctionInformation? functionInformation = _functionCatalogue.GetFunctionInformation(functionCall);
            res.Append(" - ");
            res.Append(functionInformation);
            res.Append(" expected to return to address ");
            res.Append(returnAddress);
            res.Append('\n');
        }

        return res.ToString();
    }

    /// <summary>
    /// Returns the return address of the specified call type from the machine stack without removing it.
    /// </summary>
    /// <param name="returnCallType">The type of the return call.</param>
    /// <returns>The return address of the specified call type from the machine stack without removing it.</returns>
    public SegmentedAddress? PeekReturnAddressOnMachineStack(CallType returnCallType) {
        return PeekReturnAddressOnMachineStack(returnCallType, CurrentStackAddress);
    }

    /// <summary>
    /// Returns the return address of the specified call type from the machine stack at the specified address without removing it.
    /// Reads the bytes a return reads there: offsets wrap at the end of the stack segment. Does not check
    /// the segment limit, so it raises no CPU fault where the return would.
    /// </summary>
    /// <param name="returnCallType">The calling convention.</param>
    /// <param name="stackAddress">The address of the top of the stack.</param>
    /// <returns>The return address of the specified call type from the machine stack at the specified address without removing it.</returns>
    public SegmentedAddress? PeekReturnAddressOnMachineStack(CallType returnCallType, SegmentedAddress stackAddress) {
        IMemory memory = _memory;
        // for NEAR32 and FAR32, return address is 4 bytes but in real mode we only care about the first 2
        return returnCallType switch {
            CallType.NEAR16 => new SegmentedAddress(_state.CS, memory.UInt16.ReadSegmented(stackAddress.Segment, stackAddress.Offset)),
            CallType.NEAR32 => new SegmentedAddress(_state.CS, (ushort)memory.UInt32.ReadSegmented(stackAddress.Segment, stackAddress.Offset)),
            CallType.FAR16 or CallType.INTERRUPT or CallType.EXTERNAL_INTERRUPT => memory.SegmentedAddress16.ReadSegmented(stackAddress.Segment, stackAddress.Offset),
            CallType.FAR32 or CallType.INTERRUPT32 => memory.SegmentedAddress32.ReadSegmented(stackAddress.Segment, stackAddress.Offset).ToSegmentedAddress(),
            CallType.MACHINE => null,
            _ => throw new ArgumentOutOfRangeException(nameof(returnCallType), returnCallType, "Unknown CallType")
        };
    }

    /// <summary>
    /// Returns the return address of the current function from the machine stack without removing it.
    /// </summary>
    /// <returns>The return address of the current function from the machine stack without removing it.</returns>
    public SegmentedAddress? PeekReturnAddressOnMachineStackForCurrentFunction() {
        FunctionCall? currentFunctionCall = CurrentFunctionCall;
        return currentFunctionCall == null ? null : PeekReturnAddressOnMachineStack(currentFunctionCall.Value.CallType);
    }

    public string PeekReturn() => SegmentedAddress.ToString(PeekReturnAddressOnMachineStackForCurrentFunction());

    /// <summary>
    /// Returns from a call.
    /// </summary>
    /// <param name="returnCallType">The calling convention.</param>
    /// <param name="ret">The instruction that initiated this return.</param>
    /// <exception cref="CpuStackSegmentFaultException">The return frame is not inside the stack segment. The
    /// return faults the same way, so no tracked call has returned.</exception>
    public void Ret(CallType returnCallType, CfgInstruction? ret) {
        FunctionCall? currentFunctionCallOrNull = CurrentFunctionCall;
        if (currentFunctionCallOrNull == null) {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning("Returning but no call was done before!!. Instruction is {Instruction}", ret);
            }
            if (TryReadReturnAddress(returnCallType, out SegmentedAddress? jumpTarget)) {
                RecordReturnJump(ret, jumpTarget);
            }
            return;
        }
        FunctionCall currentFunctionCall = currentFunctionCallOrNull.Value;
        if (returnCallType == CallType.MACHINE) {
            _callerStack.TryPop(out currentFunctionCall);
            if (currentFunctionCall.CallType != returnCallType) {
                _loggerService.LogWarning("Exiting machine entry point but current function does not seem to be entry point.");
            }
            return;
        }

        if (!TryReadReturnAddress(returnCallType, out SegmentedAddress? actualReturnAddress)) {
            return;
        }
        if (actualReturnAddress != null && actualReturnAddress.Equals(currentFunctionCall.ExpectedReturnAddress)) {
            SetCorrespondingCall(ret, currentFunctionCall.Initiator, InstructionSuccessorType.CallToReturn);
            HandleReturn(returnCallType, currentFunctionCall, true, true, actualReturnAddress);
            _callerStack.TryPop(out _);
            LogVerboseReturn(returnCallType, currentFunctionCall);
            return;
        }

        FunctionCallStackMatch? stackMatch = _callerStack.FindStackMatch(CurrentStackAddress);
        if (stackMatch is { } foundByStack) {
            FunctionCall matchedCall = foundByStack.FunctionCall;
            // A fault frame pushes the faulting instruction as its expected return, so the return
            // landing on the initiator's next-in-memory address is still an aligned continuation.
            bool stackMatchedAligned = actualReturnAddress != null &&
                (actualReturnAddress.Equals(matchedCall.ExpectedReturnAddress) ||
                 actualReturnAddress.Equals(matchedCall.Initiator?.NextInMemoryAddress32.ToSegmentedAddress()));
            SetCorrespondingCall(ret, matchedCall.Initiator,
                stackMatchedAligned ? InstructionSuccessorType.CallToReturn : InstructionSuccessorType.CallToRedirectedReturn);
            if (!stackMatchedAligned && actualReturnAddress != null && _loggerService.IsEnabled(LogLevel.Debug)) {
                _loggerService.LogDebug(
                    "Redirected return of the call expecting {ExpectedReturn} to {ActualReturn}: the stack matched the call's frame",
                    matchedCall.ExpectedReturnAddress, actualReturnAddress);
            }
            HandleReturn(returnCallType, matchedCall, stackMatchedAligned, false, actualReturnAddress);
            _callerStack.PopThrough(foundByStack);
            LogVerboseReturn(returnCallType, matchedCall);
            return;
        }

        FunctionCallStackMatch? returnMatch = _callerStack.FindReturnMatch(actualReturnAddress, CurrentStackAddress);
        if (returnMatch is { } deeperMatch) {
            SetCorrespondingCall(ret, currentFunctionCall.Initiator, InstructionSuccessorType.CallToMisalignedReturn);
            HandleReturn(returnCallType, currentFunctionCall, false, true, actualReturnAddress);
            _callerStack.PopThrough(deeperMatch);
            LogVerboseReturn(returnCallType, currentFunctionCall);
            return;
        }

        RecordReturnJump(ret, actualReturnAddress);
        HandleReturn(returnCallType, currentFunctionCall, false, true, actualReturnAddress);
        LogVerboseReturn(returnCallType, currentFunctionCall);
    }

    /// <summary>
    /// Reads the return address with the checks of the return instruction, in the same order, so that a return that
    /// faults changes no tracking. A frame outside the stack segment faults here as it does in the instruction.
    /// </summary>
    /// <returns>False when the instruction will fault because EIP is above the code segment limit.</returns>
    private bool TryReadReturnAddress(CallType returnCallType, out SegmentedAddress? returnAddress) {
        ushort ss = _state.SS;
        ushort sp = _state.SP;
        returnAddress = null;
        if (returnCallType is CallType.NEAR32 or CallType.FAR32 or CallType.INTERRUPT32
            && _memory.UInt32[ss, sp, SegmentAccessKind.Stack] > ushort.MaxValue) {
            return false;
        }
        switch (returnCallType) {
            case CallType.NEAR16:
            case CallType.NEAR32:
                returnAddress = new SegmentedAddress(_state.CS, _memory.UInt16[ss, sp, SegmentAccessKind.Stack]);
                break;
            case CallType.FAR16:
                returnAddress = _memory.SegmentedAddress16[ss, sp, SegmentAccessKind.Stack];
                break;
            case CallType.FAR32:
                returnAddress = _memory.SegmentedAddress32[ss, sp, SegmentAccessKind.Stack].ToSegmentedAddress();
                break;
            case CallType.INTERRUPT:
            case CallType.EXTERNAL_INTERRUPT:
                // iret pops IP, CS and FLAGS one by one, so the frame can wrap between them.
                returnAddress = new SegmentedAddress(
                    _memory.UInt16[ss, (ushort)(sp + 2), SegmentAccessKind.Stack], _memory.UInt16[ss, sp, SegmentAccessKind.Stack]);
                _ = _memory.UInt16[ss, (ushort)(sp + 4), SegmentAccessKind.Stack];
                break;
            case CallType.INTERRUPT32:
                returnAddress = _memory.SegmentedAddress32[ss, sp, SegmentAccessKind.Stack].ToSegmentedAddress();
                _ = _memory.UInt32[ss, (ushort)(sp + 8), SegmentAccessKind.Stack];
                break;
            case CallType.MACHINE:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(returnCallType), returnCallType, "Unknown CallType");
        }
        return true;
    }

    private static void SetCorrespondingCall(CfgInstruction? ret, CfgInstruction? call, InstructionSuccessorType type) {
        if (ret is not null && ret.IsReturn) {
            ret.CurrentCorrespondingCall = call is null ? null : new CorrespondingCall(call, type);
        }
    }

    private static void RecordReturnJump(CfgInstruction? ret, SegmentedAddress? target) {
        if (ret is not null && ret.IsReturn) {
            ret.CurrentCorrespondingCall = null;
            if (target is not null) {
                ret.ReturnJumpTargets.Add(target.Value);
            }
        }
    }

    private void LogVerboseReturn(CallType returnCallType, FunctionCall currentFunctionCall) {
        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            FunctionInformation? currentFunctionInformation = _functionCatalogue.GetFunctionInformation(currentFunctionCall);
            _loggerService.LogTrace("Returning from function {From} to function {To} ({TargetAddress})",
                currentFunctionInformation,
                _functionCatalogue.GetFunctionInformation(CurrentFunctionCall),
                PeekReturnAddressOnMachineStack(returnCallType));
        }
    }

    /// <summary>
    /// Runs the entered override and every override its control transfer lands on, then hands control back
    /// to the interpreter. A permissive override, which is every override registered by hand, ends its
    /// activation unconditionally: the interpreter continues at the CS:IP its action left, including the
    /// override's own address. A strict override, which generated code registers through
    /// <see cref="FunctionInformation.ForbidsInterpreterFallback"/>, owns the complete control flow of its
    /// code, so <see cref="RunOverrideChain"/> keeps dispatching until control reaches the call's expected
    /// return address. A stopped machine ends the dispatch, and a non-matching unwind, or an unwind with no
    /// expected return address, propagates.
    /// </summary>
    /// <param name="initialFunction">The override the call itself entered.</param>
    /// <param name="expectedReturnAddress">Return address of the call, or null when the call defines none.</param>
    /// <exception cref="CallStackUnwindException">A strict override transferred control to an address with
    /// no override that is not the call's expected return address, so continuing would fall back to the
    /// interpreter.</exception>
    private void OverrideUntilControlReturnsToInterpreter(FunctionInformation initialFunction,
        SegmentedAddress? expectedReturnAddress) {
        InterpreterChainCaller caller = new(expectedReturnAddress);
        if (caller.TryRunAtAddress(initialFunction.Address, initialFunction) == OverrideChainStepResult.CallEnded) {
            return;
        }
        RunOverrideChain(caller, initialFunction);
    }

    /// <summary>
    /// Runs overrides and detours until the call ends or the machine stops.
    /// </summary>
    /// <param name="caller">The code waiting for the chain.</param>
    /// <param name="lastRunOverride">The override whose activation started the chain, or null when the
    /// caller's own C# code did.</param>
    /// <exception cref="CallStackUnwindException">The call cannot return or run code at the current address.</exception>
    internal void RunOverrideChain(IOverrideChainCaller caller, FunctionInformation? lastRunOverride) {
        while (true) {
            if (!_state.IsRunning) {
                caller.OnMachineStopped();
                return;
            }
            SegmentedAddress currentAddress = _state.IpSegmentedAddress;
            bool atExpectedReturn = caller.ExpectedReturnAddress is { } expectedReturn && currentAddress == expectedReturn;
            if (atExpectedReturn) {
                return;
            }
            if (caller.AcceptsRedirectedReturn(currentAddress, _state.StackPhysicalAddress)) {
                return;
            }
            FunctionInformation? registered = FindOverride(currentAddress);
            OverrideChainStepResult result = caller.TryRunAtAddress(currentAddress, registered);
            if (result == OverrideChainStepResult.CallEnded) {
                return;
            }
            if (result == OverrideChainStepResult.Ran) {
                lastRunOverride = registered ?? lastRunOverride;
                continue;
            }
            string origin = lastRunOverride is null
                ? $"The call expecting to return to {caller.ExpectedReturnAddress}"
                : $"Override of {lastRunOverride}";
            throw new CallStackUnwindException(currentAddress,
                $"{origin} transferred control to {currentAddress} but there is no C# override at {currentAddress} " +
                "and it is not the call's expected return address. Refusing to fall back to the interpreter.");
        }
    }

    private FunctionInformation? FindOverride(SegmentedAddress address) {
        if (_functionCatalogue.FunctionInformations.TryGetValue(address, out FunctionInformation? function) &&
            function.HasOverride) {
            return function;
        }

        return null;
    }

    /// <summary>
    /// Gets or sets whether we call the C# override or the original machine code.
    /// </summary>
    public bool UseCodeOverride { get; set; }

    private void HandleReturn(CallType returnCallType, FunctionCall currentFunctionCall, bool returnAddressAlignedWithCallStack, bool warnWhenUnaligned, SegmentedAddress? actualReturnAddress) {
        FunctionInformation? currentFunctionInformation = _functionCatalogue.GetFunctionInformation(currentFunctionCall);
        // Do not register functions when they are overriden
        if (currentFunctionInformation != null && !UseOverride(currentFunctionInformation)) {
            FunctionReturn currentFunctionReturn = new FunctionReturn(returnCallType, _state.IpSegmentedAddress);
            SegmentedAddress? addressToRecord = actualReturnAddress;

            if (returnAddressAlignedWithCallStack) {
                currentFunctionInformation.AddReturn(currentFunctionReturn, addressToRecord);
            } else {
                if (warnWhenUnaligned && actualReturnAddress != null) {
                    LogUnalignedReturn(currentFunctionCall, currentFunctionInformation, returnCallType,
                        currentFunctionCall.ExpectedReturnAddress, actualReturnAddress.Value);
                }
                currentFunctionInformation.AddUnalignedReturn(currentFunctionReturn, addressToRecord);
            }
        }
    }

    private FunctionCall? CurrentFunctionCall {
        get => _callerStack.Current;
    }


    private SegmentedAddress CurrentStackAddress => new(_state.SS, _state.SP);

    private void LogUnalignedReturn(FunctionCall currentFunctionCall, FunctionInformation currentFunctionInformation,
        CallType returnCallType, SegmentedAddress? expectedReturnAddress,
        SegmentedAddress actualReturnAddress) {
        if (!_loggerService.IsEnabled(LogLevel.Warning)) {
            return;
        }

        FunctionReturn currentFunctionReturn = new FunctionReturn(returnCallType, _state.IpSegmentedAddress);
        if (currentFunctionInformation.UnalignedReturns.ContainsKey(currentFunctionReturn)) {
            return;
        }

        CallType callType = currentFunctionCall.CallType;
        SegmentedAddress stackAddressAfterCall = currentFunctionCall.StackAddressAfterCall;
        SegmentedAddress? returnAddressOnCallTimeStack =
            PeekReturnAddressOnMachineStack(callType, stackAddressAfterCall);
        SegmentedAddress currentStackAddress = CurrentStackAddress;
        string additionalInformation = Environment.NewLine;
        if (!currentStackAddress.Equals(stackAddressAfterCall)) {
            int delta = (int)Math.Abs(currentStackAddress.Linear - (long)stackAddressAfterCall.Linear);
            additionalInformation +=
                $"Stack is not pointing at the same address as it was at call time. Delta is {delta} bytes{Environment.NewLine}";
        }

        if (!Equals(expectedReturnAddress, returnAddressOnCallTimeStack)) {
            additionalInformation += "Return address on stack was modified";
        }

        _loggerService.LogWarning("""
                               PROGRAM IS NOT WELL BEHAVED SO CALL STACK COULD NOT BE TRACEABLE ANYMORE!
                               Current function {CurrentFunctionInformation} return instruction {CurrentFunctionReturn} will not go to the expected place:
                               - Expected return at {CallType} call time was {ExpectedReturnAddress} but return will go to {ActualReturnAddress}
                               - Return was stored on stack at address {StackAddressAfterCall} which contains {ReturnAddressOnCallTimeStack}
                               - Stack is now at address {CurrentStackAddress}
                               {AdditionalInformation}          
                               """,
            currentFunctionInformation.ToString(), currentFunctionReturn.ToString(),
            callType.ToString(), expectedReturnAddress?.ToString(), actualReturnAddress.ToString(),
            stackAddressAfterCall.ToString(), returnAddressOnCallTimeStack?.ToString(),
            currentStackAddress.ToString(),
            additionalInformation);
    }

    private bool UseOverride(FunctionInformation? functionInformation) {
        return UseCodeOverride && functionInformation != null && functionInformation.HasOverride;
    }

    /// <summary>The interpreter, which executed the call instruction and owns the continuation at the
    /// call's expected return address.</summary>
    private sealed class InterpreterChainCaller : IOverrideChainCaller {
        private readonly SegmentedAddress? _expectedReturnAddress;

        /// <summary>Creates the caller for a call that expects to return to <paramref name="expectedReturnAddress"/>.</summary>
        /// <param name="expectedReturnAddress">Return address of the call, or null when the call defines none.</param>
        public InterpreterChainCaller(SegmentedAddress? expectedReturnAddress) {
            _expectedReturnAddress = expectedReturnAddress;
        }

        /// <inheritdoc />
        public SegmentedAddress? ExpectedReturnAddress => _expectedReturnAddress;

        /// <inheritdoc />
        public bool AcceptsRedirectedReturn(SegmentedAddress currentAddress, uint stackPhysicalAddress) => false;

        /// <inheritdoc />
        public OverrideChainStepResult TryRunAtAddress(SegmentedAddress currentAddress, FunctionInformation? registeredOverride) {
            if (registeredOverride is not { FunctionOverride: { } functionOverride }) {
                return OverrideChainStepResult.NothingToRun;
            }
            return RunOverride(registeredOverride, functionOverride) ? OverrideChainStepResult.CallEnded : OverrideChainStepResult.Ran;
        }

        private bool RunOverride(FunctionInformation function, Func<int, Action> functionOverride) {
            try {
                Action? returnAction = functionOverride.Invoke(0);
                returnAction?.Invoke();
            } catch (CallStackUnwindException exception) when (_expectedReturnAddress is not null && exception.Target == _expectedReturnAddress.Value) {
                // An override that unwound the call stack back to the address this call was expected to
                // return to has completed the call: the interpreter continues at the unwind target.
                return true;
            }

            // A permissive override hands control back to the interpreter, a strict one keeps the chain.
            return !function.ForbidsInterpreterFallback;
        }

        /// <inheritdoc />
        public void OnMachineStopped() {
        }
    }
}