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
/// chain or observed detours and consumes unwinds that land on an accepted return.
/// </summary>
internal sealed class GeneratedCallRunner {
    private readonly State _state;
    private readonly ILogger _logger;
    private readonly IFunctionHandlerProvider _functionHandlerProvider;
    private readonly Func<string, UnrecoverableException> _failAsUntested;
    private readonly Action<Func<int, Action>> _executeCall;
    private readonly Action _exit;
    private readonly Dictionary<(SegmentedAddress ExpectedReturn, Func<int, Action>? Target), DetourBeforeReturn[]> _detoursBeforeReturn = new();
    private readonly HashSet<(SegmentedAddress, SegmentedAddress)> _warnedNestedOverrideCalls = new();
    private readonly List<InFlightGeneratedCall> _inFlightGeneratedCalls = [];

    private sealed record InFlightGeneratedCall(
        SegmentedAddress ExpectedReturn,
        uint ExpectedStackAddress,
        SegmentedAddress[] RedirectedReturns);

    public GeneratedCallRunner(State state, ILogger logger, IFunctionHandlerProvider functionHandlerProvider,
        Func<string, UnrecoverableException> failAsUntested, Action<Func<int, Action>> executeCall, Action exit) {
        _state = state;
        _logger = logger;
        _functionHandlerProvider = functionHandlerProvider;
        _failAsUntested = failAsUntested;
        _executeCall = executeCall;
        _exit = exit;
    }

    public T RunWithInFlightGeneratedCall<T>(SegmentedAddress expectedReturn, uint stackBeforeCall,
        SegmentedAddress[] redirectedReturns, Func<T> action) {
        InFlightGeneratedCall frame = new(expectedReturn, stackBeforeCall, redirectedReturns);
        _inFlightGeneratedCalls.Add(frame);
        try {
            return action();
        } finally {
            _inFlightGeneratedCalls.RemoveAt(_inFlightGeneratedCalls.Count - 1);
        }
    }

    public void DefineDetoursBeforeReturn(SegmentedAddress expectedReturn, Func<int, Action>?[] callees, params DetourBeforeReturn[] detours) {
        foreach (Func<int, Action>? callee in callees) {
            _detoursBeforeReturn[(expectedReturn, callee)] = detours;
        }
    }

    /// <summary>
    /// Runs a call dispatch and its override chain.
    /// </summary>
    /// <param name="expectedReturn">Address the call pushed as its return address.</param>
    /// <param name="stackBeforeCall">Physical stack address before the call pushed its frame; a return counts only
    /// with the stack back at or above it.</param>
    /// <param name="calleeCs">CS the callee runs in; generated code identifies the callee by delegate, so no IP is needed.</param>
    /// <param name="callee">Callee to run.</param>
    /// <param name="redirectedReturns">The redirected returns discovery observed for this site.</param>
    /// <param name="interruptCall">An int call; its detours are recorded per site, not per callee, because the handler
    /// comes from the IVT.</param>
    /// <param name="observedTransfersOnly">Whether the call may only run detours discovery observed.</param>
    /// <returns><c>true</c> when the call ended at a redirected return, <c>false</c> at its expected return.</returns>
    public bool RunCall(SegmentedAddress expectedReturn, uint stackBeforeCall, ushort calleeCs,
        Func<int, Action> callee, SegmentedAddress[] redirectedReturns, bool interruptCall, bool observedTransfersOnly) {
        return RunWithInFlightGeneratedCall(expectedReturn, stackBeforeCall, redirectedReturns, () => {
            // CS is set to the callee's segment for the duration of the call: this is the segment the emulated
            // CPU runs in while inside the callee, so reads of CS (e.g. a "push CS" idiom) observe the right value.
            // For near calls calleeCs equals the expected return segment so CS is unchanged. IP is set to the expected return
            // offset as a fallback for the chain below; generated code never reads State.IP mid-call
            // (CheckExternalEvents takes the offset explicitly), and the callee's return action overwrites CS:IP
            // with the actual return address before the chain runs.
            _state.CS = calleeCs;
            _state.IP = expectedReturn.Offset;
            ExecuteCallConsumingUnwindTo(callee, expectedReturn, stackBeforeCall, redirectedReturns);
            Func<int, Action>? detourKey = interruptCall ? null : callee;
            DetourBeforeReturn[] detours = observedTransfersOnly ? _detoursBeforeReturn.GetValueOrDefault((expectedReturn, detourKey), []) : [];
            CSharpCallChainCaller caller = new(this, expectedReturn, stackBeforeCall, redirectedReturns,
                observedTransfersOnly, detours);
            _functionHandlerProvider.FunctionHandlerInUse.RunOverrideChain(caller, null);
            return caller.EndedAtRedirectedReturn;
        });
    }

