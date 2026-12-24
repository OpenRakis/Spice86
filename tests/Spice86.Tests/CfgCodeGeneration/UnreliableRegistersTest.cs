namespace Spice86.Tests.CfgCodeGeneration;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Shared.Emulator.Memory;
using Spice86.Tests.AsmFixtures;

using Xunit;

/// <summary>
/// Runs generated methods one by one against the interpreter: both repeat a recorded call from the same
/// registers and memory, on machines with the same devices, and may end with different values only in the
/// registers and flags the manifest lists as unreliable for the exit the call took.
/// </summary>
public class UnreliableRegistersTest {
    /// <summary>The names the manifest gives the flags, by the names of the snapshots.</summary>
    private static readonly Dictionary<string, string> FlagNames = new() {
        ["CF"] = "CarryFlag", ["PF"] = "ParityFlag", ["AF"] = "AuxiliaryFlag", ["ZF"] = "ZeroFlag",
        ["SF"] = "SignFlag", ["OF"] = "OverflowFlag", ["DF"] = "DirectionFlag"
    };

    [Theory]
    [InlineData("idiom_typed_signature.spec")]
    [InlineData("idiom_relaxation_abandoned_stack_slots.spec.stk")]
    [InlineData("int_service_calls.ivt.spec")]
    [InlineData("call_returns_into_other_function.spec")]
    [InlineData("callstackunwind.spec")]
    [InlineData("cc_recursive_summary.spec")]
    [InlineData("cc_saved_registers_xchg_escape.spec")]
    [InlineData("cc_stack_argument_interrupt_write.spec")]
    [InlineData("cc_tail_call_refinement.spec")]
    [InlineData("cc_call_shapes.spec")]
    [InlineData("cc_register_leaf.spec")]
    [InlineData("cc_stack_frames.spec")]
    [InlineData("cc_stack_offset_joins.spec")]
    [InlineData("compiled_compiler_idioms.ivt.spec")]
    [InlineData("partition_far_call_chain.spec")]
    [InlineData("partition_far_dispatch.spec")]
    [InlineData("partition_multi_entry_dominated_shared.spec")]
    [InlineData("bios_disk_parameters_floppy.a20.ivt.spec")]
    [InlineData("mouse_irq12.registered.ivt.spec.handlersD000")]
    [InlineData("read_cd_image_file.a20.ivt.spec")]
    [InlineData("read_floppy_image_file.a20.ivt.spec")]
    [InlineData("stdin_buffered_read_ah0a.a20.ivt.spec")]
    [InlineData("stdin_read_ah07.a20.ivt.spec")]
    [InlineData("data_jump_tables_segments.spec")]
    [InlineData("jump2.spec")]
    [InlineData("partition_shared_tail.spec")]
    [InlineData("redirectedreturn.spec")]
    [InlineData("unreliable_register_paths.ivt.spec.handlersD000")]
    public void OnlyListedRegistersDifferAfterACall(string key) {
        // Act
        List<ReplayedCall> calls = Replay(key, AsmFidelity.Optimized);

        // Assert
        calls.Should().NotBeEmpty();
        string.Join('\n', calls.SelectMany(call => call.UnlistedDifferences)).Should().BeEmpty();
        calls.Where(call => call.Exit is null).Select(call => call.Entry).Should().BeEmpty();
    }

    [Theory]
    [InlineData("cc_saved_registers_xchg_escape.spec")]
    [InlineData("cc_recursive_summary.spec")]
    [InlineData("jump2.spec")]
    public void ALeftOutRegisterThatDiffersIsFound(string key) {
        // Arrange
        ReplayedCall call = Replay(key, AsmFidelity.Optimized).First(call => call.Different.Count > 0);
        string leftOut = call.Unreliable.First(listed => call.Different.Any(name => Covers(listed, name)));

        // Act
        ReplayedCall withoutIt = call with { Unreliable = call.Unreliable.Except([leftOut]).ToHashSet() };

        // Assert
        withoutIt.UnlistedDifferences.Should().NotBeEmpty("{0} differs and is no longer listed", leftOut);
    }

