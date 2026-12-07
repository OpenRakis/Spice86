namespace Spice86.Core.Emulator.ReverseEngineer;

using Spice86.Shared.Emulator.Memory;

/// <summary>
/// Told the address of every instruction generated code starts. Set it on
/// <see cref="Spice86.Core.Emulator.VM.Machine.InstructionProbeObserver"/>.
/// </summary>
/// <remarks>
/// Only generated code produced with the instruction probe option of the generator contains the
/// probes. The machine state the observer sees at a probe is the state before the instruction runs.
/// The observer runs on the emulation thread and must not change the machine.
/// </remarks>
public interface IInstructionProbeObserver {
    /// <summary>Called before the statements of the instruction at <paramref name="address"/> run.</summary>
    /// <param name="address">The address of the instruction in the original program.</param>
    void OnInstructionStart(SegmentedAddress address);
}
