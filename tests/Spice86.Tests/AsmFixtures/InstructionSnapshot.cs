namespace Spice86.Tests.AsmFixtures;

using Spice86.Core.Emulator.CPU;
using Spice86.Shared.Emulator.Memory;

/// <summary>The machine registers and flags before one instruction runs, as the per-instruction check compares
/// them between the interpreted and the generated run.</summary>
/// <param name="Address">The address of the instruction about to run.</param>
/// <param name="Registers">The values of <see cref="RegisterNames"/>, in that order.</param>
internal sealed record InstructionSnapshot(SegmentedAddress Address, uint[] Registers) {
    private static readonly uint FlagBitsMask = Flags.Named.Aggregate(0u, (mask, flag) => mask | flag.Mask);

    /// <summary>The compared registers, the compared flags (one bit each), then every other bit of
    /// the flags register (<c>FLAGS</c>, with the named flag bits cleared).</summary>
    public static readonly string[] RegisterNames = [
        "EAX", "EBX", "ECX", "EDX", "ESI", "EDI", "EBP", "ESP", "CS", "DS", "ES", "SS", "FS", "GS",
        .. Flags.Named.Select(flag => flag.Name), "FLAGS"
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
            .. Flags.Named.Select(flag => (flags & flag.Mask) != 0 ? 1u : 0u),
            flags & ~FlagBitsMask
        ];
        return new InstructionSnapshot(address, registers);
    }

    /// <summary>The value of one of <see cref="RegisterNames"/>.</summary>
    public uint this[string name] => Registers[Array.IndexOf(RegisterNames, name)];

    /// <summary>Sets every register, every flag and CS:IP of <paramref name="state"/> to this snapshot.</summary>
    public void Restore(State state) {
        state.EAX = this["EAX"];
        state.EBX = this["EBX"];
        state.ECX = this["ECX"];
        state.EDX = this["EDX"];
        state.ESI = this["ESI"];
        state.EDI = this["EDI"];
        state.EBP = this["EBP"];
        state.ESP = this["ESP"];
        state.CS = (ushort)this["CS"];
        state.DS = (ushort)this["DS"];
        state.ES = (ushort)this["ES"];
        state.SS = (ushort)this["SS"];
        state.FS = (ushort)this["FS"];
        state.GS = (ushort)this["GS"];
        state.IP = Address.Offset;
        state.Flags.FlagRegister = Flags.Named.Aggregate(this["FLAGS"],
            (flags, flag) => this[flag.Name] != 0 ? flags | flag.Mask : flags);
    }

    /// <summary>The names of the registers and flags that differ in <paramref name="other"/>. A general
    /// register is named by its differing parts: <c>AL</c>, <c>AH</c> (<c>SI</c> for a register without byte
    /// parts) and <c>EAXHigh</c> for the upper word.</summary>
    public IReadOnlyList<string> DifferentRegisters(InstructionSnapshot other) {
        List<string> names = [];
        foreach (string name in RegisterNames) {
            uint difference = this[name] ^ other[name];
            if (difference == 0) {
                continue;
            }
            if (name is not ['E', _, _]) {
                names.Add(name);
                continue;
            }
            string word = name[1..];
            if (difference > ushort.MaxValue) {
                names.Add(name + "High");
            }
            if (word is not [char letter, 'X']) {
                if ((ushort)difference != 0) {
                    names.Add(word);
                }
                continue;
            }
            if ((byte)difference != 0) {
                names.Add(letter + "L");
            }
            if ((byte)(difference >> 8) != 0) {
                names.Add(letter + "H");
            }
        }
        return names;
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
