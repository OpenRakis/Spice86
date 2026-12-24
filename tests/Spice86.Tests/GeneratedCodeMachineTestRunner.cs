namespace Spice86.Tests;

using FluentAssertions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.Devices.Sound.Blaster;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ssa;
using Spice86.Core.Emulator.ReverseEngineer.ControlFlowGraph;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;
using Spice86.Shared.Emulator.Memory;
using Spice86.Core.Emulator.VM;

using Spice86.Tests.AsmFixtures;
using Spice86.Tests.CfgCodeGeneration.Ir;

using System.Runtime.CompilerServices;

using Xunit;

internal sealed class GeneratedCodeMachineTestRunner {
    private sealed record GeneratedExecution(Func<AsmRunScope> Prepare, FinalStateComparison Comparison,
        Func<AsmRunScope>? PrepareEmulationDelayed = null);

    /// <summary>
    /// Generates C# for one fixture, compiles it, re-runs the fixture as an override run and compares the
    /// generated source with its golden.
    /// </summary>
    /// <param name="fixture">Fixture used for discovery and for the override run.</param>
    /// <returns>The generated program.</returns>
    public GeneratedCSharpProgram TestGeneratedCode(AsmFixture fixture) {
        return TestGeneratedCode(fixture, [fixture]);
    }

    /// <summary>
    /// Generates C# from one discovery fixture, compiles it, then runs every execution fixture with the
    /// compiled override installed and checks that execution's oracle. The generated source is compared
    /// with its golden at the end.
    /// </summary>
    /// <param name="discovery">Fixture whose run is recorded for code generation.</param>
    /// <param name="executions">Fixtures run with the compiled override, in order, one fresh emulator each.</param>
    /// <returns>The generated program.</returns>
    /// <exception cref="ArgumentException">Discovery and execution do not share the same golden key.</exception>
    public GeneratedCSharpProgram TestGeneratedCode(AsmFixture discovery, IReadOnlyList<AsmFixture> executions) {
        using AsmRunScope discoveryScope = new(discovery);
        AsmRunSettings discoverySettings = discoveryScope.Fixture.Settings;
        List<(AsmRunSettings Settings, AsmFinalState State)> interpretedStates = new();
        foreach (AsmFixture execution in executions.Where(execution =>
                !IsEquivalentScenarioVariant(discoverySettings, execution.Settings))) {
            using AsmRunScope scope = new(execution);
            using AsmFixtureRun run = AsmFixtureRunner.RunEmulated(scope, JitMode.InterpretedOnly);
            interpretedStates.Add((execution.Settings, AsmFinalState.Capture(run, execution.Settings)));
        }
        using OwnedRunScopes executionScopes = new();
        foreach (AsmFixture execution in executions) {
            executionScopes.Add(new AsmRunScope(execution));
        }
        return TestGeneratedCodeCore(discoveryScope,
            executionScopes.Scopes.Select(scope =>
                new GeneratedExecution(() => scope, FinalStateComparison.Strict)).ToList(), interpretedStates, []);
    }

    /// <summary>
    /// Runs one scenario through the whole generated-code pipeline: a fresh preparation for discovery,
    /// whose oracle is checked first and whose finished machine is then compared with the listing and
    /// CFG goldens, generation, compilation with the metrics gate, a second fresh preparation for the
    /// override run whose oracle is the same one, and the generated-source golden last.
    /// </summary>
    /// <param name="scenario">Scenario to discover, generate and re-run.</param>
    /// <returns>The generated program.</returns>
    public GeneratedCSharpProgram TestGeneratedCode(AsmScenario scenario) {
        return TestGeneratedCode(scenario, [scenario]);
    }

    /// <summary>
    /// Discovers one scenario, generates and compiles its source, then runs every execution scenario
    /// with the compiled override installed, each from a fresh preparation whose oracle is checked.
    /// Every scope is disposed whether the pipeline succeeds or fails. Before generation, every
    /// execution that is not the discovery's own variant also gets its interpreted run checked against
    /// the oracle, the engine assertions and the machine goldens, and when
    /// <see cref="TestJitSettings.CompiledRun"/> is set every execution additionally runs through the
    /// JIT compiler the same way.
    /// </summary>
    /// <param name="discovery">Scenario whose run is recorded for code generation.</param>
    /// <param name="executions">Scenarios executed with the compiled override, in order.</param>
    /// <returns>The generated program.</returns>
    /// <exception cref="ArgumentException">Discovery and executions do not share the same golden key.</exception>
    public GeneratedCSharpProgram TestGeneratedCode(AsmScenario discovery, IReadOnlyList<AsmScenario> executions) {
        using AsmRunScope discoveryScope = discovery.Prepare();
        AsmRunSettings discoverySettings = discoveryScope.Fixture.Settings;
        List<(AsmRunSettings Settings, AsmFinalState State)> interpretedStates = new();
        List<GeneratedExecution> executionEntries = new();
        foreach (AsmScenario execution in executions) {
            string baselineKey = discoveryScope.RunKey;
            if (!IsSameVariantAsDiscovery(execution, discoverySettings)) {
                (AsmRunSettings settings, AsmFinalState state, string runKey) =
                    RunEmulatedAndCheckMachineGoldens(execution, JitMode.InterpretedOnly);
                interpretedStates.Add((settings, state));
                baselineKey = runKey;
            }
            if (TestJitSettings.CompiledRun) {
                RunEmulatedAndCheckMachineGoldens(execution, JitMode.CompiledOnly);
            }
            Func<AsmRunScope>? prepareEmulationDelayed = null;
            if (execution.EmulationSleepCycle is { } emulationSleepCycle) {
                prepareEmulationDelayed = () => execution
                    .WithOracle(fixture => fixture.WithSettings(settings =>
                        settings with { EmulationSleepCycle = emulationSleepCycle }))
                    .Prepare(baselineKey);
            }
            executionEntries.Add(new GeneratedExecution(() => execution.Prepare(baselineKey),
                FinalStateComparison.Of(execution), prepareEmulationDelayed));
        }
        Action<CfgPartitionedProgram>? exactInstructionComparison = AsmExactRun
            ? program => AssertExactInstructionComparison(program, discoverySettings, executions)
            : null;
        return TestGeneratedCodeCore(discoveryScope, executionEntries, interpretedStates,
            discovery.GeneratedCodeChecks, exactInstructionComparison);
    }