    [Fact]
    public void AMissingExitIsFoundWhenARecursiveCallTookAnother() {
        // Act: r5_even(4) and its recursive call r5_even(2) return at 00D6, the innermost r5_even(0) at 00DB.
        List<ReplayedCall> calls = Replay("cc_recursive_summary.spec", AsmFidelity.Optimized, leftOutExit: 0x00D6);

        // Assert: the innermost call returned first.
        calls.Where(call => call.Entry == new SegmentedAddress(0xF000, 0x00BD))
            .Select(call => call.Exit?.Offset).Should().Equal(0x00DB, null, null);
    }

    [Theory]
    [InlineData("idiom_typed_signature.spec")]
    [InlineData("cc_recursive_summary.spec")]
    [InlineData("int_service_calls.ivt.spec")]
    [InlineData("jump2.spec")]
    [InlineData("unreliable_register_paths.ivt.spec.handlersD000")]
    public void NothingIsUnreliableAtAsmExact(string key) {
        // Act
        List<ReplayedCall> calls = Replay(key, AsmFidelity.Exact);

        // Assert
        GeneratedMethodManifest[] methods = [.. Generate(key, AsmFidelity.Exact).Methods];
        methods.SelectMany(method => method.Exits).Should().NotBeEmpty()
            .And.OnlyContain(exit => exit.UnreliableRegisters.Count == 0);
        methods.SelectMany(method => method.SkippedStackWrites).Should().BeEmpty();
        calls.Should().NotBeEmpty().And.OnlyContain(call => call.Different.Count == 0);
    }

    [Fact]
    public void AnExitListsWhatTheMethodWritesAndNoCallerReads() {
        // Act: compute writes AX, DX and the status flags, and its caller stores AL and DL.
        GeneratedMethodManifest method = Generate("idiom_typed_signature.spec", AsmFidelity.Optimized).Methods
            .Single(method => method.Name == "unknown_F000_0013_F0013");

        // Assert
        MethodExitManifest exit = method.Exits.Should().ContainSingle().Subject;
        (exit.Segment, exit.Offset).Should().Be(((ushort)0xF000, (ushort)0x001D));
        exit.UnreliableRegisters.Should().BeEquivalentTo(["AH", "DH", .. FlagNames.Values.Except(["DirectionFlag"])]);
    }

    [Fact]
    public void SkippedStackWritesListTheReservedArgumentAndTheDroppedSave() {
        // Act
        GeneratedCodeManifest manifest =
            Generate("idiom_relaxation_abandoned_stack_slots.spec.stk", AsmFidelity.Optimized);

        // Assert: the call of callee_q reserves its argument word, and callee_q does not push BP.
        manifest.Methods.SelectMany(method => method.SkippedStackWrites).Should().BeEquivalentTo([
            new SkippedStackWriteManifest(0xF000, 0x0021, 0, 2),
            new SkippedStackWriteManifest(0xF000, 0x002D, -2, 2)
        ]);
    }

    [Fact]
    public void AMethodDoesNotListTheSkippedStackWritesOfOtherCodeAtItsAddresses() {
        // Act: a DOS program is loaded over an earlier one, and each has a method at 016E:0100. The first resizes
        // its memory at 0108, the second ends at 0110, and both have an instruction at the address of the other.
        GeneratedCodeManifest manifest =
            Generate("shell_child_return_preserves_heap.ivt.spec", AsmFidelity.Optimized);

        // Assert
        manifest.Methods
            .Where(method => method.Entries.Contains(new MethodEntryManifest(0x016E, 0x0100)))
            .Select(method => method.SkippedStackWrites.Should().ContainSingle().Subject)
            .Should().BeEquivalentTo([
                new SkippedStackWriteManifest(0x016E, 0x0108, -6, 6),
                new SkippedStackWriteManifest(0x016E, 0x0110, -6, 6)
            ]);
    }

