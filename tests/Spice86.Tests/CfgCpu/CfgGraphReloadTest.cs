namespace Spice86.Tests.CfgCpu;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.CPU.CfgCpu;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.Feeder;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionExecutor.Expressions;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.ReverseEngineer;
using Spice86.Core.Emulator.ReverseEngineer.Graph;
using Spice86.Core.Emulator.StateSerialization;
using Spice86.Core.Emulator.StateSerialization.CfgReload;
using Spice86.Core.Emulator.VM;
using Spice86.Logging;
using Spice86.Shared.Emulator.Memory;
using Spice86.Tests.AsmFixtures;
using Spice86.Tests.Utility;

using System.Text.Json;
using System.Text.Json.Nodes;

using Xunit;

/// <summary>
/// Tests for CFG graph persistence: run a bin, capture the reload artifact, reload it into a fresh
/// machine, and assert the reconstructed graph matches the original.
///
/// Reloaded instructions start non-live by design (Option 1): liveness, current-cache membership and
/// memory-write breakpoints are coupled and are established together only by
/// <c>CurrentInstructions.SetAsCurrent</c> when execution first reaches a node. These tests therefore
/// verify structure at t=0 (ignoring liveness) and verify liveness/breakpoint behaviour only after
/// the feeder/execution path runs.
/// </summary>
public class CfgGraphReloadTest {
    /// <summary>
    /// Bins used by the precise (x1000 id, resume, breakpoint, dump-level) round-trip tests. Includes
    /// <c>lockprefix</c> so the invalid-instruction reconstruction path (which consumes more than one
    /// id per parse, see <c>CfgNodeReconstructor.ParsePreservingDumpedId</c>) is directly exercised.
    /// </summary>
    public static IEnumerable<object[]> RoundTripBins => [
        ["segpr"],
        ["divfaultloop"],
        ["selfmodifyvalue"],
        ["selfmodifycall"],
        ["selfmodifyterminator"],
        ["lockprefix"],
    ];

    /// <summary>
    /// Every bin that has a deterministic CFG graph. Running the round-trip over all of them ensures
    /// reload does not break on
    /// weird-but-tested cases (faults, interrupts, selectors, prefixes, partitioning, 386 features).
    /// <c>intchain.com</c> is excluded: it is a DOS COM file with no deterministic graph fixture.
    /// </summary>
    public static IEnumerable<object[]> AllReloadBins => new[] {
        "add", "alu_dead_flags", "bcdcnv", "bitwise", "cc_call_shapes", "cc_recursive_summary", "cc_register_leaf", "cc_stack_frames", "cmpneg", "control", "datatrnf",
        "dataflow_constant_folding", "dataflow_double_precision", "dataflow_expression_propagation",
        "dataflow_flag_definitions", "dataflow_idioms", "dataflow_interrupt_boundaries",
        "data_globals", "data_jump_tables", "data_segment_values", "data_segments", "data_tables",
        "dataflow_alias_traps", "dataflow_legality_traps", "dataflow_partial_registers", "dataflow_rewrite_traps", "dataflow_stack_save_restore", "div", "div2", "divfaultloop",
        "externalint", "flagconditions", "if_conversion", "instruction_coverage_386", "interrupt", "interrupt_contract_unseen_handler", "interrupt_contract_unseen_1c_handler", "ioports", "jmpmov", "jump1", "jump2", "linearsamesegmenteddifferent",
        "lockprefix", "mul", "partition_back_edge_fallthrough", "partition_cross_function_loop", "partition_far_dispatch", "partition_far_call_chain", "partition_far_jump_segment_change", "partition_indirect_call_jump", "partition_jump_table",
        "partition_jump_table_mixed", "partition_jump_into_function_middle", "partition_jump_to_next", "partition_mixed_activation_cycle",
        "partition_multi_entry_dominated_shared", "partition_multi_entry_irreducible_shared",
        "partition_shared_tail", "partition_sign_conditions", "partition_signed_min_compare", "partition_two_fault_handlers",
        "partition_untaken_cpuid", "partition_untested_far_indirect", "partition_untested_indirect", "rep", "returnedterminator", "romwrite", "rotate", "save_restore_pairs", "segpr", "selfmodifycall",
        "selfmodifyinstructions", "selfmodifyrep", "selfmodifyje", "selfmodifyterminator", "selfmodifyvalue", "shifts",
        "sticli", "strings", "sub", "test386",
    }.Select(name => new object[] { name });

    /// <summary>
    /// The expensive end-to-end run-vs-run check (two full executions per bin) is scoped to a
    /// representative subset rather than the full matrix: one fault bin, one selector/self-modifying
    /// bin of each shape, one prefix bin, one partition bin and one 386 bin. The cheaper no-execute
    /// structural round-trip (<see cref="ReloadedGraphMatchesOriginal"/>) still runs over every bin.
    /// </summary>
    public static IEnumerable<object[]> EndToEndBins => new[] {
        "divfaultloop", "selfmodifyvalue", "selfmodifycall", "selfmodifyterminator", "selfmodifyje",
        "partition_indirect_call_jump", "partition_jump_table", "test386",
    }.Select(name => new object[] { name });

    /// <summary>
    /// Per-bin run configuration. Mirrors the knobs the corresponding catalogue scenarios use so each bin
    /// reaches the same deterministic end state; bins not listed run with the defaults.
    /// </summary>
    private static (long MaxCycles, bool EnablePit, bool EnableA20Gate) GetBinConfig(string binName) => binName switch {
        "externalint" => (0xFFFFFFF, true, false),
        "data_segment_values" => (300000L, true, false),
        "linearsamesegmenteddifferent" => (100000L, false, true),
        "test386" => (long.MaxValue, false, false),
        _ => (100000L, false, false),
    };

    [Theory]
    [MemberData(nameof(AllReloadBins))]
    public void ReloadedGraphMatchesOriginal(string binName) {
        // Run the bin to completion and capture the reload artifact + reference graph.
        (CfgReloadDump dump, _) = CaptureDumpAndMemory(binName);
        string referenceJson = RunAndSerializeGraph(binName);

        // Reload into a fresh machine (no execution) and export.
        string reloadedJson;
        ILogger loggerService = Substitute.For<ILogger>();
        using (Spice86Creator creator = CreateCreator(binName))
        using (Spice86DependencyInjection di = creator.Create()) {
            using CfgNodeExecutionCompiler compiler = NewCompiler(loggerService);
            CfgGraphReloader reloader = new(di.Machine.CfgCpu, di.Machine.CpuState, compiler, di.CfgIdAllocator, new RecordedRunFacts());
            reloader.Reload(dump);
            reloadedJson = CfgBlocksTestJson.Serialize(di.Machine.CfgCpu.ExecutionContextManager);
        }

        // Compare structure (edges, blocks, pred/succ, sigHex disassembly) but ignore the `dead`
        // liveness flag: reloaded nodes are intentionally non-live until execution promotes them, so
        // every block reads dead at t=0. Block array order also follows BFS seeding from the
        // non-restored last-executed block, so it is normalized away.
        AssertStructurallyEqual(referenceJson, reloadedJson, ignoreDead: true);
    }

