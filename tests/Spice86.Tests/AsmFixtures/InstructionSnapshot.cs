namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.CPU;
using Spice86.Shared.Emulator.Memory;

/// <summary>The machine registers and flags before one instruction runs, as the per-instruction check compares
/// them between the interpreted and the generated run.</summary>
/// <param name="Address">The address of the instruction about to run.</param>
/// <param name="Registers">The values of <see cref="RegisterNames"/>, in that order.</param>
internal sealed record InstructionSnapshot(SegmentedAddress Address, uint[] Registers) {
    private static readonly (ushort Mask, string Name)[] ComparedFlags = [
        (Flags.Carry, "CF"), (Flags.Parity, "PF"), (Flags.Auxiliary, "AF"), (Flags.Zero, "ZF"),
        (Flags.Sign, "SF"), (Flags.Trap, "TF"), (Flags.Interrupt, "IF"), (Flags.Direction, "DF"),
        (Flags.Overflow, "OF")
    ];

    private static readonly uint FlagBitsMask = ComparedFlags.Aggregate(0u, (mask, flag) => mask | flag.Mask);

    /// <summary>The compared registers, the compared flags (one bit each), then every other bit of
    /// the flags register (<c>FLAGS</c>, with the named flag bits cleared).</summary>
    public static readonly string[] RegisterNames = [
        "EAX", "EBX", "ECX", "EDX", "ESI", "EDI", "EBP", "ESP", "CS", "DS", "ES", "SS", "FS", "GS",
        .. ComparedFlags.Select(flag => flag.Name), "FLAGS"
    ];

    /// <summary>Every register and flag zero, for a final state built without a machine.</summary>
    public static readonly InstructionSnapshot Zero = new(default, new uint[RegisterNames.Length]);

    /// <summary>Takes the snapshot of <paramref name="state"/> before the instruction at
    /// <paramref name="address"/>.</summary>
    public static InstructionSnapshot Capture(State state, SegmentedAddress address) {
        uint flags = state.Flags.FlagRegister;
        uint[] registers = [
            state.EAX, state.EBX, state.ECX, state.EDX, state.ESI, state.EDI, state.EBP, state.ESP,
            state.CS, state.DS, state.ES, state.SS, state.FS, state.GS,
            .. ComparedFlags.Select(flag => (flags & flag.Mask) != 0 ? 1u : 0u),
            flags & ~FlagBitsMask
        ];
        return new InstructionSnapshot(address, registers);
    }

    /// <summary>The register and flag differences from <paramref name="generated"/>, one
    /// <c>NAME i=.. g=..</c> part each, or an empty list when they are equal. The address is not
    /// compared.</summary>
    public List<string> RegisterDifferencesFrom(InstructionSnapshot generated) {
        List<string> differences = [];
        for (int i = 0; i < Registers.Length; i++) {
            if (Registers[i] != generated.Registers[i]) {
                differences.Add($"{RegisterNames[i]} i=0x{Registers[i]:X} g=0x{generated.Registers[i]:X}");
            }
        }
        return differences;
    }
}
