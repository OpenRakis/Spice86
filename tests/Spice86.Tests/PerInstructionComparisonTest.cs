namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;
using Spice86.Tests.AsmFixtures;

using Xunit;

/// <summary>
/// The per-instruction check on default (strict) output with instruction probes: a program that no rewrite
/// changes matches the interpreter before every instruction, and a program a rewrite changes fails at
/// the first instruction whose machine state the rewrite left different.
/// </summary>
public sealed class PerInstructionComparisonTest {
    [Theory]
    [InlineData("speculative_call_entry.spec")]
    [InlineData("console_ah02_ctrl_c_break.ivt.spec")]
    [InlineData("console_ah09_ctrl_c_break.ivt.spec")]
    public void StrictOutputWithoutRewritesMatchesTheInterpreterAtEveryInstruction(string key) {
        // Act
        IReadOnlyList<InstructionComparisonResult> results =
            GeneratedCodeMachineTestRunner.RunInstructionComparison(GeneratedScenarioCatalog.Case(key), AsmFidelity.Optimized);

        // Assert
        results.Should().AllSatisfy(result => {
            result.Failure.Should().BeNull();
            result.Compared.Should().BePositive();
        });
    }

    [Theory]
    [InlineData("idiom_typed_signature.spec", "before instruction 3 at F000:0008: ECX i=0x5 g=0x0")]
    [InlineData("idiom_call_sites.spec", "before instruction 2 at F000:0007: ESP i=0xFFFE g=0x0, writes 0x0FFFE i=0x42 g=-, 0x0FFFF i=0x00 g=-")]
    [InlineData("idiom_stack_save_restore.spec", "before instruction 3 at F000:0008: EAX i=0x1111 g=0x0")]
    [InlineData("idiom_dead_store.spec", "before instruction 2 at F000:0003: EAX i=0x2000 g=0x0")]
    [InlineData("dataflow_overwritten_stores.spec", "before instruction 5 at F000:0014: EAX i=0x2000 g=0x0")]
    public void StrictOutputWithRewritesFailsAtTheFirstDifferentInstruction(string key, string expected) {
        // Act
        IReadOnlyList<InstructionComparisonResult> results =
            GeneratedCodeMachineTestRunner.RunInstructionComparison(GeneratedScenarioCatalog.Case(key), AsmFidelity.Optimized);

        // Assert
        results.Select(result => result.Failure).Should().Equal(expected);
    }
}