    /// <summary>Whether an execution scenario is another run of the same scenario variant as the
    /// discovery, which the discovery run already covers interpreted.</summary>
    private static bool IsSameVariantAsDiscovery(AsmScenario execution, AsmRunSettings discoverySettings) {
        using AsmRunScope scope = execution.Prepare();
        return IsEquivalentScenarioVariant(discoverySettings, scope.Fixture.Settings);
    }

    /// <summary>Runs one scenario emulated and checks its oracle, engine assertions and machine goldens:
    /// the interpreted run of every non-discovery variant, and the compiled-JIT run of every variant
    /// when <see cref="TestJitSettings.CompiledRun"/> opts in.</summary>
    /// <returns>The settings and interpreted final state of the run, the strict gate's baseline.</returns>
    private static (AsmRunSettings Settings, AsmFinalState State, string RunKey) RunEmulatedAndCheckMachineGoldens(
        AsmScenario scenario, JitMode jitMode) {
        using AsmRunScope scope = scenario.Prepare();
        using AsmFixtureRun run = AsmFixtureRunner.RunEmulated(scope, jitMode);
        string goldenKey = MachineGoldens.GoldenKey(scope.Fixture);
        CfgInvariants.AssertValid(goldenKey, run.Machine.CfgCpu.ExecutionContextManager);
        return (scope.Fixture.Settings, AsmFinalState.Capture(run, scope.Fixture.Settings), scope.RunKey);
    }

    /// <summary>
    /// Generates C# from one prepared discovery run, compiles it, then runs every prepared execution run
    /// with the compiled override installed and checks its oracle. The generated source is compared with
    /// its golden at the end.
    /// </summary>
    /// <param name="discovery">Prepared discovery run whose execution is recorded for code generation.</param>
    /// <param name="executions">Prepared runs executed with the compiled override, in order.</param>
    /// <returns>The generated program.</returns>
    /// <exception cref="ArgumentException">Discovery and execution do not share the same golden key.</exception>
    public GeneratedCSharpProgram TestGeneratedCode(AsmRunScope discovery, IReadOnlyList<AsmRunScope> executions) {
        AsmRunSettings discoverySettings = discovery.Fixture.Settings;
        List<(AsmRunSettings Settings, AsmFinalState State)> interpretedStates = new();
        foreach (AsmRunScope execution in executions.Where(execution =>
                !IsEquivalentScenarioVariant(discoverySettings, execution.Fixture.Settings))) {
            using AsmRunScope scope = new(execution.Fixture);
            using AsmFixtureRun run = AsmFixtureRunner.RunEmulated(scope, JitMode.InterpretedOnly);
            interpretedStates.Add((execution.Fixture.Settings,
                AsmFinalState.Capture(run, execution.Fixture.Settings)));
        }
        return TestGeneratedCodeCore(discovery,
            executions.Select(scope =>
                new GeneratedExecution(() => scope, FinalStateComparison.Strict)).ToList(), interpretedStates, []);
    }

    /// <param name="afterChecks">Runs last, on the program discovery recorded: the catalogue path
    /// uses it for the opt-in AsmExact per-instruction check.</param>
    private GeneratedCSharpProgram TestGeneratedCodeCore(AsmRunScope discovery,
        IReadOnlyList<GeneratedExecution> executions,
        IReadOnlyList<(AsmRunSettings Settings, AsmFinalState State)> interpretedStates,
        IReadOnlyList<GeneratedCodeCheck> checks, Action<CfgPartitionedProgram>? afterChecks = null) {
        string goldenKey = GoldenKey(discovery.Fixture.Settings);
        (GeneratedCSharpProgram generatedProgram, CfgPartitionedProgram program) =
            GenerateCompileAndRun(discovery, executions, interpretedStates);
        GeneratedCodeChecks.Assert(goldenKey, generatedProgram, checks);
        afterChecks?.Invoke(program);
        return generatedProgram;
    }