    [Fact]
    public void ExitsSurviveAJsonRoundTrip() {
        // Arrange
        GeneratedMethodManifest method = new("Sample", [new MethodEntryManifest(0x1000, 0x0010)], [], [], []) {
            Exits = [new MethodExitManifest(0x1000, 0x0020, ["AH", "CarryFlag"])],
            SkippedStackWrites = [new SkippedStackWriteManifest(0x1000, 0x0012, -6, 6)]
        };

        // Act
        GeneratedMethodManifest read =
            GeneratedCodeManifest.FromJson(new GeneratedCodeManifest([method]).ToJson()).Methods[0];

        // Assert
        read.Exits.Should().BeEquivalentTo(method.Exits);
        read.SkippedStackWrites.Should().Equal(method.SkippedStackWrites);
    }

    private static GeneratedCodeManifest Generate(string key, AsmFidelity fidelity) {
        using AsmRunScope discovery = GeneratedScenarioCatalog.Case(key).DiscoveryScenario.Prepare();
        return Generate(discovery, fidelity).Manifest;
    }

    private static GeneratedCSharpProgram Generate(AsmRunScope discovery, AsmFidelity fidelity) {
        CfgPartitionedProgram program = GeneratedCodeMachineTestRunner.GenerateProgram(discovery).Program;
        return new CfgCSharpGenerator(new GeneratorOptions {
            Policy = discovery.Fixture.Settings.GenerationPolicy with { Fidelity = fidelity }
        }).Generate(program);
    }

    /// <param name="key">The scenario.</param>
    /// <param name="fidelity">The fidelity of the generated code.</param>
    /// <param name="leftOutExit">The offset of an exit to remove from the manifest.</param>
    private static List<ReplayedCall> Replay(string key, AsmFidelity fidelity, ushort? leftOutExit = null) {
        GeneratedScenarioCase scenario = GeneratedScenarioCatalog.Case(key);
        using AsmRunScope discovery = scenario.DiscoveryScenario.Prepare();
        GeneratedCSharpProgram generated = Generate(discovery, fidelity);
        MethodReplay replay = new(generated.Manifest.Methods.SelectMany(method => method.Entries)
            .Select(entry => new SegmentedAddress(entry.Segment, entry.Offset)).Distinct());
        using (AsmRunScope scope = GeneratedCodeMachineTestRunner
                   .WithMachineSetup(scenario.DiscoveryScenario, replay.Install).Prepare(discovery.RunKey)) {
            AsmFixtureRunner.RunEmulated(scope, JitMode.InterpretedOnly).Dispose();
        }

        List<(RecordedCall Call, InstructionSnapshot After, MethodExitManifest? Exit)> interpreted = [];
        OnPreparedMachine(scenario, discovery.RunKey,
            settings => settings.CreateEmulatedCreator(JitMode.InterpretedOnly), run => {
                foreach (RecordedCall call in replay.Calls) {
                    GeneratedMethodManifest method = MethodAt(call.Entry.Address, generated.Manifest);
                    Dictionary<SegmentedAddress, MethodExitManifest> exits = method.Exits
                        .Where(exit => exit.Offset != leftOutExit)
                        .ToDictionary(exit => new SegmentedAddress(exit.Segment, exit.Offset));
                    (InstructionSnapshot after, SegmentedAddress? exit) = MethodReplay.Interpret(call,
                        CodeOf(method, generated.Manifest), exits.Keys.ToHashSet(), run.Machine);
                    interpreted.Add((call, after, exit is { } address ? exits[address] : null));
                }
            });
        List<ReplayedCall> calls = [];
        using CompiledGeneratedOverride compiled = new GeneratedOverrideCompiler().CompileSupplier(generated);
        OnPreparedMachine(scenario, discovery.RunKey,
            settings => settings.CreateOverrideCreator(compiled.Supplier), run => {
                foreach ((RecordedCall call, InstructionSnapshot expected, MethodExitManifest? exit) in interpreted) {
                    InstructionSnapshot after = MethodReplay.Run(call, expected.Address, run.Machine,
                        run.DependencyInjection.FunctionCatalogue.FunctionInformations);
                    calls.Add(new ReplayedCall(call.Entry.Address, exit, expected.DifferentRegisters(after),
                        exit?.UnreliableRegisters.ToHashSet() ?? []));
                }
            });
        return calls;
    }

