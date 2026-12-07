namespace Spice86.Core.Emulator.ReverseEngineer;

using Microsoft.Extensions.Logging;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.Exceptions;
using Spice86.Core.Emulator.Function;
using Spice86.Shared.Emulator.Errors;
using Spice86.Shared.Emulator.Memory;

/// <summary>
/// The untyped generated-call dispatch of <see cref="CSharpOverrideHelper"/>: runs a call's override
/// chain or observed landings and consumes unwinds that land on an accepted return.
/// </summary>
internal sealed class GeneratedCallRunner {
    private readonly State _state;
    private readonly ILogger _logger;
    private readonly Func<FunctionHandler> _functionHandlerInUse;
    private readonly Func<bool> _observedTransfersOnly;
    private readonly Func<SegmentedAddress, Func<int, Action>?> _searchFunctionOverride;
    private readonly Func<string, UnrecoverableException> _failAsUntested;
    private readonly Action<Func<int, Action>, Action> _executeCall;
    private readonly Action _exit;
    private readonly Dictionary<(SegmentedAddress ExpectedReturn, Func<int, Action>? Target), CallLanding[]> _callLandings = new();
    private readonly HashSet<(SegmentedAddress, SegmentedAddress)> _warnedNestedOverrideCalls = new();

    public GeneratedCallRunner(State state, ILogger logger, Func<FunctionHandler> functionHandlerInUse,
        Func<bool> observedTransfersOnly, Func<SegmentedAddress, Func<int, Action>?> searchFunctionOverride,
        Func<string, UnrecoverableException> failAsUntested, Action<Func<int, Action>, Action> executeCall, Action exit) {
        _state = state;
        _logger = logger;
        _functionHandlerInUse = functionHandlerInUse;
        _observedTransfersOnly = observedTransfersOnly;
        _searchFunctionOverride = searchFunctionOverride;
        _failAsUntested = failAsUntested;
        _executeCall = executeCall;
        _exit = exit;
    }

    internal State State => _state;

    internal ILogger Logger => _logger;

    internal void Exit() => _exit();

    public void DefineCallLandings(SegmentedAddress expectedReturn, Func<int, Action>?[] targets, params CallLanding[] landings) {
        foreach (Func<int, Action>? target in targets) {
            _callLandings[(expectedReturn, target)] = landings;
        }
    }

    /// <summary>
    /// Runs a call dispatch and its override chain, then tells whether the call ended at one of
    /// <paramref name="redirectedReturns"/> (<c>true</c>) or at the expected return address
    /// (<c>false</c>).
    /// </summary>
    public bool ExecuteCallEnsuringSameStack(ushort expectedReturnCs, ushort expectedReturnIp,
        ushort targetCs, Func<int, Action> function, Action action, SegmentedAddress[] redirectedReturns, bool interruptCall) {
        uint expectedStackAddress = _state.StackPhysicalAddress;
        // CS is set to the callee's segment for the duration of the call: this is the segment the emulated
        // CPU runs in while inside the callee, so reads of CS (e.g. a "push CS" idiom) observe the right value.
        // For near calls targetCs equals expectedReturnCs so CS is unchanged. IP is set to the expected return
        // offset as a fallback for the chain below; generated code never reads State.IP mid-call
        // (CheckExternalEvents takes the offset explicitly), and the callee's return action overwrites CS:IP
        // with the actual return address before the chain runs.
        _state.CS = targetCs;
        _state.IP = expectedReturnIp;
        SegmentedAddress expectedReturn = new SegmentedAddress(expectedReturnCs, expectedReturnIp);
        ExecuteCallConsumingUnwindTo(function, action, expectedReturn, expectedStackAddress, redirectedReturns);
        CSharpCallChainCaller caller = new(this, expectedReturn, expectedStackAddress, redirectedReturns);
        if (!_observedTransfersOnly()) {
            _functionHandlerInUse().RunOverrideChain(caller, null);
            return caller.EndedAtRedirectedReturn;
        }
        Func<int, Action>? landingTarget = interruptCall ? null : function;
        return RunObservedLandingChain(caller, expectedReturn,
            _callLandings.GetValueOrDefault((expectedReturn, landingTarget), []));
    }

