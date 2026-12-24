namespace Spice86.Tests.CfgCodeGeneration;

using FluentAssertions;

using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Tests.AsmFixtures;

using Xunit;

/// <summary>
/// The control transfers the manifest lists for one fixture of each kind, with the addresses read from the
/// ASM source. That the lists match the printed code is checked on every catalogue scenario by
/// <see cref="PrintedControlTransfers"/>.
/// </summary>
public class ControlTransferManifestTest {
    private const string ProgramStart = "unknown_F000_FFF0_FFFF0";

    [Theory]
    // A jmp from one function to another.
    [InlineData("data_segment_values.spec", "unknown_F000_031F_F031F",
        ControlTransferKind.Jump, 0x031F, "unknown_F000_0328_F0328", 0x0328, false)]
    // An instruction of one function runs on into the next function.
    [InlineData("partition_jump_into_function_middle.spec", "unknown_F000_0022_F0022",
        ControlTransferKind.FallThrough, 0x0022, "unknown_F000_0025_F0025", 0x0025, false)]
    // The code after the call is shared by two functions.
    [InlineData("partition_shared_return_landings.spec", "unknown_F000_0029_F0029",
        ControlTransferKind.CallContinuation, 0x0029, "unknown_F000_002C_F002C", 0x002C, false)]
    // The callee skips the byte after the call, and what follows is another function.
    [InlineData("call_returns_into_other_function.spec", "unknown_F000_001D_F001D",
        ControlTransferKind.CallReturnedElsewhere, 0x001D, "unknown_F000_0021_F0021", 0x0021, true)]
    // A push and ret used as a jump to another function.
    [InlineData("stalestackframes.spec", "unknown_F000_0035_F0035",
        ControlTransferKind.ReturnElsewhere, 0x0037, "unknown_F000_0038_F0038", 0x0038, true)]
    // The same inside one function.
    [InlineData("sameretloop.spec", "unknown_F000_0013_F0013",
        ControlTransferKind.ReturnElsewhere, 0x0022, "unknown_F000_0013_F0013", 0x0013, true)]
    // The handler of a divide error returns to the instruction that faulted.
    [InlineData("convention_resolved_calls.spec", "unknown_F000_0162_F0162",
        ControlTransferKind.ReturnElsewhere, 0x0169, "unknown_F000_014E_F014E", 0x014E, true)]
    // An invalid LOCK prefix faults into the handler of interrupt 6.
    [InlineData("lockprefix.spec", ProgramStart,
        ControlTransferKind.CpuFault, 0x0040, "unknown_F000_005A_F005A", 0x005A, true)]
    public void ManifestListsTheTransfer(string key, string method, ControlTransferKind kind, int source,
        string targetMethod, int target, bool chosenAtRunTime) {
        // Act
        IReadOnlyList<ControlTransferManifest> transfers = TransfersOf(key, method);

        // Assert
        ControlTransferManifest transfer = transfers.Should().ContainSingle(candidate =>
            candidate.Kind == kind && candidate.Offset == source && candidate.TargetOffset == target).Subject;
        transfer.Should().Be(new ControlTransferManifest(kind, 0xF000, (ushort)source, targetMethod, 0xF000,
            (ushort)target));
        transfer.TargetChosenAtRunTime.Should().Be(chosenAtRunTime);
    }

    [Fact]
    public void AJumpThroughAPointerListsTheTargetTheRunReached() {
        // Act: the program's interrupt 9 handler ends with a far jump to the previous handler.
        IReadOnlyList<ControlTransferManifest> transfers =
            TransfersOf("int16_wait_key_through_chained_int9.ivt.spec", "unknown_016E_0159_01839");

        // Assert
        ControlTransferManifest transfer = transfers.Should().ContainSingle().Subject;
        transfer.Kind.Should().Be(ControlTransferKind.ComputedJump);
        transfer.TargetSegment.Should().Be(0xF000);
        transfer.TargetChosenAtRunTime.Should().BeTrue();
    }

    [Fact]
    public void AJumpToASecondaryEntryListsTheAddressOfThatEntry() {
        // Act: root_b jumps to F001:0050. The primary entry of the target method is F000:0050.
        IReadOnlyList<ControlTransferManifest> transfers =
            TransfersOf("partition_multi_entry_same_offset.spec", "unknown_F000_0029_F0029");

        // Assert
        transfers.Should().Equal(new ControlTransferManifest(ControlTransferKind.Jump, 0xF000, 0x0029,
            "unknown_F000_0050_F0050", 0xF001, 0x0050));
    }

