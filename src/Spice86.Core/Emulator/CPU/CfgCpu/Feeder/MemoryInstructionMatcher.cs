namespace Spice86.Core.Emulator.CPU.CfgCpu.Feeder;

using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.Memory;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

public class MemoryInstructionMatcher {
    private readonly IMemory _memory;

    public MemoryInstructionMatcher(IMemory memory) {
        this._memory = memory;
    }

    public CfgInstruction? MatchExistingInstructionWithMemory(IEnumerable<CfgInstruction> instructions) {
        return instructions.FirstOrDefault(i => IsMatchingWithCurrentMemory(i));
    }

    private bool IsMatchingWithCurrentMemory(CfgInstruction instruction) {
        return instruction.Signature.SignatureValue.Count == instruction.Length
            && MatchesSignature(_memory, instruction.Address, instruction.Signature)
            && MutableFieldsMatchMapping(instruction);
    }

    private bool MutableFieldsMatchMapping(CfgInstruction instruction) {
        foreach (FieldWithValue field in instruction.FieldsInOrder) {
            if (field.UseValue || !field.PhysicallyContiguous) {
                continue;
            }
            for (uint index = 0; index < field.Length; index++) {
                uint physicalAddress = _memory.Mmu.TranslateAddress(field.Address.Segment,
                    field.Address.Offset + index, isWrite: false);
                if (_memory.A20Gate.TransformAddress(physicalAddress) != field.PhysicalAddress + index) {
                    return false;
                }
            }
        }
        return true;
    }

    internal static bool MatchesSignature(IMemory memory, SegmentedAddress address, Signature signature) =>
        MatchesSignature(memory, address, signature.SignatureValue);

    internal static bool MatchesSignature(IMemory memory, SegmentedAddress address, IReadOnlyList<byte?> signature) {
        for (int index = 0; index < signature.Count; index++) {
            byte actual = memory.UInt8[address.Segment, (uint)(address.Offset + index)];
            if (signature[index] is { } expected && actual != expected) {
                return false;
            }
        }
        return true;
    }

}