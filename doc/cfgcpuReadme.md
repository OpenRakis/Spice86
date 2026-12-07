# CFG CPU

## Overview

The CFG CPU builds a Control Flow Graph of x86 instructions as it executes them. The primary goal is to produce execution traces suitable for code generation, with particular attention to self-modifying code and hardware interrupt isolation.

By recording execution as a graph, the system captures:
- Actual program paths as they happen
- All observed instruction variants at each address (self-modifying code becomes graph branches)
- Clean separation between regular program flow and interrupt handlers

This also opens the door to JIT-compiling hot blocks in the future.

## Graph Persistence

On exit the graph is dumped to `spice86dumpCfgReload.json` (a machine-oriented artifact separate from the LLM-optimized `spice86dumpCfgBlocks.json`). At startup it is reloaded from the recorded data directory into live emulator state, so previously explored program structure is preserved across runs. This is on by default; disable with `--ReloadCfgGraph false`, and it is a no-op when the file is absent.

The dump is split across two files: `spice86dumpCfgBlocks.json` holds the basic blocks and execution-context metadata, and `spice86dumpCfgPartitions.json` holds the recovered function/helper partitions and the transfers between them.

When code overrides are active (`--UseCodeOverride true` with an override supplier), the graph dumps (`spice86dumpCfgReload.json`, `spice86dumpCfgBlocks.json`, `spice86dumpCfgPartitions.json`) and `spice86dumpExecutionFlow.json` are skipped: overrides mask the emulated asm, so the graph jumps between overrides and no longer represents the program.

## Node Types

### CfgNode

Base class for all graph nodes. Each node tracks its predecessors, successors, and whether it's still live (i.e. matches what's currently in memory). `MaxSuccessorsCount` caps the expected outgoing edges - 1 for sequential flow, 2 for conditional jumps, `null` for computed jumps with an unknown number of targets. Once the cap is reached, the linker stops trying to add edges. When `MaxSuccessorsCount` is 1, the sole outgoing edge is cached in `UniqueSuccessor` for a fast path.

### CfgInstruction

A parsed x86 instruction. `CfgInstruction` is a flat data carrier - the parser determines semantics at parse time and stores pre-built ASTs directly on it. Beyond the base node properties:

| Property | Purpose |
|---|---|
| `FieldsInOrder` | Ordered `FieldWithValue` list covering every byte of the instruction |
| `Signature` | Full byte signature (`null` entries are wildcards for variable fields) |
| `SignatureFinal` | Signature restricted to final fields only - the instruction's structural identity |
| `SuccessorsPerAddress` | Maps target `SegmentedAddress` to its successor node |
| `SuccessorsPerType` | Maps `InstructionSuccessorType` to a set of successors |
| `Length` / `NextInMemoryAddress` | Instruction size and fall-through address |
| `DisplayAst` | Pre-built `InstructionNode` for display (mnemonic + operands) |
| `ExecutionAst` | Pre-built `IVisitableAstNode` compiled into an executable delegate |
| `Kind` | `InstructionKind` flags: `Call`, `Jump`, `Return`, `Invalid` |

### SelectorNode

When self-modifying code produces multiple variants at the same address and they can't be merged, a `SelectorNode` sits between predecessors and the variants. It holds a `Dictionary<Signature, CfgInstruction>` and picks the right one at runtime by reading memory.

```
 Predecessor A ──→ SelectorNode(0x1000) ──→ Variant 1 (mov ax, bx)
 Predecessor B ──→                      ──→ Variant 2 (add ax, cx)
```

A `SelectorNode` is always considered live - it can't go stale because it reads memory every time.

## Signatures and Fields

### Signature

An `ImmutableList<byte?>`. Concrete bytes must match exactly; `null` bytes are wildcards. Two signatures are equal when every position is either both `null` or both the same value. `ListEquivalent(IList<byte>)` tests whether actual memory bytes match a signature.