    private (GeneratedCSharpProgram GeneratedProgram, CfgPartitionedProgram Program) GenerateCompileAndRun(
        AsmRunScope discovery,
        IReadOnlyList<GeneratedExecution> executions,
        IReadOnlyList<(AsmRunSettings Settings, AsmFinalState State)> interpretedStates) {
        AsmRunSettings discoverySettings = discovery.Fixture.Settings;
        string goldenKey = GoldenKey(discoverySettings);

        (GeneratedCSharpProgram generatedProgram, AsmFinalState discoveryFinalState, CfgPartitionedProgram program) =
            GenerateSourceAndFinalState(discovery);
        using CompiledGeneratedOverride compiledOverride = CompileGeneratedProgram(discoverySettings, generatedProgram);
        string? probeReportPath = GeneratedCodeProbes.ReportPath;
        if (probeReportPath is null) {
            RunExecutions(executions, compiledOverride.Supplier, discoverySettings, goldenKey,
                discoveryFinalState, interpretedStates,
                new HashSet<SegmentedAddress>(generatedProgram.FramelessServiceCallSites),
                generatedProgram.StackSpaceCallSites,
                generatedProgram.DroppedStackSlotSites);
            return (generatedProgram, program);
        }

        InstrumentedGeneratedSource instrumented = GeneratedCodeProbes.Instrument(generatedProgram);
        using CompiledGeneratedOverride probedOverride = new GeneratedOverrideCompiler().CompileSupplier(instrumented.Sources);
        RunExecutions(executions, probedOverride.Supplier, discoverySettings, goldenKey,
            discoveryFinalState, interpretedStates,
            new HashSet<SegmentedAddress>(generatedProgram.FramelessServiceCallSites),
            generatedProgram.StackSpaceCallSites,
            generatedProgram.DroppedStackSlotSites);
        GeneratedCodeProbes.Append(probeReportPath, goldenKey, instrumented,
            GeneratedCodeProbes.ReadHits(probedOverride.Supplier.GetType().Assembly));
        return (generatedProgram, program);
    }

    /// <summary>Runs every execution with <paramref name="supplier"/> - oracle, engine assertions
    /// and generated-execution assertions - and gates its final state on the interpreted final
    /// state of its own scenario variant: the discovery variant uses the discovery run's state,
    /// every other variant the state its interpreted run captured. Executions marked
    /// timing-dependent still run and check their oracle; their RAM and extended differential is
    /// recorded as timing-dependent while every compared part is still checked.</summary>
    private static void RunExecutions(
        IReadOnlyList<GeneratedExecution> executions,
        IOverrideSupplier supplier, AsmRunSettings discoverySettings, string goldenKey,
        AsmFinalState discoveryFinalState,
        IReadOnlyList<(AsmRunSettings Settings, AsmFinalState State)> interpretedStates,
        IReadOnlySet<SegmentedAddress> framelessServiceCallSites,
        IReadOnlyList<(SegmentedAddress Address, int ArgumentBytes)> stackSpaceCallSites,
        IReadOnlyList<(SegmentedAddress Address, int Bytes)> droppedStackSlotSites) {
        foreach (GeneratedExecution executionEntry in executions) {
            AsmFinalState baseline;
            AsmFinalState generated;
            using (AsmRunScope execution = executionEntry.Prepare()) {
                string executionKey = GoldenKey(execution.Fixture.Settings);
                if (executionKey != goldenKey) {
                    throw new ArgumentException(
                        $"Discovery golden key '{goldenKey}' differs from execution golden key '{executionKey}'.");
                }
                using AsmFixtureRun run = AsmFixtureRunner.RunWithOverride(execution, supplier);
                baseline = InterpretedBaseline(execution.Fixture.Settings, discoverySettings,
                    discoveryFinalState, interpretedStates);
                generated = AsmFinalState.Capture(run, execution.Fixture.Settings);
                GeneratedCodeDifferentialReport.Check(goldenKey,
                    execution.Fixture.Settings.GenerationPolicy, baseline, generated, framelessServiceCallSites,
                    stackSpaceCallSites, droppedStackSlotSites, executionEntry.Comparison);
            }
            if (executionEntry.PrepareEmulationDelayed is { } prepareEmulationDelayed) {
                CheckHostIndependence("interpreted", goldenKey, baseline, prepareEmulationDelayed,
                    scope => AsmFixtureRunner.RunEmulated(scope, JitMode.InterpretedOnly));
                CheckHostIndependence("generated", goldenKey, generated, prepareEmulationDelayed,
                    scope => AsmFixtureRunner.RunWithOverride(scope, supplier));
            }
        }
    }

    /// <summary>Runs one catalogue case discovered fresh through <see cref="RunInstructionComparison(CfgPartitionedProgram, AsmRunSettings, IReadOnlyList{AsmScenario}, GenerationPolicy)"/>,
    /// under the case's own relaxations and <paramref name="fidelity"/>.</summary>
    public static IReadOnlyList<InstructionComparisonResult> RunInstructionComparison(
        GeneratedScenarioCase scenarioCase, AsmFidelity fidelity) {
        using AsmRunScope discovery = scenarioCase.DiscoveryScenario.Prepare();
        (CfgPartitionedProgram program, _) = GenerateProgram(discovery);
        return RunInstructionComparison(program, discovery.Fixture.Settings, scenarioCase.ExecutionScenarios,
            discovery.Fixture.Settings.GenerationPolicy with { Fidelity = fidelity });
    }

