namespace Spice86.Core.Emulator.ReverseEngineer;

using Microsoft.Extensions.Logging;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.Exceptions;
using Spice86.Core.Emulator.Function;
using Spice86.Shared.Emulator.Errors;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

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
    private void ExecuteCallConsumingUnwindTo(Func<int, Action> function, Action action, SegmentedAddress expectedReturn,
        uint expectedStackAddress, SegmentedAddress[] redirectedReturns) {
        try {
            _executeCall(function, action);
        } catch (CallStackUnwindException exception) when (IsAcceptedUnwindTarget(exception.Target, expectedReturn, expectedStackAddress, redirectedReturns)) {
            // The unwound code already left CS:IP at an accepted return address, so the validation loop
            // of the surrounding call sees it and does not run.
        }
    }

    /// <summary>A landed address is an accepted redirected return of a call when it is listed in
    /// <paramref name="redirectedReturns"/> and the stack is back at or above its level before the
    /// call's pushes (at or above so <c>ret n</c>, which pops more than the frame, also counts).
    /// The runtime check is looser than discovery: discovery requires an exact stack match to
    /// record a redirected return, but generated code reads the stack pointer from the CPU state
    /// at landing time, so continuing at a listed address with a higher stack pointer does what
    /// the interpreter does. The address itself is always one discovery observed with an exact
    /// stack match.</summary>
    private static bool IsRedirectedReturn(SegmentedAddress[] redirectedReturns, SegmentedAddress landedAddress,
        uint stackPhysicalAddress, uint expectedStackAddress) =>
        stackPhysicalAddress >= expectedStackAddress && redirectedReturns.Contains(landedAddress);

    private bool IsAcceptedUnwindTarget(SegmentedAddress target, SegmentedAddress expectedReturn,
        uint expectedStackAddress, SegmentedAddress[] redirectedReturns) {
        if (target == expectedReturn) {
            return true;
        }
        return IsRedirectedReturn(redirectedReturns, target, _state.StackPhysicalAddress, expectedStackAddress);
    }

    /// <summary>
    /// Logs a nested override call: once at warning level per (expected return, landing) pair of this
    /// helper, then at debug level, since each occurrence grows the C# stack once more.
    /// </summary>
    private void LogNestedOverrideCall(SegmentedAddress expectedReturn, SegmentedAddress actualReturn,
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

    /// <summary>C# code that called <c>NearCall</c>, <c>FarCall</c> or <c>InterruptCall</c> and waits for
    /// the chain to come back to the address that call expects to return to.</summary>
    private sealed class CSharpCallChainCaller : IOverrideChainCaller {
        private readonly GeneratedCallRunner _runner;
        private readonly SegmentedAddress _expectedReturn;
        private readonly uint _expectedStackAddress;
        private readonly SegmentedAddress[] _redirectedReturns;
        private readonly bool _observedTransfersOnly;
        private readonly CallLanding[] _landings;

        /// <summary>Creates the caller waiting for a call that expects to return to
        /// <paramref name="expectedReturn"/>, started with the stack at <paramref name="expectedStackAddress"/>.</summary>
        /// <param name="runner">Runner that executed the call.</param>
        /// <param name="expectedReturn">Address the call expects to return to.</param>
        /// <param name="expectedStackAddress">Stack address before the call.</param>
        /// <param name="redirectedReturns">Other addresses the call accepts as its return.</param>
        /// <param name="observedTransfersOnly">Whether the call may only run landings discovery observed.</param>
        /// <param name="landings">Landings discovery observed for the call.</param>
        public CSharpCallChainCaller(GeneratedCallRunner runner, SegmentedAddress expectedReturn,
            uint expectedStackAddress, SegmentedAddress[] redirectedReturns,
            bool observedTransfersOnly, CallLanding[] landings) {
            _runner = runner;
            _expectedReturn = expectedReturn;
            _expectedStackAddress = expectedStackAddress;
            _redirectedReturns = redirectedReturns;
            _observedTransfersOnly = observedTransfersOnly;
            _landings = landings;
        }

        /// <summary>True when the chain ended at a redirected return address instead of the expected one.</summary>
        public bool EndedAtRedirectedReturn { get; private set; }

        /// <inheritdoc />
        public SegmentedAddress? ExpectedReturnAddress => _expectedReturn;

        /// <inheritdoc />
        public bool AcceptsRedirectedReturn(SegmentedAddress landedAddress, uint stackPhysicalAddress) {
            bool accepted = GeneratedCallRunner.IsRedirectedReturn(_redirectedReturns, landedAddress, stackPhysicalAddress, _expectedStackAddress);
            EndedAtRedirectedReturn |= accepted;
            return accepted;
        }

        /// <summary>Runs the code this call allows at <paramref name="landedAddress"/>. With observed
        /// transfers only, only the landings discovery observed for this call run; a landing on another
        /// registered override fails as untested, and a landing with no override leaves the shared chain
        /// to unwind.</summary>
        public LandingRun RunLanding(SegmentedAddress landedAddress, FunctionInformation? registeredOverride) {
            if (!_observedTransfersOnly) {
                if (registeredOverride is not { FunctionOverride: { } functionOverride }) {
                    return LandingRun.NothingToRun;
                }
                RunRegisteredOverride(registeredOverride, functionOverride);
                return LandingRun.Ran;
            }

            CallLanding? landing = null;
            foreach (CallLanding candidate in _landings) {
                if (candidate.Address == landedAddress) {
                    landing = candidate;
                    break;
                }
            }
            if (landing is { } armed) {
                RunArmedLanding(armed);
                return LandingRun.Ran;
            }
            if (_runner._searchFunctionOverride(landedAddress) is not null) {
                throw _runner._failAsUntested(
                    $"The call expecting to return to {_expectedReturn} landed at {landedAddress}, which discovery did not observe it landing on");
            }
            return LandingRun.NothingToRun;
        }

        private void RunRegisteredOverride(FunctionInformation function, Func<int, Action> functionOverride) {
            SegmentedAddress actualReturn = _runner._state.IpSegmentedAddress;
            uint actualStackAddress = _runner._state.StackPhysicalAddress;
            if (actualStackAddress < _expectedStackAddress) {
                if (_runner._logger.IsEnabled(LogLevel.Debug)) {
                    _runner._logger.LogDebug(
                        "The call expecting to return to {ExpectedReturn} continued at {ActualReturn} while the callee's frame was still on the stack (stack {ActualStackAddress}, before the call {ExpectedStackAddress}). Running {FunctionName} inside the call.",
                        _expectedReturn, actualReturn, actualStackAddress, _expectedStackAddress, function.Name);
                }
            } else {
                _runner.LogNestedOverrideCall(_expectedReturn, actualReturn, _expectedStackAddress,
                    actualStackAddress, function.Name);
            }

            // A consumed unwind leaves CS:IP at an accepted return address, so the next step of the chain ends it.
            _runner.ExecuteCallConsumingUnwindTo(functionOverride,
                () => functionOverride.Invoke(0).Invoke(), _expectedReturn, _expectedStackAddress, _redirectedReturns);
        }

        private void RunArmedLanding(CallLanding landing) {
            SegmentedAddress actualReturn = _runner._state.IpSegmentedAddress;
            uint actualStackAddress = _runner._state.StackPhysicalAddress;
            string? functionName = landing.Entry.Method.Name;
            if (actualStackAddress < _expectedStackAddress) {
                if (_runner._logger.IsEnabled(LogLevel.Debug)) {
                    _runner._logger.LogDebug(
                        "The call expecting to return to {ExpectedReturn} continued at {ActualReturn} while the callee's frame was still on the stack (stack {ActualStackAddress}, before the call {ExpectedStackAddress}). Running {FunctionName} inside the call.",
                        _expectedReturn, actualReturn, actualStackAddress, _expectedStackAddress, functionName);
                }
            } else {
                _runner.LogNestedOverrideCall(_expectedReturn, actualReturn, _expectedStackAddress,
                    actualStackAddress, functionName);
            }

            _runner.ExecuteCallConsumingUnwindTo(landing.Entry,
                () => landing.Entry.Invoke(0).Invoke(), _expectedReturn, _expectedStackAddress, _redirectedReturns);
        }

        /// <inheritdoc />
        public void OnMachineStopped() {
            _runner._exit();
        }
    }
}