### FieldWithValue

Every byte range of a parsed instruction is wrapped in a `FieldWithValue`:

- `PhysicalAddress` - location in memory.
- `Final` - if true, a change here means a structurally different instruction (e.g. opcode bytes). If false, the instruction is the same shape with different data (e.g. an immediate operand).
- `UseValue` - when true, the cached parse-time value is used at execution. When false, the value is re-read from memory because self-modifying code has been observed changing it.

The final vs. non-final distinction is what makes variant merging possible.

### InstructionParser

Turns memory into `CfgInstruction` nodes. The parser is the single source of truth: it reads bytes, determines semantics, builds both ASTs (display and execution) using `AstBuilder`, and attaches them to a flat `CfgInstruction` via `AttachAsts()`. Construction follows a two-phase pattern: fields are registered first (so `NextInMemoryAddress` is computed), then ASTs are built using the complete instruction.

Each instruction is a list of fields where:
- Final fields always use the parsed value.
- Non-final fields use the parsed value initially, but switch to reading from memory once a post-parse modification is detected.

Non-final fields are represented in the AST as `InstructionFieldNode`, which defers the constant-vs-memory-read decision to visit time based on `UseValue`. This means ASTs are structurally stable and never need rebuilding when `SignatureReducer` marks a field for live reads.

## Graph Construction

The graph grows at runtime:

1. Instructions are parsed from memory into `CfgInstruction` nodes.
2. As execution proceeds, successor edges are added between nodes.
3. When memory no longer matches a graph node, selector nodes are injected.
4. Separate execution contexts (see below) keep their graph segments independent.

The `SpeculativeExplorer` also decodes statically-reachable successors ahead of execution so unobserved arms exist in the graph; it stops at poisoned addresses, at instructions with no static successors, at call continuations (unless seeded known-safe), and at a `00 00` instruction whose two following bytes are also zero - a zero-filled buffer is not decoded and nothing is remembered, so memory a program later fills with code still is.

### Discovery sources and triggers

Targets beyond the statically-reachable successors arrive as `DiscoveryCandidate`s through `SpeculativeExplorer.ExploreCandidates`. Each carries an `ExploreSource`, recorded on the node it creates (`CfgInstruction.DiscoverySource`).