    /// <summary>Runs <paramref name="action"/> on a machine with the devices of the scenario, whose program
    /// has not started.</summary>
    private static void OnPreparedMachine(GeneratedScenarioCase scenario, string runKey,
        Func<AsmRunSettings, Spice86Creator> createCreator, Action<AsmFixtureRun> action) {
        using AsmRunScope scope = scenario.DiscoveryScenario.Prepare(runKey);
        AsmRunSettings settings = scope.Fixture.Settings;
        using AsmFixtureRun run = new(createCreator(settings), scope);
        try {
            AsmFixtureRunner.PrepareDevices(settings, run.Machine);
            action(run);
        } finally {
            AsmFixtureRunner.UnmountConfiguredImages(settings, run.Machine);
        }
    }

    private static HashSet<SegmentedAddress> CodeOf(GeneratedMethodManifest method, GeneratedCodeManifest manifest) =>
        manifest.AddressMap
            .Where(entry => entry.Method == method.Name)
            .Select(entry => entry.Address.Split(':'))
            .Select(parts => new SegmentedAddress(Convert.ToUInt16(parts[0], 16), Convert.ToUInt16(parts[1], 16)))
            .ToHashSet();

    /// <summary>The method that starts at <paramref name="entry"/>.</summary>
    /// <exception cref="InvalidOperationException">Several methods start there, such as variants of self-modified
    /// code, so the replay does not know which one ran.</exception>
    private static GeneratedMethodManifest MethodAt(SegmentedAddress entry, GeneratedCodeManifest manifest) =>
        manifest.Methods
            .Single(method => method.Entries.Any(start => new SegmentedAddress(start.Segment, start.Offset) == entry));

    /// <param name="Entry">The entry of the called method.</param>
    /// <param name="Exit">The exit of that method the call took, or <see langword="null"/> when the manifest
    /// lists none that ran.</param>
    /// <param name="Different">The registers and flags the generated method left different, as the manifest
    /// names their narrowest differing part.</param>
    /// <param name="Unreliable">The names the manifest lists for the exit.</param>
    private sealed record ReplayedCall(SegmentedAddress Entry, MethodExitManifest? Exit,
        IReadOnlyList<string> Different, IReadOnlySet<string> Unreliable) {
        public IEnumerable<string> UnlistedDifferences => Different
            .Where(name => !Unreliable.Any(listed => Covers(listed, name)))
            .Select(name => $"{name} after the call of {Entry} that left at {Exit?.Segment:X4}:{Exit?.Offset:X4}");
    }

    /// <summary>Whether the listed register contains the differing part: <c>EAX</c> and <c>AX</c> contain
    /// <c>AL</c> and <c>AH</c>.</summary>
    private static bool Covers(string listed, string part) =>
        listed == FlagNames.GetValueOrDefault(part, part) || listed == "E" + part || part switch {
            "EAXHigh" or "EBXHigh" or "ECXHigh" or "EDXHigh" or "ESIHigh" or "EDIHigh" or "EBPHigh" =>
                listed == part[..3],
            "AL" or "AH" or "BL" or "BH" or "CL" or "CH" or "DL" or "DH" =>
                listed == part[..1] + "X" || listed == "E" + part[..1] + "X",
            _ => false
        };
}
