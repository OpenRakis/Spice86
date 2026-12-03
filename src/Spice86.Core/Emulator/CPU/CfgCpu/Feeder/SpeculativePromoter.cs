namespace Spice86.Core.Emulator.CPU.CfgCpu.Feeder;

using Spice86.Core.Emulator.CPU.CfgCpu.InstructionExecutor.Expressions;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;

/// <summary>
/// Promotes a speculative <see cref="CfgInstruction"/> to observed status in place.
///
/// <para>Promotion flips <see cref="CfgInstruction.IsSpeculative"/> to <c>false</c> and compiles the
/// node and records it in the instruction history. When requested, it also installs SMC write-breakpoints
/// and caches the current instruction. The node's out-edges (still speculative hints) are left intact;
/// they will be promoted or discarded lazily as execution visits them.</para>
/// </summary>
public class SpeculativePromoter {
    private readonly CfgNodeExecutionCompiler _executionCompiler;
    private readonly CurrentInstructions _currentInstructions;
    private readonly PreviousInstructions _previousInstructions;

    public SpeculativePromoter(CfgNodeExecutionCompiler executionCompiler, CurrentInstructions currentInstructions, PreviousInstructions previousInstructions) {
        _executionCompiler = executionCompiler;
        _currentInstructions = currentInstructions;
        _previousInstructions = previousInstructions;
    }

    /// <summary>
    /// Promotes <paramref name="speculative"/> in place and returns the same node (now observed).
    /// </summary>
    /// <param name="speculative">The instruction to promote.</param>
    /// <param name="addToInstructionCaches">Whether to register the instruction as current in memory rather than prefetched.</param>
    public CfgInstruction Promote(CfgInstruction speculative, bool addToInstructionCaches = true) {
        speculative.SetSpeculative(false);
        _executionCompiler.Compile(speculative);
        if (addToInstructionCaches) {
            _currentInstructions.SetAsCurrent(speculative);
        } else {
            _currentInstructions.SetAsPrefetched(speculative);
        }
        _previousInstructions.AddInstructionInPrevious(speculative);
        return speculative;
    }
}