    [Theory]
    [MemberData(nameof(RoundTripBins))]
    public void ReloadedGraphReExportsToSameDump(string binName) {
        // Dump-level round-trip through the real DI path: the first run writes the reload artifact;
        // a second emulator created with ReloadCfgGraph=true reloads the graph and the
        // changed-memory snapshot exactly like production. Re-exporting must yield the original
        // dump: typed instruction edges, per-node MaxSucc, selector dispatch edges, ids, watched
        // areas and changed ranges. Unlike ReloadedGraphMatchesOriginal (which compares the lossy
        // block-graph projection), this asserts exactly what the reconstructor must restore.
        using TempFile recordedDataDirectory = new(nameof(ReloadedGraphReExportsToSameDump));

        CfgReloadDump original;
        using (Spice86Creator creator = CreateCreator(binName, recordedDataDirectory.Path, reloadCfgGraph: false))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.ProgramExecutor.Run();
            original = new CfgReloadExporter().Export(di.Machine.CfgCpu.ExecutionContextManager, null,
                di.GeneratorInputsCollector.Capture(di.Machine.CfgCpu.ExecutionContextManager).ChangedMemory, new RecordedRunFacts());
        }

        using (Spice86Creator creator = CreateCreator(binName, recordedDataDirectory.Path, reloadCfgGraph: true))
        using (Spice86DependencyInjection di = creator.Create()) {
            CfgReloadDump reExported = new CfgReloadExporter().Export(di.Machine.CfgCpu.ExecutionContextManager,
                null, di.GeneratorInputsCollector.Capture(di.Machine.CfgCpu.ExecutionContextManager).ChangedMemory, new RecordedRunFacts());
            // Records compare structurally, but the array members are reference-typed, so compare
            // the canonical (sorted) JSON the exporter already produces deterministically.
            Assert.Equal(SerializeDump(original), SerializeDump(reExported));
        }
    }

    [Theory]
    [MemberData(nameof(RoundTripBins))]
    public void ReloadRegistersEveryInstructionInTheNodeIndex(string binName) {
        // The CfgNodeIndex spans ALL nodes, observed and speculative, mirroring the live feeder path
        // where ParseAndSetAsCurrent calls NodeIndex.Insert for every parsed node (not just
        // speculative ones). If reload registered only one provenance, the index would be missing
        // entries; the explorer's convergence check (HasAddress) and the cold-path promote/discard
        // probe (GetAtAddress) would then mint duplicate nodes or fail to converge onto reloaded code.
        // Assert the invariant directly: every reconstructed instruction is findable in the index by id.
        CfgReloadDump original = CaptureDump(binName);

        using LoggerService loggerService = new();
        using Spice86Creator creator = CreateCreator(binName);
        using Spice86DependencyInjection di = creator.Create();
        using CfgNodeExecutionCompiler compiler = NewCompiler(loggerService);
        CfgGraphReloader reloader = new(di.Machine.CfgCpu, di.Machine.CpuState, compiler, di.CfgIdAllocator, new RecordedRunFacts());
        reloader.Reload(original);

        CfgNodeIndex index = di.Machine.CfgCpu.CfgNodeFeeder.NodeIndex;
        foreach (CfgReloadNodeInfo nodeInfo in original.Nodes) {
            if (nodeInfo.Type != CfgReloadNodeType.Instruction) {
                continue;
            }
            SegmentedAddress address = ParseAddress(nodeInfo.Addr);
            bool indexed = index.GetAtAddress(address).Any(node => node.Id == nodeInfo.Id);
            Assert.True(indexed,
                $"reloaded instruction id {nodeInfo.Id} at {nodeInfo.Addr} must be registered in the node index");
        }
    }

    [Theory]
    [MemberData(nameof(RoundTripBins))]
    public void ReloadPreservesIdsAndSeedsAllocator(string binName) {
        // The x1000 trick: rewrite every node/block id x as x*1000 (keeping all cross-references
        // consistent) and assert reconstruction honoured the dumped ids verbatim and seeded the
        // allocator to max(reloaded ids) + 1.
        CfgReloadDump dump = CaptureDump(binName);
        CfgReloadDump scaledDump = ScaleIds(dump, 1000);
        HashSet<int> expectedIds = new(scaledDump.Nodes.Select(n => n.Id).Concat(scaledDump.Blocks.Select(b => b.Id)));
        int maxId = expectedIds.Count == 0 ? -1 : expectedIds.Max();

        ILogger loggerService = Substitute.For<ILogger>();
        using Spice86Creator creator = CreateCreator(binName);
        using Spice86DependencyInjection di = creator.Create();
        using CfgNodeExecutionCompiler compiler = NewCompiler(loggerService);
        CfgGraphReloader reloader = new(di.Machine.CfgCpu, di.Machine.CpuState, compiler, di.CfgIdAllocator, new RecordedRunFacts());
        reloader.Reload(scaledDump);

        // Every reconstructed node/block id must be exactly the x1000 set.
        HashSet<int> actualIds = CollectAllNodeAndBlockIds(di.Machine.CfgCpu.ExecutionContextManager);
        Assert.Equal(expectedIds.OrderBy(i => i), actualIds.OrderBy(i => i));

        // The next id the live allocator hands out must be max(reloaded ids) + 1.
        int nextAllocated = di.CfgIdAllocator.AllocateId();
        Assert.Equal(maxId + 1, nextAllocated);
    }

    [Theory]
    [MemberData(nameof(RoundTripBins))]
    public void NewDiscoveryAfterReloadGetsNonCollidingId(string binName) {
        // The real cross-run concern: after reload, when the live CPU discovers a brand-new node
        // (territory not in the dump), the live allocator must not hand out an id that collides with a
        // reloaded one. Reload seeds the live allocator to max(reloaded id) + 1; reconstruction uses a
        // separate private allocator, so the live allocator is untouched until first live discovery.
        // Use the x1000 artifact so every reloaded id is huge and a colliding fresh id would be obvious.
        (CfgReloadDump dump, byte[] memoryImage) = CaptureDumpAndMemory(binName);
        CfgReloadDump scaledDump = ScaleIds(dump, 1000);
        HashSet<int> reloadedIds = new(scaledDump.Nodes.Select(n => n.Id).Concat(scaledDump.Blocks.Select(b => b.Id)));
        int maxReloadedId = reloadedIds.Max();

        ILogger loggerService = Substitute.For<ILogger>();
        using Spice86Creator creator = CreateCreator(binName);
        using Spice86DependencyInjection di = creator.Create();
        Machine machine = di.Machine;
        RestoreInstructionBytes(machine.Memory, memoryImage, scaledDump);
        using CfgNodeExecutionCompiler compiler = NewCompiler(loggerService);
        CfgGraphReloader reloader = new(machine.CfgCpu, machine.CpuState, compiler, di.CfgIdAllocator, new RecordedRunFacts());
        reloader.Reload(scaledDump);

        // Pick a scratch address with no reloaded node, plant a NOP there, and have the live feeder
        // discover it fresh (this parses through the same allocator the reloader just seeded).
        SegmentedAddress scratchAddress = FindUnusedAddress(scaledDump);
        machine.Memory.UInt8[scratchAddress.Linear] = 0x90; // NOP
        InstructionsFeeder feeder = machine.CfgCpu.CfgNodeFeeder.InstructionsFeeder;
        CfgInstruction discovered = feeder.GetInstructionFromMemory(scratchAddress);

        // It is genuinely new (not a reloaded node) and its id is past the whole reloaded id range.
        Assert.Equal(scratchAddress, discovered.Address);
        Assert.DoesNotContain(discovered.Id, reloadedIds);
        Assert.True(discovered.Id > maxReloadedId,
            $"newly discovered node id {discovered.Id} must be past the reloaded range (max {maxReloadedId})");
    }

    /// <summary>
    /// A dump containing speculative call continuations (the unobserved arm of
    /// speculative_call_continuation) restores its typed CallTo* evidence; stripping the
    /// continuation edges of the two unobserved call sites before reloading proves the
    /// reload-time rebuild pass wires them again from the observed evidence alone, without
    /// executing the arm. The unaligned <c>call g</c> and the <c>mov ah,4Ch; int 21h</c>
    /// termination site must stay continuation-free.
    /// </summary>
    [Fact]
    public void ReloadRebuildsSpeculativeCallContinuationsFromTypedEdges() {
        // The fixture settings need interrupt vectors installed away from the flat bin's segment.
        AsmRunSettings settings = new() {
            BinName = "speculative_call_continuation", MaxCycles = 200000,
            InstallInterruptVectors = true, AsmHandlersSegment = 0xD000
        };
        CfgReloadDump dump;
        byte[] memoryImage;
        using (Spice86Creator creator = new(settings, JitMode.InterpretedOnly, null))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.ProgramExecutor.Run();
            Machine capture = di.Machine;
            dump = new CfgReloadExporter().Export(capture.CfgCpu.ExecutionContextManager, null,
                di.GeneratorInputsCollector.Capture(capture.CfgCpu.ExecutionContextManager).ChangedMemory, new RecordedRunFacts());
            memoryImage = capture.Memory.ReadRam();
        }

        // The unobserved call/int sites (call f, call f2 and the AH=30h int 21h): strip their
        // CallToReturn edges so the reload rebuild is the only thing that can restore them. The
        // observed call edges - the evidence - stay.
        const string callF = "F000:0034";
        const string callF2 = "F000:003C";
        const string int21 = "F000:006F";
        HashSet<int> callSiteIds = new[] { callF, callF2, int21 }
            .Select(addr => dump.Nodes.Where(n => n.Addr == addr).Select(n => n.Id).Single())
            .ToHashSet();
        CfgReloadEdgeInfo[] strippedEdges = dump.Edges
            .Where(e => !(callSiteIds.Contains(e.From) && e.Type == nameof(InstructionSuccessorType.CallToReturn)))
            .ToArray();
        Assert.Equal(dump.Edges.Length - 3, strippedEdges.Length);
        CfgReloadDump strippedDump = dump with { Edges = strippedEdges };

        ILogger loggerService = Substitute.For<ILogger>();
        using Spice86Creator reloadCreator = new(settings, JitMode.InterpretedOnly, null);
        using Spice86DependencyInjection reloadDi = reloadCreator.Create();
        Machine machine = reloadDi.Machine;
        RestoreInstructionBytes(machine.Memory, memoryImage, strippedDump);
        using CfgNodeExecutionCompiler compiler = NewCompiler(loggerService);
        CfgGraphReloader reloader = new(machine.CfgCpu, machine.CpuState, compiler, reloadDi.CfgIdAllocator, new RecordedRunFacts());
        reloader.Reload(strippedDump);
        // The continuation pass decodes live memory, so on the DI path it runs after the image
        // load; this machine already has the image in memory, so invoke it directly.
        reloader.RebuildCallReturnEvidence();

        CfgNodeIndex index = machine.CfgCpu.CfgNodeFeeder.NodeIndex;
        AssertCallContinuation(index, callF, "F000:0037");
        AssertCallContinuation(index, callF2, "F000:003F");
        AssertCallContinuation(index, int21, "F000:0071");

        // The callee of the never-taken call g only has redirected-return evidence: no continuation.
        AssertNoCallContinuation(index, "F000:0078");
        // The int 21h termination pattern: no continuation either.
        AssertNoCallContinuation(index, "F000:0084");
    }

    /// <summary>
    /// A restored indirect site already carries its target edges, so execution never reports a
    /// new one and <c>ExploreIndirectTransfer</c> never fires: the table recognizers must run
    /// once at the site's first execution after the reload. Run 1 executes the observed arm of
    /// speculative_switch_table (every switch at index 0); the dump is stripped of the P1 site's
    /// unobserved entry F000:005D (node and edges). The scaled compare reads only the even entries,
    /// so F000:005C is never decoded in any run. Run 2 must decode the entry again when the P1
    /// site executes.
    /// </summary>
    [Fact]
    public void ReloadedIndirectSiteRunsTheTableRecognizersAtFirstExecution() {
        const string siteAddress = "F000:004F";
        const string entry1 = "F000:005D";
        const string entry2 = "F000:005D";
        using TempFile recordedDataDirectory = new(nameof(ReloadedIndirectSiteRunsTheTableRecognizersAtFirstExecution));

        using (Spice86Creator creator = new(binName: "speculative_switch_table", maxCycles: 200000,
                   jitMode: JitMode.InterpretedOnly, recordedDataDirectory: recordedDataDirectory.Path,
                   reloadCfgGraph: false))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.ProgramExecutor.Run();
        }

        string dumpPath = Directory.GetFiles(recordedDataDirectory.Path,
            "spice86dumpCfgReload.json", SearchOption.AllDirectories).Single();
        CfgReloadDump dump = JsonSerializer.Deserialize<CfgReloadDump>(
            File.ReadAllText(dumpPath), CfgReloadSerialization.Options)!;
        HashSet<int> removedIds = dump.Nodes
            .Where(n => n.Addr is entry1 or entry2)
            .Select(n => n.Id)
            .ToHashSet();
        Assert.Single(removedIds);
        CfgReloadNodeInfo[] keptNodes = dump.Nodes.Where(n => !removedIds.Contains(n.Id)).ToArray();
        CfgReloadEdgeInfo[] keptEdges = dump.Edges
            .Where(e => !removedIds.Contains(e.From) && !removedIds.Contains(e.To))
            .ToArray();
        CfgReloadBlockInfo[] keptBlocks = dump.Blocks
            .Select(b => b with { Nodes = b.Nodes.Where(id => !removedIds.Contains(id)).ToArray() })
            .Where(b => b.Nodes.Length > 0)
            .ToArray();
        File.WriteAllText(dumpPath, JsonSerializer.Serialize(
            dump with { Nodes = keptNodes, Edges = keptEdges, Blocks = keptBlocks },
            CfgReloadSerialization.Options));

        using (Spice86Creator creator = new(binName: "speculative_switch_table", maxCycles: 200000,
                   jitMode: JitMode.InterpretedOnly, recordedDataDirectory: recordedDataDirectory.Path,
                   reloadCfgGraph: true))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.ProgramExecutor.Run();
            CfgNodeIndex index = di.Machine.CfgCpu.CfgNodeFeeder.NodeIndex;
            foreach (string entry in new[] { entry1, entry2 }) {
                Assert.True(index.GetAtAddress(ParseAddress(entry)).Any(),
                    $"table entry {entry} must be decoded again once the restored site {siteAddress} executes");
            }
        }
    }

    /// <summary>
    /// A reloaded graph carries no anchor dependents: they are registered lazily, the first time
    /// each restored observed instruction executes its anchor walk. Stripping the Normal edge from
    /// the speculative <c>call near DI</c> site to cb_a before reloading proves the second run
    /// re-registers and re-evaluates the site's register dependent: the edge is rebuilt from the
    /// anchor's walk, without which nothing would propose the target again. The observed arm of
    /// speculative_anchor_values runs with the selector byte at its default, so the call arm stays
    /// speculative and only anchor evaluations reach the callbacks.
    /// </summary>
    [Fact]
    public void ReloadedAnchorRegistersItsSiteAgainAtFirstExecution() {
        using TempFile recordedDataDirectory = new(nameof(ReloadedAnchorRegistersItsSiteAgainAtFirstExecution));

        using (Spice86Creator creator = new(binName: "speculative_anchor_values", maxCycles: 0x4000,
                   jitMode: JitMode.InterpretedOnly, recordedDataDirectory: recordedDataDirectory.Path,
                   reloadCfgGraph: false))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.ProgramExecutor.Run();
        }

        // S = F000:0132 `call near DI`, the s1_dispatch call arm: speculative on the observed arm.
        // T = F000:01BD cb_a, proposed for S only by the anchor's register dependent (DI = cb_a
        // when the second s1_dispatch call executes). Remove only that Normal edge, keep the nodes.
        const string siteAddress = "F000:0132";
        const string targetAddress = "F000:01BD";
        // The recorded-data root is per-program: the dump lands in a subdirectory of it.
        string dumpPath = Directory.GetFiles(recordedDataDirectory.Path,
            "spice86dumpCfgReload.json", SearchOption.AllDirectories).Single();
        CfgReloadDump dump = JsonSerializer.Deserialize<CfgReloadDump>(
            File.ReadAllText(dumpPath), CfgReloadSerialization.Options)!;
        int siteId = dump.Nodes.Where(n => n.Addr == siteAddress).Select(n => n.Id).Single();
        int targetId = dump.Nodes.Where(n => n.Addr == targetAddress).Select(n => n.Id).Single();
        CfgReloadEdgeInfo[] strippedEdges = dump.Edges
            .Where(e => !(e.From == siteId && e.To == targetId
                          && e.Type == nameof(InstructionSuccessorType.Normal)))
            .ToArray();
        Assert.Equal(dump.Edges.Length - 1, strippedEdges.Length);
        File.WriteAllText(dumpPath, JsonSerializer.Serialize(
            dump with { Edges = strippedEdges }, CfgReloadSerialization.Options));

        using (Spice86Creator creator = new(binName: "speculative_anchor_values", maxCycles: 0x4000,
                   jitMode: JitMode.InterpretedOnly, recordedDataDirectory: recordedDataDirectory.Path,
                   reloadCfgGraph: true))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.ProgramExecutor.Run();
            CfgNodeIndex index = di.Machine.CfgCpu.CfgNodeFeeder.NodeIndex;

            CfgInstruction site = index.GetAtAddress(ParseAddress(siteAddress)).Single();
            Assert.True(site.IsSpeculative, $"site {siteAddress} must stay speculative on the observed arm");
            Assert.True(
                site.SuccessorsPerType.TryGetValue(InstructionSuccessorType.Normal, out ISet<ICfgNode>? successors)
                && successors.Any(successor => successor.Address == ParseAddress(targetAddress)),
                $"speculative site {siteAddress} must reach {targetAddress} again after reload");

            // The first instruction of the image is a plain restored node before every anchor:
            // its one-shot walk ran at first execution and found nothing, so the flag is cleared.
            CfgInstruction first = index.GetAtAddress(new SegmentedAddress(0xF000, 0x0000)).Single();
            Assert.False(first.HasDiscoveryDependents,
                "a restored instruction whose walk found no dependents must not keep paying the per-execution test");
        }
    }

    /// <summary>
    /// A reloaded instruction is non-live until execution promotes it. The record-array walk must
    /// still read a non-live restored node when every byte of its signature is fixed and equals
    /// memory. Run 1 executes the selector-0 arm of speculative_record_array; the dump keeps only
    /// the site's observed edge to h_c10. Run 2 selects arm2: find_c's arm1 nodes are restored and
    /// never re-executed, yet the walk must read them (their bytes still equal memory) to propose
    /// list_c1's records h_c11 and arm2's h_c20 when the site links its new observed target h_c21.
    /// </summary>
    [Fact]
    public void ReloadedRecordListPathWhoseBytesEqualMemoryIsWalked() {
        using TempFile recordedDataDirectory = new(nameof(ReloadedRecordListPathWhoseBytesEqualMemoryIsWalked));
        StripRecordArraySiteEdges(recordedDataDirectory, out string siteAddress);

        using (Spice86Creator creator = new(binName: "speculative_record_array", maxCycles: 0x8000,
                   jitMode: JitMode.InterpretedOnly, recordedDataDirectory: recordedDataDirectory.Path,
                   reloadCfgGraph: true))
        using (Spice86DependencyInjection di = creator.Create()) {
            Machine machine = di.Machine;
            // Selector 1: run 2 takes arm2, so arm1's restored nodes never re-execute and stay
            // non-live. Written after Create: the image is loaded and the graph reloaded already.
            machine.Memory.UInt8[0, 0x0500] = 0x01;
            di.ProgramExecutor.Run();

            CfgNodeIndex index = machine.CfgCpu.CfgNodeFeeder.NodeIndex;
            CfgInstruction site = index.GetAtAddress(ParseAddress(siteAddress)).Single();
            Assert.True(
                site.SuccessorsPerType.TryGetValue(InstructionSuccessorType.Normal, out ISet<ICfgNode>? successors)
                && successors.Any(successor => successor.Address == ParseAddress("F000:804D"))
                && successors.Any(successor => successor.Address == ParseAddress("F000:8052")),
                $"site {siteAddress} must reach h_c11 and h_c20 again after reload: both record lists were walked");
            // h_c10's restored edge and run 2's observed target h_c21 are in the record union.
            Assert.Contains(successors, successor => successor.Address == ParseAddress("F000:8048"));
            Assert.Contains(successors, successor => successor.Address == ParseAddress("F000:8057"));

            CfgInstruction arm1MovDi = index.GetAtAddress(new SegmentedAddress(0xF000, 0x0234)).Single();
            Assert.False(arm1MovDi.IsLive,
                "arm1 was never executed in run 2: the walk used restored bytes without promoting them");
        }
    }

    /// <summary>
    /// Same reload scenario, but the low immediate byte of the restored <c>mov DI,0x03F8</c> no
    /// longer equals memory: the node is not what it decoded as, so the walk must skip the arm1
    /// path. The observed restored target h_c10 is then not among the records the arm2 list reads,
    /// the site is refused and no new target edge is proposed.
    /// </summary>
    [Fact]
    public void ReloadedRecordListPathWithAChangedByteIsNotWalked() {
        using TempFile recordedDataDirectory = new(nameof(ReloadedRecordListPathWithAChangedByteIsNotWalked));
        StripRecordArraySiteEdges(recordedDataDirectory, out string siteAddress);

        using (Spice86Creator creator = new(binName: "speculative_record_array", maxCycles: 0x8000,
                   jitMode: JitMode.InterpretedOnly, recordedDataDirectory: recordedDataDirectory.Path,
                   reloadCfgGraph: true))
        using (Spice86DependencyInjection di = creator.Create()) {
            Machine machine = di.Machine;
            machine.Memory.UInt8[0, 0x0500] = 0x01;
            // Change the low immediate byte of F000:0234 (BF F8 03) without firing breakpoints.
            machine.Memory.SneakilyWrite(0xF0235, 0xF9);
            di.ProgramExecutor.Run();

            CfgNodeIndex index = machine.CfgCpu.CfgNodeFeeder.NodeIndex;
            CfgInstruction site = index.GetAtAddress(ParseAddress(siteAddress)).Single();
            Assert.False(
                site.SuccessorsPerType.TryGetValue(InstructionSuccessorType.Normal, out ISet<ICfgNode>? successors)
                && (successors.Any(successor => successor.Address == ParseAddress("F000:804D"))
                    || successors.Any(successor => successor.Address == ParseAddress("F000:8052"))),
                $"site {siteAddress} must not gain record targets: the changed arm1 node kept the walk off list_c1");
        }
    }

    /// <summary>
    /// Runs speculative_record_array once on selector 0 to produce the reload dump, then strips
    /// every Normal edge from the P3 site F000:00C6 except the observed one to h_c10 (F000:8048),
    /// so run 2's record-array walk is the only thing that can re-propose h_c11, h_c20 and h_c21.
    /// </summary>
    private static void StripRecordArraySiteEdges(TempFile recordedDataDirectory, out string siteAddress) {
        using (Spice86Creator creator = new(binName: "speculative_record_array", maxCycles: 0x8000,
                   jitMode: JitMode.InterpretedOnly, recordedDataDirectory: recordedDataDirectory.Path,
                   reloadCfgGraph: false))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.ProgramExecutor.Run();
        }

        const string site = "F000:00C6";
        siteAddress = site;
        const string keptTargetAddress = "F000:8048";
        // The recorded-data root is per-program: the dump lands in a subdirectory of it.
        string dumpPath = Directory.GetFiles(recordedDataDirectory.Path,
            "spice86dumpCfgReload.json", SearchOption.AllDirectories).Single();
        CfgReloadDump dump = JsonSerializer.Deserialize<CfgReloadDump>(
            File.ReadAllText(dumpPath), CfgReloadSerialization.Options)
            ?? throw new InvalidOperationException("the cfg reload dump must deserialize");
        int siteId = dump.Nodes.Where(n => n.Addr == site).Select(n => n.Id).Single();
        int keptTargetId = dump.Nodes.Where(n => n.Addr == keptTargetAddress).Select(n => n.Id).Single();
        CfgReloadEdgeInfo[] strippedEdges = dump.Edges
            .Where(e => !(e.From == siteId && e.Type == nameof(InstructionSuccessorType.Normal)
                          && e.To != keptTargetId))
            .ToArray();
        // h_c11, h_c20 and h_c21 edges removed; h_c10's observed edge kept.
        Assert.Equal(dump.Edges.Length - 3, strippedEdges.Length);
        File.WriteAllText(dumpPath, JsonSerializer.Serialize(
            dump with { Edges = strippedEdges }, CfgReloadSerialization.Options));
    }

    private static void AssertCallContinuation(CfgNodeIndex index, string callSiteAddr, string continuationAddr) {
        CfgInstruction callSite = index.GetAtAddress(ParseAddress(callSiteAddr)).Single();
        SegmentedAddress continuation = ParseAddress(continuationAddr);
        Assert.True(callSite.SuccessorsPerType.TryGetValue(InstructionSuccessorType.CallToReturn, out ISet<ICfgNode>? targets)
            && targets.Any(target => target.Address == continuation),
            $"call site {callSiteAddr} must have a CallToReturn edge to {continuationAddr} after reload");
    }

    private static void AssertNoCallContinuation(CfgNodeIndex index, string callSiteAddr) {
        CfgInstruction callSite = index.GetAtAddress(ParseAddress(callSiteAddr)).Single();
        Assert.False(callSite.SuccessorsPerType.TryGetValue(InstructionSuccessorType.CallToReturn, out ISet<ICfgNode>? targets)
            && targets.Count > 0,
            $"call site {callSiteAddr} must not have a CallToReturn edge after reload");
    }

    /// <summary>
    /// Returns a segmented address whose offset is not occupied by any reloaded instruction node, so a
    /// freshly planted instruction there is discovered (not matched against a reloaded node).
    /// </summary>
    private static SegmentedAddress FindUnusedAddress(CfgReloadDump dump) {
        HashSet<SegmentedAddress> usedAddresses = new(dump.Nodes.Select(n => ParseAddress(n.Addr)));
        // Same segment as the program (0x170) keeps the address in plain conventional RAM; walk offsets
        // until one is free. Bins are tiny, so a free slot is found almost immediately.
        for (ushort offset = 0x1000; offset < 0x2000; offset++) {
            SegmentedAddress candidate = new(0x170, offset);
            if (!usedAddresses.Contains(candidate)) {
                return candidate;
            }
        }
        throw new InvalidOperationException("No unused scratch address found for the discovery test");
    }

    [Theory]
    [MemberData(nameof(RoundTripBins))]
    public void ResumeAfterReloadReconnectsAndPromotesToLive(string binName) {
        // Prove resumed execution reuses the reloaded PreviousInstructions node (facts 2 and 3) and
        // that promotion goes through SetAsCurrent, which makes the node live AND current together.
        // Use the x1000 artifact so the reused node's id is unmistakably the reloaded one.
        (CfgReloadDump dump, byte[] memoryImage) = CaptureDumpAndMemory(binName);
        CfgReloadDump scaledDump = ScaleIds(dump, 1000);
        SegmentedAddress entryAddress = ParseAddress(scaledDump.EntryPoints[0]);
        int expectedReloadedId = scaledDump.Nodes
            .Where(n => n.Type == CfgReloadNodeType.Instruction && ParseAddress(n.Addr) == entryAddress)
            .Select(n => n.Id)
            .Single();

        ILogger loggerService = Substitute.For<ILogger>();
        using Spice86Creator creator = CreateCreator(binName);
        using Spice86DependencyInjection di = creator.Create();
        Machine machine = di.Machine;
        // Put the dump-time bytes in place so the entry node matches memory and is reused on resume.
        RestoreInstructionBytes(machine.Memory, memoryImage, scaledDump);
        using CfgNodeExecutionCompiler compiler = NewCompiler(loggerService);
        CfgGraphReloader reloader = new(machine.CfgCpu, machine.CpuState, compiler, di.CfgIdAllocator, new RecordedRunFacts());
        reloader.Reload(scaledDump);

        InstructionsFeeder feeder = machine.CfgCpu.CfgNodeFeeder.InstructionsFeeder;
        // Before resume: reloaded node exists but is non-live and not in the current cache.
        Assert.Null(feeder.CurrentInstructions.GetAtAddress(entryAddress));

        // Drive the exact feeder path resumed execution uses.
        CfgInstruction resumed = feeder.GetInstructionFromMemory(entryAddress);

        // It must be the reloaded instance (reused, not re-parsed) and now live + current.
        Assert.Equal(expectedReloadedId, resumed.Id);
        Assert.True(resumed.IsLive);
        CfgInstruction? current = feeder.CurrentInstructions.GetAtAddress(entryAddress);
        Assert.NotNull(current);
        Assert.Same(resumed, current);
    }

    [Theory]
    [MemberData(nameof(RoundTripBins))]
    public void PromotedReloadedNodeHasMemoryWriteBreakpoint(string binName) {
        // The invariant under test: a reloaded node, once live, has its memory-write breakpoints
        // installed. We prove it behaviourally: after promotion, writing a different byte over the
        // instruction must evict it (clear from the current cache and flip it non-live). If no
        // breakpoint had been installed, the write would go unnoticed and the node would stay live.
        (CfgReloadDump dump, byte[] memoryImage) = CaptureDumpAndMemory(binName);
        SegmentedAddress entryAddress = ParseAddress(dump.EntryPoints[0]);

        ILogger loggerService = Substitute.For<ILogger>();
        using Spice86Creator creator = CreateCreator(binName);
        using Spice86DependencyInjection di = creator.Create();
        Machine machine = di.Machine;
        RestoreInstructionBytes(machine.Memory, memoryImage, dump);
        using CfgNodeExecutionCompiler compiler = NewCompiler(loggerService);
        CfgGraphReloader reloader = new(machine.CfgCpu, machine.CpuState, compiler, di.CfgIdAllocator, new RecordedRunFacts());
        reloader.Reload(dump);

        InstructionsFeeder feeder = machine.CfgCpu.CfgNodeFeeder.InstructionsFeeder;
        CfgInstruction resumed = feeder.GetInstructionFromMemory(entryAddress);
        Assert.True(resumed.IsLive);
        Assert.Same(resumed, feeder.CurrentInstructions.GetAtAddress(entryAddress));

        // Overwrite the opcode byte (a non-null signature byte, hence breakpointed) with a different
        // value. This goes through the memory write path and must trip the instruction's breakpoint.
        uint opcodeAddress = entryAddress.Linear;
        byte originalByte = machine.Memory.UInt8[opcodeAddress];
        machine.Memory.UInt8[opcodeAddress] = (byte)(originalByte ^ 0xFF);

        // Breakpoint fired => node evicted: no longer current and no longer live.
        Assert.Null(feeder.CurrentInstructions.GetAtAddress(entryAddress));
        Assert.False(resumed.IsLive);
    }

    [Theory]
    [InlineData(1, 0x0012, false)]
    [InlineData(2, 0x0000, true)]
    public void ReloadedSpeculativeSelfModificationReconciles(byte selector, ushort expectedAx, bool expectPoison) {
        using TempFile recordedDataDirectory = new(nameof(ReloadedSpeculativeSelfModificationReconciles));
        const string binName = "speculative_reload_immediate";
        SegmentedAddress target = new(0xF000, 0x0100);
        using (Spice86Creator creator = CreateCreator(binName, recordedDataDirectory.Path, reloadCfgGraph: false))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.Machine.Memory.UInt8[0, 0x0500] = 0;
            di.ProgramExecutor.Run();
            CfgInstruction speculativeTarget = Assert.Single(di.Machine.CfgCpu.CfgNodeFeeder.NodeIndex.GetAtAddress(target));
            Assert.True(speculativeTarget.IsSpeculative, "the untaken arm must be in the dump as a speculative node");
        }
        using (Spice86Creator creator = CreateCreator(binName, recordedDataDirectory.Path, reloadCfgGraph: true))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.Machine.Memory.UInt8[0, 0x0500] = selector;
            di.ProgramExecutor.Run();
            Assert.Equal(expectedAx, di.Machine.Memory.UInt16[0, 0x0400]);
            Assert.Equal(expectPoison, di.Machine.CfgCpu.CfgNodeFeeder.NodeIndex.PoisonSet.Contains(target));
        }
    }

    [Fact]
    public void HardwareInterruptDeliveriesSurviveDumpAndReload() {
        // externalint delivers hardware interrupts (the PIT raises IRQ0) during its run, so the
        // exported dump must carry the (vector, handler) pairs; after reload the live set holds
        // them again, and a subsequent export serializes the same list.
        const string binName = "externalint";
        using TempFile recordedDataDirectory = new(nameof(HardwareInterruptDeliveriesSurviveDumpAndReload));

        CfgReloadDump original;
        using (Spice86Creator creator = CreateCreator(binName, recordedDataDirectory.Path, reloadCfgGraph: false))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.ProgramExecutor.Run();
            original = new CfgReloadExporter().Export(di.Machine.CfgCpu.ExecutionContextManager, null,
                di.GeneratorInputsCollector.Capture(di.Machine.CfgCpu.ExecutionContextManager).ChangedMemory, new RecordedRunFacts());
        }

        Assert.NotNull(original.HardwareInterruptDeliveries);
        Assert.NotEmpty(original.HardwareInterruptDeliveries);

        using (Spice86Creator creator = CreateCreator(binName, recordedDataDirectory.Path, reloadCfgGraph: true))
        using (Spice86DependencyInjection di = creator.Create()) {
            // The live manager holds the restored pairs before any new interrupt is delivered.
            ExecutionContextManager manager = di.Machine.CfgCpu.ExecutionContextManager;
            string[] expected = original.HardwareInterruptDeliveries;
            string[] restored = manager.HardwareInterruptDeliveries
                .Select(delivery => $"{delivery.Vector:X2}={delivery.Target}")
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(expected, restored);

            CfgReloadDump reExported = new CfgReloadExporter().Export(manager, null,
                di.GeneratorInputsCollector.Capture(manager).ChangedMemory, new RecordedRunFacts());
            Assert.Equal(expected, reExported.HardwareInterruptDeliveries);
        }
    }

    [Fact]
    public void OldDumpWithoutDeliveriesReloadsEmpty() {
        // A dump written before the field existed deserializes it as null: reload must restore an
        // empty delivery set instead of failing.
        CfgReloadDump dump = CaptureDump("segpr") with { HardwareInterruptDeliveries = null };

        ILogger loggerService = Substitute.For<ILogger>();
        using Spice86Creator creator = CreateCreator("segpr");
        using Spice86DependencyInjection di = creator.Create();
        using CfgNodeExecutionCompiler compiler = NewCompiler(loggerService);
        CfgGraphReloader reloader = new(di.Machine.CfgCpu, di.Machine.CpuState, compiler, di.CfgIdAllocator, new RecordedRunFacts());
        reloader.Reload(dump);

        Assert.Empty(di.Machine.CfgCpu.ExecutionContextManager.HardwareInterruptDeliveries);
    }

    [Theory]
    [MemberData(nameof(EndToEndBins))]
    public void EndToEndReloadThenRunMatchesCleanRun(string binName) {
        // Faithful full-feature check through the real DI path: a clean run vs. a run that first
        // reloads the dumped graph (ReloadCfgGraph=true) and then executes from the reset vector.
        // Both must end with identical memory AND an identical CFG graph (including liveness), proving
        // reload neither corrupts execution nor breaks self-modifying-code detection: reloaded nodes
        // are promoted (live + breakpoint) as execution reaches them, exactly like a fresh discovery.
        using TempFile recordedDataDirectory = new(nameof(EndToEndReloadThenRunMatchesCleanRun));

        // Clean run: produces the dump (spice86dumpCfgReload.json) and the reference state.
        byte[] referenceMemory;
        string referenceGraph;
        using (Spice86Creator creator = CreateCreator(binName, recordedDataDirectory.Path, reloadCfgGraph: false))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.ProgramExecutor.Run();
            referenceMemory = di.Machine.Memory.ReadRam();
            referenceGraph = CfgBlocksTestJson.Serialize(di.Machine.CfgCpu.ExecutionContextManager);
        }

        // Reload-then-run: reloads the dumped graph at startup, then runs to completion.
        byte[] reloadedMemory;
        string reloadedGraph;
        using (Spice86Creator creator = CreateCreator(binName, recordedDataDirectory.Path, reloadCfgGraph: true))
        using (Spice86DependencyInjection di = creator.Create()) {
            di.ProgramExecutor.Run();
            reloadedMemory = di.Machine.Memory.ReadRam();
            reloadedGraph = CfgBlocksTestJson.Serialize(di.Machine.CfgCpu.ExecutionContextManager);
        }

        Assert.Equal(referenceMemory, reloadedMemory);
        // Full equality including `dead`: both ran to completion, so liveness must converge too.
        AssertStructurallyEqual(referenceGraph, reloadedGraph);
    }

    private static Spice86Creator CreateCreator(string binName) {
        (long maxCycles, bool enablePit, bool enableA20Gate) = GetBinConfig(binName);
        return new Spice86Creator(binName: binName, maxCycles: maxCycles, enablePit: enablePit,
            enableA20Gate: enableA20Gate, jitMode: JitMode.InterpretedOnly);
    }

    private static Spice86Creator CreateCreator(string binName, string recordedDataDirectory, bool reloadCfgGraph) {
        (long maxCycles, bool enablePit, bool enableA20Gate) = GetBinConfig(binName);
        return new Spice86Creator(binName: binName, maxCycles: maxCycles, enablePit: enablePit,
            enableA20Gate: enableA20Gate, jitMode: JitMode.InterpretedOnly,
            recordedDataDirectory: recordedDataDirectory, reloadCfgGraph: reloadCfgGraph);
    }

    private static string RunAndSerializeGraph(string binName) {
        using Spice86Creator creator = CreateCreator(binName);
        using Spice86DependencyInjection di = creator.Create();
        di.ProgramExecutor.Run();
        return CfgBlocksTestJson.Serialize(di.Machine.CfgCpu.ExecutionContextManager);
    }

    private static CfgReloadDump CaptureDump(string binName) => CaptureDumpAndMemory(binName).Dump;

    private static (CfgReloadDump Dump, byte[] Memory) CaptureDumpAndMemory(string binName) {
        using Spice86Creator creator = CreateCreator(binName);
        using Spice86DependencyInjection di = creator.Create();
        di.ProgramExecutor.Run();
        Machine machine = di.Machine;
        CfgReloadDump dump = new CfgReloadExporter().Export(machine.CfgCpu.ExecutionContextManager, null, di.GeneratorInputsCollector.Capture(machine.CfgCpu.ExecutionContextManager).ChangedMemory, new RecordedRunFacts());
        return (dump, machine.Memory.ReadRam());
    }

    private static SegmentedAddress ParseAddress(string addr) {
        Assert.True(SegmentedAddress.TryParse(addr, out SegmentedAddress? parsed));
        return parsed.GetValueOrDefault();
    }

    /// <summary>
    /// Writes the dump-time bytes covering each instruction node into memory, so the feeder's
    /// memory-matching reuses the reloaded node on resume. Only instruction byte ranges are written
    /// (not the whole RAM image) to avoid writing into read-only mapped regions such as the VGA ROM.
    /// </summary>
    private static void RestoreInstructionBytes(IMemory memory, byte[] memoryImage, CfgReloadDump dump) {
        foreach (CfgReloadNodeInfo node in dump.Nodes) {
            if (node.Bytes is null) {
                continue;
            }
            if (!SegmentedAddress.TryParse(node.Addr, out SegmentedAddress? parsed)) {
                continue;
            }
            uint linear = parsed.GetValueOrDefault().Linear;
            int length = node.Bytes.Length / 2;
            for (int i = 0; i < length && linear + i < memoryImage.Length; i++) {
                memory.UInt8[(uint)(linear + i)] = memoryImage[linear + i];
            }
        }
    }

    private static CfgNodeExecutionCompiler NewCompiler(ILogger loggerService) {
        return new CfgNodeExecutionCompiler(new CfgNodeExecutionCompilerMonitor(loggerService), loggerService, JitMode.InterpretedOnly, TestJitSettings.Rewriter, TestJitSettings.GeneratorIr);
    }

    private static string SerializeDump(CfgReloadDump dump) {
        return JsonSerializer.Serialize(dump, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// Compares two CFG block graph JSON documents structurally, ignoring intentionally non-restored
    /// runtime fields and array orderings that depend on the (non-restored) last-executed block.
    /// </summary>
    private static void AssertStructurallyEqual(string referenceJson, string reloadedJson, bool ignoreDead = false) {
        string expected = Normalize(referenceJson, ignoreDead);
        string actual = Normalize(reloadedJson, ignoreDead);
        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// Removes the non-restored runtime fields and canonicalizes order-sensitive arrays so two graphs
    /// that differ only by BFS-seeding order compare equal. When <paramref name="ignoreDead"/> is set,
    /// also drops the memory-derived <c>dead</c> liveness flag from each block.
    /// </summary>
    private static string Normalize(string json, bool ignoreDead) {
        JsonObject? root = (JsonObject?)JsonNode.Parse(json);
        if (root is null) {
            return json;
        }
        root.Remove("currentContextDepth");
        root.Remove("currentContextEntryPoint");
        root.Remove("lastExecutedAddress");
        root.Remove("lastExecutedBlockId");

        // entryPointAddresses ordering follows discovery order, which the dump does not preserve, so
        // sort it for a stable comparison.
        if (root["entryPointAddresses"] is JsonArray entryPoints) {
            root["entryPointAddresses"] = SortStringArray(entryPoints);
        }

        // Sort blocks by id so BFS array order does not matter.
        if (root["blocks"] is JsonArray blocks) {
            if (ignoreDead) {
                foreach (JsonNode? block in blocks) {
                    (block as JsonObject)?.Remove("dead");
                }
            }
            root["blocks"] = SortArrayByInt(blocks, "id");
        }
        // Partitions are derived; their block lists are sets, so sort for stable comparison.
        if (root["partitions"] is JsonArray partitions) {
            foreach (JsonNode? partition in partitions) {
                if (partition is not JsonObject partitionObject) {
                    continue;
                }
                if (partitionObject["blocks"] is JsonArray partitionBlocks) {
                    partitionObject["blocks"] = SortIntArray(partitionBlocks);
                }
            }
            root["partitions"] = SortArrayByInt(partitions, "id");
        }
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static JsonArray SortArrayByInt(JsonArray array, string key) {
        List<JsonNode?> ordered = array.OrderBy(node => node?[key]?.GetValue<int>() ?? 0).ToList();
        JsonArray result = new();
        foreach (JsonNode? node in ordered) {
            result.Add(node?.DeepClone());
        }
        return result;
    }

    private static JsonArray SortIntArray(JsonArray array) {
        List<int> values = array.Select(node => node?.GetValue<int>() ?? 0).OrderBy(value => value).ToList();
        JsonArray result = new();
        foreach (int value in values) {
            result.Add(value);
        }
        return result;
    }

    private static JsonArray SortStringArray(JsonArray array) {
        List<string> values = array.Select(node => node?.GetValue<string>() ?? string.Empty)
            .OrderBy(value => value, StringComparer.Ordinal).ToList();
        JsonArray result = new();
        foreach (string value in values) {
            result.Add(value);
        }
        return result;
    }

    private static HashSet<int> CollectAllNodeAndBlockIds(ExecutionContextManager contextManager) {
        // Reuse the production traversal helper so the test's reachability definition matches the
        // exporter's (Successors + Predecessors) by construction.
        IEnumerable<ICfgNode> seeds = contextManager.ExecutionContextEntryPoints.Values
            .SelectMany(entrySet => entrySet);
        HashSet<int> ids = new();
        foreach (ICfgNode node in DepthFirstSearch.Enumerate(seeds, n => n.Successors.Concat(n.Predecessors))) {
            ids.Add(node.Id);
            if (node.ContainingBlock is CfgBlock block) {
                ids.Add(block.Id);
            }
        }
        return ids;
    }

    private static CfgReloadDump ScaleIds(CfgReloadDump dump, int factor) {
        CfgReloadNodeInfo[] nodes = dump.Nodes.Select(n => n with { Id = n.Id * factor }).ToArray();
        CfgReloadBlockInfo[] blocks = dump.Blocks.Select(b => b with {
            Id = b.Id * factor,
            Nodes = b.Nodes.Select(id => id * factor).ToArray()
        }).ToArray();
        // IdAllocatorNext is max(id) + 1, not an id, so it must be recomputed from the scaled ids
        // rather than multiplied (which would yield max*factor + factor instead of max*factor + 1).
        int maxScaledId = nodes.Select(n => n.Id).Concat(blocks.Select(b => b.Id)).DefaultIfEmpty(-1).Max();
        return dump with {
            IdAllocatorNext = maxScaledId + 1,
            Nodes = nodes,
            Edges = dump.Edges.Select(e => e with { From = e.From * factor, To = e.To * factor }).ToArray(),
            Blocks = blocks
        };
    }
}
