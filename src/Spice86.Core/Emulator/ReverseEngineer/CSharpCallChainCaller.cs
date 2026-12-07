namespace Spice86.Core.Emulator.ReverseEngineer;

using Microsoft.Extensions.Logging;

using Spice86.Core.Emulator.Function;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

/// <summary>C# code that called <c>NearCall</c>, <c>FarCall</c> or <c>InterruptCall</c> and waits for
/// the chain to come back to the address that call expects to return to.</summary>
internal sealed class CSharpCallChainCaller : IOverrideChainCaller {
    private readonly GeneratedCallRunner _runner;
    private readonly SegmentedAddress _expectedReturn;
    private readonly uint _expectedStackAddress;
    private readonly SegmentedAddress[] _redirectedReturns;

    /// <summary>Creates the caller waiting for a call that expects to return to
    /// <paramref name="expectedReturn"/>, started with the stack at <paramref name="expectedStackAddress"/>.</summary>
    /// <param name="runner">Runner that executed the call.</param>
    /// <param name="expectedReturn">Address the call expects to return to.</param>
    /// <param name="expectedStackAddress">Stack address before the call.</param>
    /// <param name="redirectedReturns">Other addresses the call accepts as its return.</param>
    public CSharpCallChainCaller(GeneratedCallRunner runner, SegmentedAddress expectedReturn, uint expectedStackAddress, SegmentedAddress[] redirectedReturns) {
        _runner = runner;
        _expectedReturn = expectedReturn;
        _expectedStackAddress = expectedStackAddress;
        _redirectedReturns = redirectedReturns;
    }

    /// <summary>True when the chain ended at a redirected return address instead of the expected one.</summary>
    public bool EndedAtRedirectedReturn { get; private set; }

    /// <summary>A landed address is an accepted redirected return of a call when it is listed in
    /// <paramref name="redirectedReturns"/> and the stack is back at or above its level before the
    /// call's pushes (at or above so <c>ret n</c>, which pops more than the frame, also counts).
    /// The runtime check is looser than discovery: discovery requires an exact stack match to
    /// record a redirected return, but generated code reads the stack pointer from the CPU state
    /// at landing time, so continuing at a listed address with a higher stack pointer does what
    /// the interpreter does. The address itself is always one discovery observed with an exact
    /// stack match.</summary>
    public static bool IsRedirectedReturn(SegmentedAddress[] redirectedReturns, SegmentedAddress landedAddress,
        uint stackPhysicalAddress, uint expectedStackAddress) =>
        stackPhysicalAddress >= expectedStackAddress && redirectedReturns.Contains(landedAddress);

    /// <inheritdoc />
    public SegmentedAddress? ExpectedReturnAddress => _expectedReturn;

    /// <inheritdoc />
    public bool ContinuesAtExpectedReturn => true;

    /// <inheritdoc />
    public bool AcceptsRedirectedReturn(SegmentedAddress landedAddress, uint stackPhysicalAddress) {
        bool accepted = IsRedirectedReturn(_redirectedReturns, landedAddress, stackPhysicalAddress, _expectedStackAddress);
        EndedAtRedirectedReturn |= accepted;
        return accepted;
    }

    /// <inheritdoc />
    public bool RunOverride(FunctionInformation function, Func<int, Action> functionOverride) {
        SegmentedAddress actualReturn = _runner.State.IpSegmentedAddress;
        uint actualStackAddress = _runner.State.StackPhysicalAddress;
        if (actualStackAddress < _expectedStackAddress) {
            if (_runner.Logger.IsEnabled(LogLevel.Debug)) {
                _runner.Logger.LogDebug(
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
        return false;
    }

    /// <summary>Runs an armed landing inside the call, with the same nesting logging
    /// <see cref="RunOverride"/> performs.</summary>
    /// <param name="landing">The observed landing control reached.</param>
    public void RunLanding(CallLanding landing) {
        SegmentedAddress actualReturn = _runner.State.IpSegmentedAddress;
        uint actualStackAddress = _runner.State.StackPhysicalAddress;
        string? functionName = landing.Entry.Method.Name;
        if (actualStackAddress < _expectedStackAddress) {
            if (_runner.Logger.IsEnabled(LogLevel.Debug)) {
                _runner.Logger.LogDebug(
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
        _runner.Exit();
    }
}