    [Fact]
    public void AComputedJumpNoRunReachedHasNoTarget() {
        // Act
        IReadOnlyList<ControlTransferManifest> transfers = TransfersOf("idiom_fail_as_untested.spec", ProgramStart);

        // Assert
        ControlTransferManifest transfer = transfers.Should().ContainSingle().Subject;
        transfer.Should().Be(new ControlTransferManifest(ControlTransferKind.ComputedJump, 0xF000, 0x0019,
            null, null, null));
        transfer.TargetChosenAtRunTime.Should().BeTrue();
    }

    // These two fixtures are not in the catalogue: a generated run stops at the ret, because no method starts
    // at the instruction it jumps to.
    [Fact]
    public void AReturnJumpToTheInstructionAfterAFinishedCallIsListed() {
        // Act
        GeneratedCodeManifest manifest = Generate(AsmFixtureCatalog.RetJumpToCallContinuation());

        // Assert: the return of the recursive call in the method at 003C also lands after a call, and is not listed.
        manifest.Methods.SelectMany(method => method.Transfers).Should().Equal(
            new ControlTransferManifest(ControlTransferKind.ReturnElsewhere, 0xF000, 0x0035,
                "unknown_F000_0026_F0026", 0xF000, 0x002C));
    }

    [Fact]
    public void AReturnJumpFromSharedCodeToTheInstructionAfterAFinishedCallIsListed() {
        // Act
        GeneratedCodeManifest manifest = Generate(AsmFixtureCatalog.RetJumpToCallContinuationShared());

        // Assert: the called method has a jump to the returning one, which is never taken and not listed.
        manifest.Methods.Single(method => method.Name == "unknown_F000_0032_F0032").Transfers.Should().BeEmpty();
        manifest.Methods.Single(method => method.Name == "unknown_F000_003B_F003B").Transfers.Should().Equal(
            new ControlTransferManifest(ControlTransferKind.ReturnElsewhere, 0xF000, 0x003D,
                "unknown_F000_001D_F001D", 0xF000, 0x0023));
    }

    [Fact]
    public void AMethodThatOnlyCallsAndReturnsHasNoTransfer() {
        Generate("idiom_call_sites.spec").Methods
            .Should().OnlyContain(method => method.Transfers.Count == 0);
    }

    [Fact]
    public void TransfersSurviveAJsonRoundTrip() {
        // Arrange
        GeneratedMethodManifest method = new("Sample", [new MethodEntryManifest(0x1000, 0x0010)], [], [], []) {
            Transfers = [
                new ControlTransferManifest(ControlTransferKind.Jump, 0x1000, 0x0012, "Other", 0x1000, 0x0030),
                new ControlTransferManifest(ControlTransferKind.ComputedJump, 0x1000, 0x0018, null, null, null)
            ]
        };

        // Act
        string json = new GeneratedCodeManifest([method]).ToJson();
        GeneratedCodeManifest read = GeneratedCodeManifest.FromJson(json);

        // Assert
        json.Should().Contain("\"kind\":\"ComputedJump\"").And.Contain("\"targetChosenAtRunTime\":true");
        read.Methods[0].Transfers.Should().Equal(method.Transfers);
    }

    private static IReadOnlyList<ControlTransferManifest> TransfersOf(string key, string method) =>
        Generate(key).Methods.Single(candidate => candidate.Name == method).Transfers;

    private static GeneratedCodeManifest Generate(string key) {
        using AsmRunScope discovery = GeneratedScenarioCatalog.Case(key).DiscoveryScenario.Prepare();
        return Generate(discovery);
    }

    private static GeneratedCodeManifest Generate(AsmFixture fixture) {
        using AsmRunScope discovery = new(fixture);
        return Generate(discovery);
    }

    private static GeneratedCodeManifest Generate(AsmRunScope discovery) {
        CfgPartitionedProgram program = GeneratedCodeMachineTestRunner.GenerateProgram(discovery).Program;
        return new CfgCSharpGenerator(GeneratorOptions.Default).Generate(program).Manifest;
    }
}