    /// <summary>
    /// Cases whose program reads a device status bit that depends on emulated time (the PIT read-back
    /// output bit, the OPL timer flags, the CRT retrace bit) into a register. Generated code advances the cycle count once per
    /// event check and the interpreter once per instruction, so the bit differs between the two runs at
    /// the read; the oracles do not observe it. Their comparison failure is not asserted.
    /// </summary>
    private static readonly HashSet<string> TimeDependentStatusReads = new(StringComparer.Ordinal) {
        "device_operations.opl3.spec",
        "ega_ril_write_register.ivt.spec",
        "opl_write_delay.a20.ivt.opl3.spec"
    };

    /// <summary>Environment variable that turns <see cref="AsmExactRun"/> on when set to <c>1</c>.</summary>
    public const string AsmExactRunVariable = "SPICE86_ASM_EXACT";

    /// <summary>True when <see cref="AsmExactRunVariable"/> is <c>1</c>: every catalogue case then also
    /// runs <see cref="AssertExactInstructionComparison"/> on the program its discovery recorded.</summary>
    public static bool AsmExactRun => Environment.GetEnvironmentVariable(AsmExactRunVariable) == "1";

    /// <summary>
    /// The whole-catalogue AsmExact step of a case: the per-instruction check of <paramref name="program"/>
    /// under the case's relaxations and <see cref="AsmFidelity.Exact"/>, which also checks both oracles
    /// and the stronger final-state gate. A timing-dependent execution takes its hardware interrupts at
    /// different points in the two runs, so only its comparison failure is not asserted. A case under
    /// <see cref="GenerationRelaxation.AbandonedStackSlotsUnobserved"/> is skipped: that relaxation
    /// leaves stack bytes unwritten, which the level does not allow. A case already registered at
    /// <see cref="AsmFidelity.Exact"/> is skipped too: the case of the same fixture without it runs
    /// the same check under the same key. An execution of a scenario marked with
    /// <see cref="AsmScenario.WithNoGuestInstructions"/> must compare no instruction while the
    /// interpreted run recorded none; every other execution must compare at least one. A failure
    /// message says how far the comparison got when it stopped before the end of the interpreted trace.
    /// </summary>
    private static void AssertExactInstructionComparison(CfgPartitionedProgram program, AsmRunSettings discoverySettings,
        IReadOnlyList<AsmScenario> executions) {
        GenerationPolicy casePolicy = discoverySettings.GenerationPolicy;
        if (casePolicy.AssumeAbandonedStackSlotsUnobserved || casePolicy.Fidelity == AsmFidelity.Exact) {
            return;
        }
        string key = GoldenKey(discoverySettings);
        bool readsTimeDependentStatus = TimeDependentStatusReads.Contains(key);
        IReadOnlyList<InstructionComparisonResult> results = RunInstructionComparison(program,
            discoverySettings, executions, casePolicy with { Fidelity = AsmFidelity.Exact });
        for (int i = 0; i < results.Count; i++) {
            InstructionComparisonResult result = results[i];
            string reach = result.Compared < result.Recorded
                ? $" (compared {result.Compared} of {result.Recorded})"
                : "";
            if (executions[i].RunsNoGuestInstructions) {
                (result.Compared, result.Recorded).Should().Be((0, 0),
                    "{0} {1} is marked as running no printed guest instruction, so neither run may reach one",
                    key, result.Variant);
            } else {
                result.Compared.Should().BePositive(
                    "the per-instruction check of {0} {1} compared nothing{2}, which only a scenario marked with WithNoGuestInstructions may do",
                    key, result.Variant, reach);
            }
            if (executions[i].TimingDependentReason is null && !readsTimeDependentStatus) {
                result.Failure.Should().BeNull(
                    "AsmExact code must leave the interpreter's state before every instruction of {0} {1}{2}",
                    key, result.Variant, reach);
            }
        }
    }

