namespace Spice86.Core.Emulator.StateSerialization.CfgReload;

using System.Text.Json.Serialization;

/// <summary>
/// A single CFG node. <c>type</c> is <c>"instruction"</c> or <c>"selector"</c>. <c>bytes</c> is the
/// per-node sigHex (the byte image with <c>__</c> for modified-immediate fields read from memory at
/// runtime); absent for selectors. <c>maxSucc</c> is the runtime-mutated successor cap; absent for
/// selectors and for instructions whose cap is unbounded (<c>null</c>).
/// </summary>
internal sealed record CfgReloadNodeInfo {
    [JsonPropertyName("id")] public required int Id { get; init; }
    [JsonPropertyName("type")] public required string Type { get; init; }
    [JsonPropertyName("addr")] public required string Addr { get; init; }
    [JsonPropertyName("bytes")] public string? Bytes { get; init; }
    [JsonPropertyName("maxSucc")] public int? MaxSucc { get; init; }

    /// <summary>
    /// True when the node was speculatively decoded but never confirmed by execution.
    /// Null (omitted) means observed. Restoring this flag on reload lets the block-level
    /// <c>_speculativeCounter</c> reconstruct correctly from contained nodes.
    /// </summary>
    [JsonPropertyName("speculative")] public bool? Speculative { get; init; }

    /// <summary>
    /// The addresses a return instruction went to as a jump, as <c>segment:offset</c> strings sorted
    /// ordinally; omitted when empty. Optional: dumps written before this field existed carry none.
    /// </summary>
    [JsonPropertyName("returnJumpTargets")] public string[]? ReturnJumpTargets { get; init; }
}