- `CallContinuation` - the address after a `call`/`int` whose callee is known to return. Evidence comes three ways: an observed aligned `ret`/`retf`/`iret` edge in the CFG, a handler the emulator owns (`InstalledInterruptHandlers`), or the callee-return scan (`CalleeReturnScanner`), which proves a never-executed callee by checking that its speculative subgraph ends only in balanced `ret`/`retf`/`iret` of one matching distance (bounded to 512 nodes, reusing `RegisterWriteSet` for SP effects; it follows a near indirect transfer through its known Normal targets and refuses one without a known target, calls to unproven callees, `int`s the continuation rule does not accept, SP writes it cannot account for, and stores that may hit the return address). Sites waiting on evidence sit in the pending-call list; a scan runs only when an outermost drain completes, and a proof drains the sites of the matching distance. Later observed unaligned or redirected return evidence disproves a callee and stops new sites.
- `TableEntry` - an entry of a bound jump or call table. The recognizer walks the index expression backwards from the indirect transfer as `R = v*k + c`, requires a guard bound, and reads the table when the transfer executes or when a registered anchor site re-evaluates. Entries are words: when the walk finds no scaling step, the index is a byte offset, so only the offsets that start a whole entry are read (reading every byte offset would build targets from two half entries).
- `PushedReturn` - an address pushed on the stack before an indirect jump, taken as a manufactured return target.
- `CatalogueEntry` - a function entry from the symbols file, seeded when its image loads.
- `InterruptVector` - a handler address from an interrupt vector. `WatchedPointerCells` arms one write breakpoint over the four-byte IVT entries of every vector `UnexploredVectors` does not exclude. This is the only install seam: it sees a handler written straight into the table and the IVT write made by an emulated `int 21h`, AH=`25h` install. Write breakpoints fire before the store, so a hit only marks the touched word and queues the cell; the value is read right after the writing instruction finishes (`CfgCpu.ExecuteOneNode`), with that instruction as trigger, only once every word was written (a write storing the same value still counts), and an unchanged value is not reported, so a half-written far pointer never seeds a candidate. Handlers `InstalledInterruptHandlers` already owns are skipped; a program install converges harmlessly with a parallel `int 21h` install because both submit the same (site, target) pair.
- `RegisterValue` - the value a register holds when an anchored indirect transfer executes.
- `PointerValue` - a target read through a pointer cell (`[seg:const]`, `[seg:R]`, `[seg:R+disp]`) at anchor execution or on a watched-cell write. Far cells follow the same both-words rule as IVT entries.
- `RecordEntry` - a handler field read from a record of an array a search loop walks, or from a constant record address. The recognizer walks back from a `[seg:R+disp]` transfer tracking R; an `add R,stride` under a `loop`/`dec cx; jne` back-edge yields one record list per loop entry (base and count proven on that entry's path), calls are crossed through the callee write scan or entered through their returns, and a `mov R,imm` yields a constant record. The walk also reads non-live observed nodes (restored from a dump and not executed again) when every byte of their signature is fixed and equals memory; nodes with a wildcard byte or a changed byte are skipped. Paths that end unrecognized add nothing; recognition is refused at evaluation when an observed target is not among the records read, a count over 256 or a 0x0000/0xFFFF field drops the list, and the 32-target site cap applies.
- `CodeVariant` - a variant of an instruction the program wrote into memory (no producer submits this source yet).

Anchors and watched cells: while walking from an observed instruction (the anchor), the explorer propagates which registers are still known (`KnownRegisters & ~RegisterWriteSet.MayWrite(parent)`; the write set walks assigned values too, so a stack pop also marks SP). An indirect transfer reached with enough known registers registers as a dependent of its anchor; each time the anchor executes, `CfgCpu.ExecuteOneNode` evaluates its dependents once, right before the instruction runs (`HasDiscoveryDependents` is the single per-instruction test), and the dependent re-reads its register or cell and submits the value. A pointer cell also becomes a watched cell, so a later program write proposes the new value for that site. The known registers also cross a call: when the callee's write scan does not name a register, it stays known on the continuation after the call; an `int` to an emulator handler counts with its service contract's writes when a constant AH, AL or AX loaded on the straight-line run before it selects the service; inside a callee, code from which none of its returns can be reached (an error path into a restart loop) adds no writes, as long as every transfer on the way is understood; a callee the scan cannot read keeps only CS, because every return lands in a known CS - a near ret in the caller's CS, a retf in the CS the call pushed, an iret in the CS the int pushed. A register the callee saves and restores - pushed on its straight-line entry run and popped back before every one of its returns - is not counted as written when the callee returns balanced; the same holds for a `push R` ... `pop R` bracket anywhere in the callee when no path enters or leaves it except at its ends, the pop reads the slot the push wrote, the only transfers inside are calls the scan already knows return, and every writer of the register sits inside a bracket for it (so a write before the push keeps it written) - though a write through a saved stack slot (for example `mov [bp+2],ax`) stays invisible. When the static scan of a callee is unknown, the registers the run saw it give back unchanged answer instead: `CfgCpu.ExecuteOneNode` feeds `ObservedCallPreservation` on call and return instructions only; it pushes a frame (callee entry, continuation, SS:SP, registers) at each observed near or far `call` and, when a return lands on the continuation with the same SS:SP (a balanced return), ANDs the unchanged registers into the callee's mask. A known static result always wins, a scan that used this evidence is cached with the evidence version and recomputed once a recorded mask shrinks, and the evidence is not saved in the dump (it is rebuilt as calls execute). Discovery-only: a wrong "preserved" answer only proposes a guarded target. After a CFG reload, anchor dependents are not part of the dump: each restored observed instruction is flagged instead, and runs its anchor walk the first time it executes, so its sites are registered lazily as execution reaches them.

Trust, pending, refusal: data-sourced candidates (`TableEntry`, `CatalogueEntry`, `InterruptVector`, `RegisterValue`, `PointerValue`, `RecordEntry`) are decoded only while every byte of the parsed instruction still holds the value its loader wrote (`ChangedMemoryMap.HoldsLoadedValue`; a byte changed then restored counts as trusted again). Until then they stay pending on their trigger, which gets `HasDiscoveryDependents`, so they are retried at the start of each execution of the trigger via `RetryPending`; `RetryAllPending` retries them once more at dump time and evaluates every far watched cell whose second word never came. Data-sourced targets with an offset or segment of `0x0000`/`0xFFFF` are refused, a site accepts at most 32 distinct non-static targets, and only `Static` items that do not descend from a guess poison the address on an invalid decode. A guess (a data-sourced or `PushedReturn` candidate) and everything explored from it is simply dropped on an invalid decode, so junk reached from a wrong guess never blocks the address. Stronger still, when a normal-edge descendant of a guess hits trusted invalid bytes (call targets and call continuations do not count - they cross into code the guess does not own), the guess is declared wrong and its whole partition is swept, unless the root has meanwhile gained a predecessor other than its own guess site or stopped being speculative. A swept guess's `(address, final signature)` is remembered, so a site that re-submits the same unchanged bytes decodes nothing while changed bytes produce a new signature and decode normally.

## Instruction Caching

`InstructionsFeeder` maintains a two-tier cache:

```
GetInstructionFromMemory(address)
 │
 ├── CurrentInstructions hit? → return it
 │
 └── miss → GetFromPreviousOrParse(address)
              │
              ├── PreviousInstructions has a variant matching current memory? → promote, return
              │
              └── miss → parse from memory
                          │
                          ├── SignatureReducer can merge with an existing variant? → return merged
                          │
                          └── store in both caches, return
```

`CurrentInstructions` is the authoritative "what's in memory right now" map - exactly one instruction per address, evicted by memory-write breakpoints.

`PreviousInstructions` keeps every variant ever seen at an address (a `HashSet<CfgInstruction>` per address). When an instruction is evicted from current, it stays here. If the program later restores the original bytes, the same object is reused - preserving all its graph edges.

## Node Linking

### NodeLinker

After picking the next node to execute, `CfgNodeFeeder` calls `NodeLinker.Link(type, lastExecuted, toExecute)` provided the last node can still accept successors. `Link` returns the resolved node, which may differ from `toExecute` when a `SelectorNode` gets injected to resolve a conflict.

Link types:

| Type | Meaning |
|---|---|
| `Normal` | Sequential or jump-target transition |
| `CallToReturn` | Return from a call lands at the instruction after the call |
| `CallToMisalignedReturn` | Return lands elsewhere (tail call, longjmp, etc.) |
| `CallToRedirectedReturn` | Return consumed the call's own frame but landed elsewhere (rewritten return address) |
| `CpuFault` | Transition caused by an exception/interrupt |

How linking resolves, depending on node types:

- **CfgInstruction → CfgInstruction** - look up `SuccessorsPerAddress[next.Address]`. Missing? Create the link. Present but a different object? That's a successor conflict (see below).
- **SelectorNode → CfgInstruction** - look up `SuccessorsPerSignature[next.Signature]`. Missing? Create the link. Present but a different object? Throw.
- **Return instruction** (`IsReturn` flag) - also links the original call instruction to the return target (`CallToReturn` or `CallToMisalignedReturn`). Only the ret→next resolution is returned; the call→next link is bookkeeping.

Links are only created within the same execution context. When a hardware interrupt fires (timer, keyboard, DMA, ...), a new context starts from the interrupt handler's entry point. The graph is never threaded across that boundary, so it can be disconnected - multiple islands are normal.

### Successor Conflict Resolution

When a `CfgInstruction` already has a successor at `next.Address` but it points to a different object:

1. If the existing successor is already a `SelectorNode`, just add `next` to it.
2. Otherwise, create a new `SelectorNode` between the two via `CreateSelectorNodeBetween`.

This catches self-modifying code detected at link time - for instance, a CALL whose return target was rewritten between the call and the ret.

### InsertIntermediatePredecessor

Used when creating a `SelectorNode`. Rewires predecessors so they go through the selector:

```
Before:  PredA → Instruction1      PredB → Instruction2
After:   PredA → SelectorNode → Instruction1
         PredB → SelectorNode → Instruction2
```

## Self-Modifying Code Detection and Handling

### Memory Write Breakpoints

When an instruction becomes the current one at its address (`CurrentInstructions.SetAsCurrent`), a `MEMORY_WRITE` breakpoint is registered for every byte with a non-null signature value. Wildcard bytes don't get breakpoints - changes there are expected and don't invalidate anything.

When the CPU writes to a monitored byte and the new value differs from the old, `ClearCurrentInstruction` fires: breakpoints are unregistered, the instruction is evicted from `CurrentInstructions`, and `IsLive` is set to false. The instruction stays in `PreviousInstructions`.

### Changed Bytes of the Loaded Images

`ChangedMemoryMap` records which bytes of the loaded program images changed after their loader finished, so generated code can treat never-modified image bytes as constants. It subscribes to `LoadedImageRegistry.ImageLoaded` and installs one `AddressSetBreakPoint` (a `BreakPointHolder` breakpoint matching a set of addresses kept in a bitmap, checked after the per-address dictionary lookup) holding every watched byte that has not changed yet; a byte is marked and leaves the set the first time a write stores a value different from the stored one, so a write outside the images, or to an already-changed byte, costs one bit test. The write paths that bypass breakpoints (`Memory.WriteRam`, `Memory.SneakilyWrite`) reach the map through `Memory.UnmonitoredWriteObserver`; the monitored indexer path must not call it, or the byte would be marked twice. The watched areas and the merged changed ranges ride along in the reload dump so a reloaded run restores the same snapshot for the generator.

The per-address dictionary itself is guarded by a bitmap filter in `BreakPointHolder`: for every address below 2 MiB a bit says whether the dictionary holds that key, so the self-modifying-code breakpoints above never cost a dictionary lookup on a miss.

### Graph Reconciliation at Execution Time

When the CPU needs the next node (`CfgNodeFeeder.GetLinkedCfgNodeToExecute`):

```
DetermineToExecute(executionContext)
 │
 ├── nodeFromGraph == null          → fetch via GetInstructionFromMemoryAtIp()
 ├── nodeFromGraph.IsLive == true   → use it directly
 └── nodeFromGraph.IsLive == false  → ReconcileGraphWithMemory
      │
      ├── GetInstructionFromMemoryAtIp() (may trigger SignatureReducer as a side-effect)
      │       │
      │       └── If reducer merges the stale node into fromMemory, it fires
      │           InstructionReplacerRegistry → ExecutionContextManager.ReplaceInstruction
      │           → updates executionContext.NodeToExecuteNextAccordingToGraph to fromMemory
      │
      ├── After parsing, check executionContext.NodeToExecuteNextAccordingToGraph:
      │     ├── Same reference as fromMemory? → reconciliation succeeded (merged), return it
      │     └── Different reference? → genuinely different instructions, inject SelectorNode
      │
      └── SelectorNode creation delegates to NodeLinker.CreateSelectorNodeBetween
```

Note that `CfgNodeFeeder` never calls `SignatureReducer` directly. Reduction happens as a side-effect of `InstructionsFeeder.GetInstructionFromMemory` → `ParseEnsuringUnique` → `SignatureReducer.ReduceToOne`. When a reduction succeeds, it propagates through `InstructionReplacerRegistry`, which notifies `ExecutionContextManager` to update `NodeToExecuteNextAccordingToGraph` in the current context (and all stacked ones). `ReconcileGraphWithMemory` then just checks whether that propagation resolved the stale reference.

### Handling Strategy

What happens depends on which bytes were modified:

**Non-final bytes changed:** The instruction survives. The modified field is marked "read from memory" instead of using its cached value. For example, if the `1234` in `MOV AX, 1234` is overwritten, we just switch that field to live reads.

**Final bytes changed:** The instruction's identity is different now. If another node was already linked to it, a `SelectorNode` is inserted:

**Before modification:**
```mermaid
flowchart LR
    P[predecessor] --> S1[successor1]
```

**Modification occurs:** `successor1` is overwritten with a different instruction in memory (e.g. JA replaced by JBE)

**After modification:**
```mermaid
flowchart LR
    P[predecessor] --> SEL[selector]
    SEL --> S1[successor1<br/>original variant, Live=false]
    SEL --> S2[successor2<br/>modified variant, Live=true]
    
    %% Styling
    classDef original fill:red
    classDef modified fill:green
    classDef selector fill:blue
    class S1 original
    class S2 modified
    class SEL selector
```

### SelectorNode Creation and Execution

`NodeLinker.CreateSelectorNodeBetween(instruction1, instruction2)` creates a `SelectorNode` at the shared address and calls `InsertIntermediatePredecessor` for both instructions, rewiring all their predecessors to go through the selector.

At runtime, `GetNextSuccessor()` iterates `SuccessorsPerSignature`, reads the corresponding bytes from memory, and returns the first matching variant - or `null` if nothing matches, triggering a fresh parse.

## Variant Merging (SignatureReducer)

When two `CfgInstruction` objects at the same address share the same `SignatureFinal` - same opcodes, same structure, differing only in non-final fields - they can be merged into one node:

1. Group instructions by `SignatureFinal`.
2. Pick the first instruction in each group as the reference.
3. Compare field values across all instructions in the group.
4. Where a field differs: set `UseValue = false` and `NullifySignature()` on the reference's field, turning it into a wildcard that reads from memory at execution time.
5. Discard the redundant instructions via `InstructionReplacerRegistry`, which updates all caches and graph edges to point at the reference.

This is the key optimization. An instruction like `mov ax, <imm>` where the immediate keeps changing via self-modifying code stays as a single graph node with the immediate field marked "read from memory."

## Instruction Replacement (Observer Pattern)

When a `CfgInstruction` is merged or replaced (typically by `SignatureReducer`), every cache and graph structure must stay consistent. `InstructionReplacerRegistry` handles this - each component registers itself at construction time and gets notified on `ReplaceInstruction(old, new)`:

- `CurrentInstructions` - evicts the old entry, installs the new one with fresh breakpoints.
- `PreviousInstructions` - swaps old for new in the historical set.
- `NodeLinker` - rewires predecessor/successor edges and merges `SuccessorsPerType`.
- `ExecutionContextManager` - updates entry point tracking and `NodeToExecuteNextAccordingToGraph` in all execution contexts (current + stacked).

### Stale Reference Propagation

When `SignatureReducer` merges two variants, every execution context still referencing the old instruction must be patched. `ExecutionContextManager.ReplaceInstruction` walks the current context and all stacked ones (via `ExecutionContextReturns.GetAllContexts()`), updating `NodeToExecuteNextAccordingToGraph` everywhere. Without this, a stacked context - say,  a hardware interrupt that paused mid-CALL - could resume with a stale reference and silently miss the merge.

## Execution Flow

At each step:

1. `CfgNodeFeeder` picks the next node to execute.
2. If the node might be stale, it's checked against memory.
3. The node is linked to the previously executed one (if the predecessor still has room).
4. The node's compiled execution delegate runs (compiled from the pre-built `ExecutionAst` by `CfgNodeExecutionCompiler`).
5. Graph state is updated.
6. If a hardware interrupt arrived, context is switched.

## Context Management

### Execution Contexts

An `ExecutionContext` tracks graph state within a single flow of control:

- `EntryPoint` - where the context started (e.g. an interrupt vector).
- `LastExecuted` - the most recently executed node.
- `NodeToExecuteNextAccordingToGraph` - what the graph thinks comes next (may be stale).
- `CpuFault` - whether the last execution triggered a fault.
- `Depth` - nesting level (0 for the main program, incremented for interrupts).

`ExecutionContextManager` pushes a new context on hardware interrupts and pops it on return, keeping CFG tracking independent per nesting level. Each context records its expected return address; when execution reaches that address, the corresponding context is restored and depth decremented.

## End-to-End Example: Self-Modifying Code

```
1. INITIAL PARSE
   Address 0x1000 contains: B8 05 00  (mov ax, 5)
   → CfgInstruction parsed, stored in CurrentInstructions + PreviousInstructions
   → Memory-write breakpoints installed on bytes at physical addresses for B8, 05, 00

2. CODE MODIFIES ITSELF
   CPU executes: mov [0x1001], 0x0A    (changes immediate from 05 to 0A)
   → Write breakpoint at 0x1001 fires
   → OnBreakPointReached: current byte (05) ≠ new byte (0A)
   → ClearCurrentInstruction: breakpoints removed, evicted from cache, IsLive = false
   → Instruction stays in PreviousInstructions

3. NEXT EXECUTION AT 0x1000
   CfgNodeFeeder.DetermineToExecute → ReconcileGraphWithMemory:
     nodeFromGraph.IsLive == false → self-modifying code detected
     GetInstructionFromMemoryAtIp() triggers InstructionsFeeder.GetInstructionFromMemory(0x1000):
       → CurrentInstructions miss
       → PreviousInstructions: old signature [B8, 05, 00] ≠ memory [B8, 0A, 00] → no match
       → ParseEnsuringUnique: parse B8 0A 00 (mov ax, 10)
       → SignatureReducer: old SignatureFinal = [B8, null, null], new = [B8, null, null] → SAME
       → Merge: keep old node, mark immediate field UseValue=false, NullifySignature
       → InstructionReplacerRegistry fires → ExecutionContextManager patches all contexts
     Back in ReconcileGraphWithMemory:
       → NodeToExecuteNextAccordingToGraph now == fromMemory → reconciliation succeeded
       → Result: single node with signature [B8, null, null], reads immediate from memory

4. GRAPH RESULT
   One CfgInstruction at 0x1000 with a wildcard immediate field.
   No SelectorNode needed - variant merging absorbed the change.

5. ALTERNATIVE: DIFFERENT OPCODE
   If 0x1000 changes from B8 05 00 (mov ax, 5) to 01 C8 (add ax, cx):
   → SignatureFinal differs → cannot merge
   → SelectorNode created at 0x1000, predecessors rewired
   → At runtime, selector reads bytes and dispatches to the matching variant
```

## Design Decisions

- **Breakpoint-based invalidation** over checking memory on every fetch - keeps the hot path fast when code isn't changing.
- **Two-tier cache** (current + previous) so that restoring original bytes reuses the original node with all its edges intact, rather than creating duplicates.
- **Variant merging** minimizes SelectorNode creation. Most self-modifying code only touches operands (non-final fields), not opcodes.
- **Null wildcards in signatures** give a uniform matching mechanism that works for both merged instructions and SelectorNode dispatch.
- **Observer-based replacement** (`InstructionReplacerRegistry`) keeps caches and graph consistent when nodes are merged, without coupling components.
- **CfgBlock as a structural overlay** - blocks group straight-line instruction sequences without duplicating edge state. Successors/predecessors delegate by reference to the terminator/entry, so they stay in sync with the instruction-level graph automatically.
- **O(1) block liveness** via a maintained counter rather than iterating all contained instructions on every check.
- **Block boundary from instruction properties** - the linker determines boundaries exclusively from `IsBlockTerminator` and `IsBlockStarter` flags (set at parse time) plus static memory adjacency, never from `Kind` or `MaxSuccessorsCount` directly.
- **Monotonic discovery** - `IsDiscoveryComplete` flips from false to true exactly once and never back, simplifying reasoning about block state.

## CfgBlock

A `CfgBlock` groups a contiguous sequence of instructions that always execute together: one entry, one exit, no intermediate join points. It's a structural overlay on the instruction-level CFG - the instruction-level edges remain the single source of truth.

### Structure

- `Entry` - first instruction in the block.
- `Terminator` - last instruction (may be a `CfgInstruction` or a `SelectorNode`).
- `Instructions` - ordered list from entry through terminator inclusive.
- `IsDiscoveryComplete` - true once the linker has finalised the block.
- `IsLive` - true if every contained instruction is live (O(1) via maintained counter).

### Edge Delegation

Block-level `Successors` returns `Terminator.Successors` by reference. Block-level `Predecessors` returns `Entry.Predecessors` by reference. No separate block-edge state is stored - this eliminates sync bugs.

### Block Construction (NodeLinker)

The linker builds blocks incrementally as instruction-level edges are added:

1. **Bootstrap** - first edge from a node opens a one-node block for it.
2. **Continuation** - if the predecessor is not a terminator, the next node is not a starter, and they're memory-adjacent, the next node is appended to the predecessor's block.
3. **Boundary** - otherwise, the predecessor's block is closed and the next node gets its own block (new or split from an existing one).
4. **Split** - when a new edge targets the interior of an existing block, the block is split at that point.

### Self-Modifying Code and Blocks

When `ReplaceInstruction` fires (variant merging), the replacement happens in-place within the block (`ReplaceInPlace`). The new instruction inherits the block position and back-pointer. Subsequent edge rewires hit the intra-block idempotency check and don't cause spurious splits.

When a `SelectorNode` is injected via `CreateSelectorNodeBetween`, it either absorbed into the predecessor's block as its terminator (if the continuation rule applies) or lands in its own one-node block (if the predecessor is already a terminator).

### Hot-Path Execution

`CfgCpu.ExecuteNext` dispatches two ways depending on the resolved next node:

- **Hot path** – if the next node is the entry of a discovered, live block (`next == block.Entry`), `ExecuteBlock` walks the block's instruction list directly without re-entering the feeder between steps. This skips feeder lookup, linker calls, and memory reconciliation for every non-terminator instruction in the block.
- **Cold path** – in every other case (incomplete block, non-live block, or next node is an interior node of a complete live block), `ExecuteOneNode` steps exactly that one node.

The interior-node cold-step case is expected and valid. It arises during incremental discovery, selector insertion, instruction replacement, fault edges, and other graph surgery – none of which should be treated as an error. External interrupts fire once per dispatch, after the last node actually executed (block or single node).

## Core Classes

#### `CfgCpu`
The top-level CPU that orchestrates the CFG system. Implements `IInstructionExecutor`, drives node discovery and execution, handles external interrupts, and coordinates the feeder, context manager, and instruction executor.

#### `ExecutionContextManager`
Manages the stack of execution contexts for hardware interrupts - pushing on entry, popping on return, tracking entry points, and ensuring context restoration.

#### `CfgNodeFeeder`
The bridge between memory and the graph. Fetches instructions (parsing if needed), detects memory/graph discrepancies, injects selector nodes for multiple variants, and links nodes during execution.