    /// <summary>
    /// The per-instruction check: generates <paramref name="program"/> under <paramref name="policy"/> with
    /// instruction probes, then runs each execution twice. The interpreted run records an
    /// <see cref="InstructionTrace"/>; the generated run compares every probe with it through an
    /// <see cref="InstructionStateComparer"/>. Both runs check the scenario's oracle, and the final
    /// states go through the differential gate. Returns the first difference of each
    /// execution, or null, with how many instructions each run reached and whether each stopped at a
    /// hardware interrupt.
    /// </summary>
    public static IReadOnlyList<InstructionComparisonResult> RunInstructionComparison(
        CfgPartitionedProgram program, AsmRunSettings discoverySettings,
        IReadOnlyList<AsmScenario> executions, GenerationPolicy policy) {
        GeneratedCSharpProgram generated = new CfgCSharpGenerator(new GeneratorOptions {
            CollectCensuses = true, Verify = true, Policy = policy, InstructionProbes = true
        }).Generate(program);
        GeneratedOverrideCompiler compiler = new();
        using CompiledGeneratedOverride compiled = compiler.CompileSupplier(compiler.Compile(generated));
        string goldenKey = GoldenKey(discoverySettings with { GenerationPolicy = policy });
        WriteGeneratedSource(goldenKey + ".probes", generated);
        List<string> printedAddresses = [.. generated.Manifest.AddressMap.Select(entry => entry.Address)];
        List<InstructionComparisonResult> results = [];
        foreach (AsmScenario execution in executions) {
            FinalStateComparison comparison = FinalStateComparison.Of(execution);
            InstructionTrace trace = new(printedAddresses, comparison.UncomparedRamRanges);
            AsmFinalState interpreted;
            string runKey;
            string variant;
            using (AsmRunScope scope = WithMachineSetup(execution, trace.Install).Prepare()) {
                using AsmFixtureRun run = AsmFixtureRunner.RunEmulated(scope, JitMode.InterpretedOnly);
                trace.Uninstall();
                interpreted = AsmFinalState.Capture(run, scope.Fixture.Settings);
                runKey = scope.RunKey;
                variant = scope.Fixture.Settings.VariantName;
            }
            InstructionStateComparer comparer = new(trace, comparison.UncomparedRamRanges);
            using (AsmRunScope scope = WithMachineSetup(execution, comparer.Install).Prepare(runKey)) {
                using AsmFixtureRun run = AsmFixtureRunner.RunWithOverride(scope, compiled.Supplier);
                comparer.Finish();
                GeneratedCodeDifferentialReport.Check(goldenKey, policy, interpreted,
                    AsmFinalState.Capture(run, scope.Fixture.Settings),
                    new HashSet<SegmentedAddress>(generated.FramelessServiceCallSites),
                    generated.StackSpaceCallSites, generated.DroppedStackSlotSites, comparison);
            }
            results.Add(new InstructionComparisonResult(variant, comparer.Failure, comparer.Compared,
                comparer.Recorded, comparer.InterpreterInterrupted, comparer.GeneratedInterrupted));
        }
        return results;
    }

    /// <summary><paramref name="scenario"/> with <paramref name="setup"/> run on the machine after the
    /// scenario's own machine configuration, before the program starts.</summary>
    internal static AsmScenario WithMachineSetup(AsmScenario scenario, Action<Machine> setup) =>
        scenario.WithOracle(fixture => fixture.WithSettings(settings => settings with {
            ConfigureMachine = machine => {
                settings.ConfigureMachine(machine);
                setup(machine);
            }
        }));

    private static void CheckHostIndependence(string mode, string goldenKey, AsmFinalState plain,
        Func<AsmRunScope> prepareEmulationDelayed, Func<AsmRunScope, AsmFixtureRun> runDelayed) {
        using AsmRunScope scope = prepareEmulationDelayed();
        using AsmFixtureRun run = runDelayed(scope);
        AsmFinalState delayed = AsmFinalState.Capture(run, scope.Fixture.Settings);
        (List<string> differences, string line) = GeneratedCodeDifferentialReport.CompareFinalStates(
            goldenKey, GenerationPolicy.Strict, plain, delayed, new HashSet<SegmentedAddress>(), [], [],
            FinalStateComparison.Strict);
        differences.Should().BeEmpty(
            "a host delay of the emulation thread must not change the {0} final state: {1}", mode, line);
    }

    /// <summary>The interpreted final state of <paramref name="execution"/>'s own scenario variant.</summary>
    private static AsmFinalState InterpretedBaseline(AsmRunSettings execution,
        AsmRunSettings discoverySettings, AsmFinalState discoveryFinalState,
        IReadOnlyList<(AsmRunSettings Settings, AsmFinalState State)> interpretedStates) {
        if (IsEquivalentScenarioVariant(discoverySettings, execution)) {
            return discoveryFinalState;
        }
        foreach ((AsmRunSettings settings, AsmFinalState state) in interpretedStates) {
            if (IsEquivalentScenarioVariant(settings, execution)) {
                return state;
            }
        }
        throw new InvalidOperationException(
            $"No interpreted final state for execution variant " +
            $"{execution.ScenarioIdentity}/{execution.VariantName}.");
    }

    /// <summary>
    /// Whether an execution run is another run of the same scenario variant as the discovery run: same
    /// stable identity and same logical variant. Compared by identity, not by delegate or host-path
    /// equality, so independently prepared but equivalent runs are still reported as a differential.
    /// </summary>
    private static bool IsEquivalentScenarioVariant(AsmRunSettings discovery, AsmRunSettings execution) {
        return discovery.ScenarioIdentity == execution.ScenarioIdentity
            && discovery.VariantName == execution.VariantName;
    }

