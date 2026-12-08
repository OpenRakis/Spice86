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
    private readonly IFunctionHandlerProvider _functionHandlerProvider;
    private readonly Func<SegmentedAddress, Func<int, Action>?> _searchFunctionOverride;
    private readonly Func<string, UnrecoverableException> _failAsUntested;
    private readonly Action<Func<int, Action>, Action> _executeCall;
    private readonly Action _exit;
    private readonly Dictionary<(SegmentedAddress ExpectedReturn, Func<int, Action>? Target), CallLanding[]> _callLandings = new();
    private readonly HashSet<(SegmentedAddress, SegmentedAddress)> _warnedNestedOverrideCalls = new();

    public GeneratedCallRunner(State state, ILogger logger, IFunctionHandlerProvider functionHandlerProvider,
        Func<SegmentedAddress, Func<int, Action>?> searchFunctionOverride,
        Func<string, UnrecoverableException> failAsUntested, Action<Func<int, Action>, Action> executeCall, Action exit) {
        _state = state;
        _logger = logger;
        _functionHandlerProvider = functionHandlerProvider;
        _searchFunctionOverride = searchFunctionOverride;
        _failAsUntested = failAsUntested;
        _executeCall = executeCall;
        _exit = exit;
    }

    internal State State => _state;

    internal ILogger Logger => _logger;

    internal void Exit() => _exit();

    internal Func<int, Action>? SearchFunctionOverride(SegmentedAddress address) => _searchFunctionOverride(address);

    internal UnrecoverableException FailAsUntested(string message) => _failAsUntested(message);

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
        ushort targetCs, Func<int, Action> function, Action action, SegmentedAddress[] redirectedReturns, bool interruptCall,
        bool observedTransfersOnly) {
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
        Func<int, Action>? landingTarget = interruptCall ? null : function;
        CallLanding[] landings = observedTransfersOnly ? _callLandings.GetValueOrDefault((expectedReturn, landingTarget), []) : [];
        CSharpCallChainCaller caller = new(this, expectedReturn, expectedStackAddress, redirectedReturns,
            observedTransfersOnly, landings);
        _functionHandlerProvider.FunctionHandlerInUse.RunOverrideChain(caller, null);
        return caller.EndedAtRedirectedReturn;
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