    /// <summary>
    /// Runs a dispatch started by a call and consumes an unwind that landed on the call's expected return
    /// address, which is how code that unwinds its own call stack frame returns. Any other unwind is not
    /// this call's return, so it keeps propagating towards the frame that can interpret it.
    /// </summary>
    /// <param name="callee">Callee to run.</param>
    /// <param name="expectedReturn">Address the call that started the dispatch expects to return to.</param>
    /// <param name="expectedStackAddress">Physical stack address before the call's pushes.</param>
    /// <param name="redirectedReturns">Other addresses the call accepts as its return.</param>
    private void ExecuteCallConsumingUnwindTo(Func<int, Action> callee, SegmentedAddress expectedReturn,
        uint expectedStackAddress, SegmentedAddress[] redirectedReturns) {
        try {
            _executeCall(callee);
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

    internal bool IsAcceptedByEnclosingFrame(SegmentedAddress target) {
        for (int index = _inFlightGeneratedCalls.Count - 2; index >= 0; index--) {
            InFlightGeneratedCall frame = _inFlightGeneratedCalls[index];
            if (IsAcceptedUnwindTarget(target, frame.ExpectedReturn, frame.ExpectedStackAddress, frame.RedirectedReturns)) {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Logs code run inside a call: control flow below the call's stack level at debug level, and a
    /// nested override once at warning level per (expected return, landing) pair, then at debug level.
    /// </summary>
    private void LogNestedOverrideCall(SegmentedAddress expectedReturn, SegmentedAddress actualReturn,
        uint expectedStackAddress, uint actualStackAddress, string? functionName) {
        if (actualStackAddress < expectedStackAddress) {
            if (_logger.IsEnabled(LogLevel.Debug)) {
                _logger.LogDebug(
                    "The call expecting to return to {ExpectedReturn} continued at {ActualReturn} while the callee's frame was still on the stack (stack {ActualStackAddress}, before the call {ExpectedStackAddress}). Running {FunctionName} inside the call.",
                    expectedReturn, actualReturn, actualStackAddress, expectedStackAddress, functionName);
            }
            return;
        }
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
        private readonly DetourBeforeReturn[] _detours;

        /// <summary>Creates the caller waiting for a call that expects to return to
        /// <paramref name="expectedReturn"/>, started with the stack at <paramref name="expectedStackAddress"/>.</summary>
        /// <param name="runner">Runner that executed the call.</param>
        /// <param name="expectedReturn">Address the call expects to return to.</param>
        /// <param name="expectedStackAddress">Stack address before the call.</param>
        /// <param name="redirectedReturns">Other addresses the call accepts as its return.</param>
        /// <param name="observedTransfersOnly">Whether the call may only run detours discovery observed.</param>
        /// <param name="detours">Detours discovery observed for the call.</param>
        public CSharpCallChainCaller(GeneratedCallRunner runner, SegmentedAddress expectedReturn,
            uint expectedStackAddress, SegmentedAddress[] redirectedReturns,
            bool observedTransfersOnly, DetourBeforeReturn[] detours) {
            _runner = runner;
            _expectedReturn = expectedReturn;
            _expectedStackAddress = expectedStackAddress;
            _redirectedReturns = redirectedReturns;
            _observedTransfersOnly = observedTransfersOnly;
            _detours = detours;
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
        /// transfers only, only the detours discovery observed for this call run; a landing accepted by
        /// an enclosing in-flight call unwinds to that call, a landing on another registered override
        /// fails as untested, and a landing with no override leaves the shared chain to unwind.</summary>
        public LandingRun RunLanding(SegmentedAddress landedAddress, FunctionInformation? registeredOverride) {
            if (!_observedTransfersOnly) {
                if (registeredOverride is not { FunctionOverride: { } functionOverride }) {
                    return LandingRun.NothingToRun;
                }
                RunInsideCall(functionOverride, registeredOverride.Name);
                return LandingRun.Ran;
            }

            DetourBeforeReturn? detour = null;
            foreach (DetourBeforeReturn candidate in _detours) {
                if (candidate.Address == landedAddress) {
                    detour = candidate;
                    break;
                }
            }
            if (detour is { } armed) {
                RunInsideCall(armed.Entry, armed.Entry.Method.Name);
                return LandingRun.Ran;
            }
            if (_runner.IsAcceptedByEnclosingFrame(landedAddress)) {
                throw new CallStackUnwindException(landedAddress,
                    $"The call expecting to return to {_expectedReturn} transferred control to {landedAddress}, " +
                    "which an enclosing generated call accepts as its return.");
            }
            if (registeredOverride is not null) {
                throw _runner._failAsUntested(
                    $"The call expecting to return to {_expectedReturn} landed at {landedAddress}, which discovery did not observe it landing on");
            }
            return LandingRun.NothingToRun;
        }

        private void RunInsideCall(Func<int, Action> entry, string? functionName) {
            SegmentedAddress actualReturn = _runner._state.IpSegmentedAddress;
            uint actualStackAddress = _runner._state.StackPhysicalAddress;
            _runner.LogNestedOverrideCall(_expectedReturn, actualReturn, _expectedStackAddress,
                actualStackAddress, functionName);

            // A consumed unwind leaves CS:IP at an accepted return address, so the next step of the chain ends it.
            _runner.ExecuteCallConsumingUnwindTo(entry,
                _expectedReturn, _expectedStackAddress, _redirectedReturns);
        }

        /// <inheritdoc />
        public void OnMachineStopped() {
            _runner._exit();
        }
    }
}