    /// <summary>
    /// Compiles an existing generated program and records its metrics.
    /// </summary>
    /// <param name="settings">The settings used for discovery and the golden key.</param>
    /// <param name="generatedProgram">The source produced by that discovery run.</param>
    /// <returns>The compiled override, which the caller must dispose.</returns>
    public CompiledGeneratedOverride CompileGeneratedProgram(AsmRunSettings settings, GeneratedCSharpProgram generatedProgram) {
        GeneratedOverrideCompiler compiler = new();
        GeneratedCompilation compilation = compiler.Compile(generatedProgram);
        GeneratedCodeMetricsCollector.GeneratedCodePartMetrics parts = GeneratedCodeMetricsCollector.CollectParts(
            GoldenKey(settings), compilation);
        IReadOnlyDictionary<string, GeneratedCodeMetrics> methods =
            GeneratedCodeMetricsCollector.CollectMethods(GoldenKey(settings), compilation);
        WriteMetrics(parts, methods);
        WriteGotoCensus(GotoCensusLine.Format(GoldenKey(settings), generatedProgram.GotoCensus));
        generatedProgram.GotoCensus.Total.Should().Be(parts.Program.GotoStatements + parts.Support.GotoStatements,
            $"every printed goto of {GoldenKey(settings)} has exactly one census reason");
        WriteFlagReadCensus(FlagReadCensusLine.Format(GoldenKey(settings), generatedProgram.FlagReadCensus));
        generatedProgram.FlagReadCensus.Total.Should().Be(parts.Program.StatusFlagReads + parts.Support.StatusFlagReads,
            $"every printed flag read of {GoldenKey(settings)} has exactly one census line entry");
        WriteWebCensus(WebCensusLine.Format(GoldenKey(settings), generatedProgram.WebCensus));
        WriteUntypedCensus(UntypedCensusLine.Format(GoldenKey(settings), generatedProgram.UntypedMethods));
        // GeneratedCodeMetricsAssertions.WriteTightenedBounds(parts);
        GeneratedCodeMetricsAssertions.AssertInvariants(parts, generatedProgram.SourceText, methods);
        PrintedControlTransfers.AssertInManifest(generatedProgram, compilation.SyntaxTrees, GoldenKey(settings));
        return compiler.CompileSupplier(compilation);
    }

    /// <summary>
    /// Builds the golden-file key for a run: the stable scenario identity, followed by one fixed suffix
    /// per enabled configuration of the <see cref="AsmRunSettings"/>, in a fixed order (A20, interrupt
    /// vectors, fail-on-port, XMS, EMS, non-default UMB, Sound Blaster model, OPL mode, speculation,
    /// non-default HLT, relocated handler segment). Runs of the same
    /// bin with different options therefore get distinct goldens instead of overwriting each other, and
    /// two scenarios that execute the same-named program (two START.BAT scenarios) get distinct goldens
    /// through their distinct identities. <c>MaxCycles</c>, <c>CDrive</c>, <c>VariantName</c> and
    /// <c>ConfigureMachine</c> are deliberately not part of the key. Every option is enumerated explicitly
    /// so adding one to the settings is a compile-visible decision here rather than a silent omission
    /// that lets two runs share a golden. Relocated installed callbacks append their segment because
    /// their addresses appear in generated source, and a run with DOS upper memory blocks disabled
    /// appends <c>.noumb</c> because it changes the machine the generated source encodes.
    /// </summary>
    /// <param name="settings">Settings to build the key from.</param>
    /// <returns>The golden-file key.</returns>
    public static string GoldenKey(AsmRunSettings settings) {
        string key = settings.ScenarioIdentity;
        if (settings.EnableA20Gate) {
            key += ".a20";
        }
        if (settings.InstallInterruptVectors) {
            key += ".ivt";
        }
        if (settings.FailOnUnhandledPort) {
            key += ".failport";
        }
        if (settings.EnableXms) {
            key += ".xms";
        }
        if (settings.EnableEms) {
            key += ".ems";
        }
        if (!settings.EnableUmb) {
            key += ".noumb";
        }
        if (settings.SbType != SbType.None) {
            key += "." + settings.SbType.ToString().ToLowerInvariant();
        }
        if (settings.OplMode != OplMode.None) {
            key += "." + settings.OplMode.ToString().ToLowerInvariant();
        }
        if (settings.EnableSpeculativeCfgExploration) {
            key += ".spec";
        }
        if (!settings.HltStopsEmulation) {
            key += ".hltwait";
        }
        key += settings.GenerationPolicy.GoldenSuffix();
        return key + settings.HandlerSegmentGoldenSuffix;
    }

    public GeneratedCSharpProgram GenerateProgramAndSource(AsmRunScope scope) {
        (GeneratedCSharpProgram generatedProgram, _, _) = GenerateSourceAndFinalState(scope);
        return generatedProgram;
    }

    /// <summary>Path of a committed generated-source golden in the source tree, the file both the writer
    /// and the comparison use.</summary>
    /// <param name="fileName">File name of the golden.</param>
    /// <returns>Absolute path of that golden.</returns>
    private static string GetGoldenPath(string fileName) {
        string sourceDir = GetDirectoryName(GetSourceFilePath());
        return Path.Join(sourceDir, "Resources", "cpuTests", "res", "GeneratedCode", fileName);
    }

    private static List<string> NormalizeLines(string text) {
        return text.Replace("\r\n", "\n").Split('\n').ToList();
    }

    private static string GetSourceFilePath([CallerFilePath] string path = "") => path;

    private static string GetDirectoryName(string path) {
        return Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException($"No directory for path: {path}");
    }

    private static readonly object GeneratedSourceFileLock = new();