    /// <summary>
    /// The generated calls' landing dispatch: where the override chain runs whatever override is
    /// registered at a mid-call landing, this loop runs only the entries <paramref name="landings"/>
    /// arms - the landings discovery observed for this call. Landing on an address another override
    /// is registered at but the call never observed fails as untested; a landing with no override at
    /// all unwinds exactly like the chain does.
    /// </summary>
    private bool RunObservedLandingChain(CSharpCallChainCaller caller, SegmentedAddress expectedReturn,
        CallLanding[] landings) {
        while (true) {
            if (!_state.IsRunning) {
                caller.OnMachineStopped();
                return caller.EndedAtRedirectedReturn;
            }
            SegmentedAddress landedAddress = _state.IpSegmentedAddress;
            if (landedAddress == expectedReturn
                || caller.AcceptsRedirectedReturn(landedAddress, _state.StackPhysicalAddress)) {
                return caller.EndedAtRedirectedReturn;
            }
            CallLanding? landing = null;
            foreach (CallLanding candidate in landings) {
                if (candidate.Address == landedAddress) {
                    landing = candidate;
                    break;
                }
            }
            if (landing is { } armed) {
                caller.RunLanding(armed);
                continue;
            }
            if (_searchFunctionOverride(landedAddress) is not null) {
                throw _failAsUntested(
                    $"The call expecting to return to {expectedReturn} landed at {landedAddress}, which discovery did not observe it landing on");
            }
            throw new CallStackUnwindException(landedAddress,
                $"The call expecting to return to {expectedReturn} transferred control to {landedAddress} " +
                $"but there is no C# override at {landedAddress} and it is not the call's expected return address. " +
                "Refusing to fall back to the interpreter.");
        }
    }

    /// <summary>
    /// Runs a dispatch started by a call and consumes an unwind that landed on the call's expected return
    /// address, which is how code that unwinds its own call stack frame returns. Any other unwind is not
    /// this call's return, so it keeps propagating towards the frame that can interpret it.
    /// </summary>
    /// <param name="function">Starting point of the dispatch in the jump dispatcher.</param>
    /// <param name="action">Dispatch to run.</param>
    /// <param name="expectedReturn">Address the call that started the dispatch expects to return to.</param>
    /// <param name="expectedStackAddress">Physical stack address before the call's pushes.</param>
    /// <param name="redirectedReturns">Other addresses the call accepts as its return.</param>
    internal void ExecuteCallConsumingUnwindTo(Func<int, Action> function, Action action, SegmentedAddress expectedReturn,
        uint expectedStackAddress, SegmentedAddress[] redirectedReturns) {
        try {
            _executeCall(function, action);
        } catch (CallStackUnwindException exception) when (IsAcceptedUnwindTarget(exception.Target, expectedReturn, expectedStackAddress, redirectedReturns)) {
            // The unwound code already left CS:IP at an accepted return address, so the validation loop
            // of the surrounding call sees it and does not run.
        }
    }

    private bool IsAcceptedUnwindTarget(SegmentedAddress target, SegmentedAddress expectedReturn,
        uint expectedStackAddress, SegmentedAddress[] redirectedReturns) {
        if (target == expectedReturn) {
            return true;
        }
        return CSharpCallChainCaller.IsRedirectedReturn(redirectedReturns, target, _state.StackPhysicalAddress, expectedStackAddress);
    }

    /// <summary>
    /// Logs a nested override call: once at warning level per (expected return, landing) pair of this
    /// helper, then at debug level, since each occurrence grows the C# stack once more.
    /// </summary>
    internal void LogNestedOverrideCall(SegmentedAddress expectedReturn, SegmentedAddress actualReturn,
        uint expectedStackAddress, uint actualStackAddress, string? functionName) {
        if (_warnedNestedOverrideCalls.Add((expectedReturn, actualReturn))) {
            if (_logger.IsEnabled(LogLevel.Warning)) {
                _logger.LogWarning(
                    "The call expecting to return to {ExpectedReturn} continued at {ActualReturn} (stack {ActualStackAddress}, before the call {ExpectedStackAddress}). Running {FunctionName} inside the call: the C# stack grows each time this happens. Logged once per call and target.",
                    expectedReturn, actualReturn, actualStackAddress, expectedStackAddress, functionName);
            }
        } else if (_logger.IsEnabled(LogLevel.Debug)) {
            _logger.LogDebug(
                "The call expecting to return to {ExpectedReturn} continued at {ActualReturn} again. Running {FunctionName} inside the call.",
                expectedReturn, actualReturn, functionName);
        }
    }
}
