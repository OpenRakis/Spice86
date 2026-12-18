namespace Spice86.Core.Emulator.StateSerialization.CfgReload;

using System.Text.Json.Serialization;

/// <summary>
/// Machine-oriented serialization of the CFG CPU instruction graph, used to reload the graph into
/// live emulator state on a subsequent run. This is intentionally a separate artifact from the
/// LLM-token-optimized <see cref="CfgCpuGraph"/> block dump: it carries the data required for an
/// exact reconstruction (per-node bytes, full typed edge tables, ordered block membership) that
/// would otherwise bloat the human/LLM dump.
/// </summary>
internal sealed record CfgReloadDump {
    /// <summary>
    /// Value the live <c>SequentialIdAllocator</c> is seeded to after reload (<c>maxId + 1</c>), so
    /// resumed execution never hands out an id that collides with a reloaded node.
    /// </summary>
    [JsonPropertyName("idAllocatorNext")] public required int IdAllocatorNext { get; init; }

    /// <summary>Entry-point addresses (<c>segment:offset</c>) resolved to nodes after reconstruction.</summary>
    [JsonPropertyName("entryPoints")] public required string[] EntryPoints { get; init; }

    /// <summary>All reachable nodes (instructions and selectors), with ids preserved verbatim.</summary>
    [JsonPropertyName("nodes")] public required CfgReloadNodeInfo[] Nodes { get; init; }

    /// <summary>All typed instruction-level edges between nodes.</summary>
    [JsonPropertyName("edges")] public required CfgReloadEdgeInfo[] Edges { get; init; }

    /// <summary>Ordered block membership; authoritative on import (blocks are rebuilt from this).</summary>
    [JsonPropertyName("blocks")] public required CfgReloadBlockInfo[] Blocks { get; init; }

    /// <summary>
    /// Addresses proven byte-unstable between explore-time and execution-time.
    /// Speculation permanently stops at these addresses. Persisted to make poisoning monotonic
    /// across runs (a speculative-only instability leaves no graph trace otherwise).
    /// </summary>
    [JsonPropertyName("poisonedAddresses")] public string[]? PoisonedAddresses { get; init; }

    /// <summary>
    /// The <c>(vector, handler)</c> pairs the generated hardware interrupt dispatch may target: every
    /// hardware interrupt delivered during the run and every discovered guest handler install of a
    /// hardware vector, serialized as <c>"VV=SEG:OFF"</c> entries sorted ordinally; omitted when empty.
    /// </summary>
    [JsonPropertyName("hardwareInterruptDispatchTargets")] public string[]? HardwareInterruptDispatchTargets { get; init; }

    /// <summary>
    /// The entry addresses a terminate resumed at through a batch launch, as
    /// <c>segment:offset</c> strings sorted ordinally; omitted when empty. Optional: dumps
    /// written before this field existed carry none.
    /// </summary>
    [JsonPropertyName("terminateResumeTargets")] public string[]? TerminateResumeTargets { get; init; }

    /// <summary>Whether the program set or created the current PSP itself during the run.</summary>
    [JsonPropertyName("programSetCurrentPsp")] public bool ProgramSetCurrentPsp { get; init; }

    /// <summary>Whether a mouse user subroutine with a non-zero address was registered during
    /// the run.</summary>
    [JsonPropertyName("mouseUserSubroutineRegistered")] public bool MouseUserSubroutineRegistered { get; init; }

    /// <summary>
    /// Merged <c>[start, end)</c> physical-address ranges the loaded images occupied, as
    /// <c>"0xSTART-0xEND"</c> pairs; omitted when nothing was watched.
    /// </summary>
    [JsonPropertyName("watchedAreas")] public string[]? WatchedAreas { get; init; }

    /// <summary>
    /// Merged <c>[start, end)</c> physical-address ranges of image bytes the program changed after
    /// its loader finished, as <c>"0xSTART-0xEND"</c> pairs; omitted when nothing changed.
    /// </summary>
    [JsonPropertyName("changedRanges")] public string[]? ChangedRanges { get; init; }
}