    private static void WriteGeneratedSource(string fileKey, GeneratedCSharpProgram generatedProgram) {
        string outputDirectory = Path.Join(AppContext.BaseDirectory, "generated-code");
        Directory.CreateDirectory(outputDirectory);
        string fileName = fileKey;
        foreach (char invalidChar in Path.GetInvalidFileNameChars()) {
            fileName = fileName.Replace(invalidChar, '_');
        }
        lock (GeneratedSourceFileLock) {
            File.WriteAllText(Path.Join(outputDirectory, fileName + ".generated.cs"), generatedProgram.SourceText);
        }
    }

    private static readonly object MetricsFileLock = new();
    private static readonly SortedDictionary<string, (string Summary, string[] Methods)> MetricsRows = new(StringComparer.Ordinal);

    private static void WriteMetrics(GeneratedCodeMetricsCollector.GeneratedCodePartMetrics parts,
        IReadOnlyDictionary<string, GeneratedCodeMetrics> methods) {
        string outputDirectory = Path.Join(AppContext.BaseDirectory, "generated-code");
        Directory.CreateDirectory(outputDirectory);
        string[] methodLines = methods.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"method={pair.Key} {pair.Value.SourceLocation} {pair.Value.ToLine()}").ToArray();
        lock (MetricsFileLock) {
            MetricsRows[parts.Program.Fixture] = ("part=program " + parts.Program.ToLine()
                + " | part=support " + parts.Support.ToLine(), methodLines);
            File.WriteAllLines(Path.Join(outputDirectory, "metrics.txt"), MetricsRows.Values.Select(row => row.Summary));
            File.WriteAllLines(Path.Join(outputDirectory, "metrics-methods.txt"), MetricsRows.Values.SelectMany(row => row.Methods));
            string? dumpsFolder = Environment.GetEnvironmentVariable(Spice86Creator.DumpsFolderEnvironmentVariable);
            if (dumpsFolder != null) {
                Directory.CreateDirectory(dumpsFolder);
                File.WriteAllLines(Path.Join(dumpsFolder, "metrics.txt"), MetricsRows.Values.Select(row => row.Summary));
                File.WriteAllLines(Path.Join(dumpsFolder, "metrics-methods.txt"), MetricsRows.Values.SelectMany(row => row.Methods));
            }
        }
    }

    private static readonly object CensusFileLock = new();
    private static bool _censusFileInitialized;

    private static void WriteGotoCensus(string line) {
        string outputDirectory = Path.Join(AppContext.BaseDirectory, "generated-code");
        Directory.CreateDirectory(outputDirectory);
        string censusPath = Path.Join(outputDirectory, "goto-census.txt");
        lock (CensusFileLock) {
            if (!_censusFileInitialized) {
                File.Delete(censusPath);
                _censusFileInitialized = true;
            }
            File.AppendAllText(censusPath, line + Environment.NewLine);
        }
    }

    private static readonly object FlagReadCensusFileLock = new();
    private static bool _flagReadCensusFileInitialized;

    private static void WriteFlagReadCensus(string line) {
        string outputDirectory = Path.Join(AppContext.BaseDirectory, "generated-code");
        Directory.CreateDirectory(outputDirectory);
        string censusPath = Path.Join(outputDirectory, "flag-read-census.txt");
        lock (FlagReadCensusFileLock) {
            if (!_flagReadCensusFileInitialized) {
                File.Delete(censusPath);
                _flagReadCensusFileInitialized = true;
            }
            File.AppendAllText(censusPath, line + Environment.NewLine);
        }
    }

    private static readonly object WebCensusFileLock = new();
    private static bool _webCensusFileInitialized;

    private static void WriteWebCensus(string line) {
        string outputDirectory = Path.Join(AppContext.BaseDirectory, "generated-code");
        Directory.CreateDirectory(outputDirectory);
        string censusPath = Path.Join(outputDirectory, "web-census.txt");
        lock (WebCensusFileLock) {
            if (!_webCensusFileInitialized) {
                File.Delete(censusPath);
                _webCensusFileInitialized = true;
            }
            File.AppendAllText(censusPath, line + Environment.NewLine);
        }
    }

    private static readonly object UntypedCensusFileLock = new();
    private static bool _untypedCensusFileInitialized;

    private static void WriteUntypedCensus(string line) {
        string outputDirectory = Path.Join(AppContext.BaseDirectory, "generated-code");
        Directory.CreateDirectory(outputDirectory);
        string censusPath = Path.Join(outputDirectory, "untyped-census.txt");
        lock (UntypedCensusFileLock) {
            if (!_untypedCensusFileInitialized) {
                File.Delete(censusPath);
                _untypedCensusFileInitialized = true;
            }
            File.AppendAllText(censusPath, line + Environment.NewLine);
        }
    }

    private (GeneratedCSharpProgram GeneratedProgram, AsmFinalState FinalState, CfgPartitionedProgram Program)
        GenerateSourceAndFinalState(AsmRunScope scope) {
        (CfgPartitionedProgram program, AsmFinalState finalState) = GenerateProgram(scope);
        GeneratedCSharpProgram generatedProgram =
            new CfgCSharpGenerator(collectCensuses: true, verify: true, printAsmComments: false,
                scope.Fixture.Settings.GenerationPolicy).Generate(program);
        AssertAddressMapCoversEveryInstruction(program, generatedProgram);
        RecordedControlTransfers.AssertInManifest(program, generatedProgram.Manifest, GoldenKey(scope.Fixture.Settings));
        GeneratedCodeMetricsAssertions.AssertEventCheckFollowsInterruptEnablingInstructions(
            GoldenKey(scope.Fixture.Settings), program, generatedProgram);
        IrLiftCheck.Check(program, GoldenKey(scope.Fixture.Settings));
        WriteGeneratedSource(GoldenKey(scope.Fixture.Settings), generatedProgram);
        return (generatedProgram, finalState, program);
    }

    /// <summary>The address map covers every instruction of every printed method: each instruction
    /// address of the partitioned program has an entry, and every entry points to a line range
    /// inside its own file, inside its own method.</summary>
    private static void AssertAddressMapCoversEveryInstruction(CfgPartitionedProgram program,
        GeneratedCSharpProgram generated) {
        HashSet<string> expected = program.Partitions
            .SelectMany(partition => partition.Blocks)
            .SelectMany(block => block.Instructions.OfType<CfgInstruction>())
            .Select(instruction => instruction.Address.ToString())
            .ToHashSet();
        HashSet<string> mapped = generated.Manifest.AddressMap.Select(entry => entry.Address).ToHashSet();
        mapped.Should().BeSubsetOf(expected,
            "every mapped instruction is an instruction of the partitioned program; coverage of "
            + "printed instructions is structural - the printer records one entry per "
            + "InstructionStartNode");
        Dictionary<string, string[]> fileLines = generated.Files
            .ToDictionary(file => file.Name, file => NormalizeLines(file.Text).ToArray());
        foreach (AddressMapEntryManifest entry in generated.Manifest.AddressMap) {
            fileLines.Should().ContainKey(entry.File, $"entry {entry.Address} names an existing file");
            string[] lines = fileLines[entry.File];
            entry.FirstLine.Should().BeGreaterThanOrEqualTo(1);
            entry.FirstLine.Should().BeLessThanOrEqualTo(lines.Length,
                $"entry {entry.Address} starts inside {entry.File}");
            entry.LastLine.Should().BeLessThanOrEqualTo(lines.Length,
                $"entry {entry.Address} ends inside {entry.File}");
            int decl = Array.FindIndex(lines,
                line => line.Contains("public virtual") && line.Contains($"{entry.Method}("));
            decl.Should().BeGreaterThanOrEqualTo(0, $"entry {entry.Address}'s method {entry.Method} is declared in {entry.File}");
            int methodEnd = Array.FindIndex(lines, decl + 1,
                line => line.Equals("    }", StringComparison.Ordinal));
            methodEnd.Should().BeGreaterThanOrEqualTo(0, $"{entry.Method}'s block closes");
            (entry.FirstLine - 1).Should().BeGreaterThanOrEqualTo(decl,
                $"entry {entry.Address} starts inside {entry.Method}");
            (entry.LastLine - 1).Should().BeLessThanOrEqualTo(methodEnd,
                $"entry {entry.Address} ends inside {entry.Method}");
        }
    }

    /// <summary>The recorded program and finished-machine state of <paramref name="scope"/>'s
    /// discovery run: interpreter oracle and machine goldens checked, no generated C# written.</summary>
    internal static (CfgPartitionedProgram Program, AsmFinalState FinalState) GenerateProgram(AsmRunScope scope) {
        // The discovery run checks the scenario's oracle before anything is generated: a wrong expected
        // value fails discovery instead of surfacing later as a generated-code difference. The finished
        // machine is then compared with the listing and CFG goldens before the graph is exported.
        using AsmFixtureRun run = AsmFixtureRunner.RunEmulated(scope, JitMode.InterpretedOnly);

        Machine machine = run.Machine;
        string machineGoldenKey = MachineGoldens.GoldenKey(scope.Fixture);
        CfgInvariants.AssertValid(machineGoldenKey, machine.CfgCpu.ExecutionContextManager);

        CfgBlockGraph graph = new CfgBlockGraphExporter().ExportFromExecutionContext(machine.CfgCpu.ExecutionContextManager, null).Graph;
        graph.Truncated.Should().BeFalse();

        GeneratorInputs inputs = run.DependencyInjection.GeneratorInputsCollector
            .Capture(run.Machine.CfgCpu.ExecutionContextManager);
        CfgPartitionedProgram program = new CfgFunctionPartitioner().Partition(graph,
            machine.CfgCpu.ExecutionContextManager, new FunctionCatalogue(), inputs);
        AsmFinalState finalState = AsmFinalState.Capture(run, scope.Fixture.Settings);
        return (program, finalState);
    }

    /// <summary>Owns the execution run scopes of one pipeline run: they are disposed when the run ends,
    /// before the discovery scope a <c>using</c> declaration disposes afterwards.</summary>
    private sealed class OwnedRunScopes : IDisposable {
        private readonly List<AsmRunScope> _scopes = new();

        public IReadOnlyList<AsmRunScope> Scopes => _scopes;

        public void Add(AsmRunScope scope) {
            _scopes.Add(scope);
        }

        public void Dispose() {
            foreach (AsmRunScope scope in _scopes) {
                scope.Dispose();
            }
        }
    }
}
