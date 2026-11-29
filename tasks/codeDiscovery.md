# Code discovery: finding the code a run did not execute

Written 2026-11-14. **This file is self-contained.** Together with `AGENTS.md`, it is all you need to implement the
feature. `tasks/codeDiscoveryTechniques.md` is the survey this plan came from (what other recompilers do and why
some ideas were rejected); you do not need to read it, but each item names the section it comes from.

## 1. Goal

Spice86 runs a DOS program, records what ran in a control flow graph (CfgCpu), and generates C# from that graph
(`src/Spice86.Core/Emulator/ReverseEngineer/CfgCodeGeneration/`). Generated code registers with
`DefineFunctionWithoutInterpreterFallback`: a transfer that discovery never saw prints `throw FailAsUntested(...)`
and is a hard failure when the generated program reaches it.

The goal: discovery finds more of the code a run did not execute, so the generated program fails less often,
**without ever guessing in a way that can change behaviour**. Every new source of code adds only speculative nodes
and edges, which are checked against memory before they run.

What gets missed today, by family (the items below say which family they address):

1. Targets of indirect jumps a run did not take (switch cases).
2. Targets of indirect calls (call tables, function pointers in registers or in data).
3. Code after a call the run never returned to.
4. Code reached only through data: interrupt handlers the program installs, pointers it stores.
5. Code variants the program writes into memory but the run never executes (self-modifying code).

## 2. How discovery works today (checked in the code on 2026-11-14)

### The explorer

- `CfgCpu` executes the program; every executed instruction is an **observed** node. Each newly parsed observed
  instruction calls `SpeculativeExplorer.ExploreFrom` (`CPU/CfgCpu/Feeder/`, called from
  `InstructionsFeeder.ParseAndSetAsCurrent`, i.e. when the instruction is fetched, **before** it executes). The
  explorer decodes along static edges (direct jumps and calls, conditional branches, fall-through) and inserts the
  decoded instructions as **speculative** nodes, linked with `NodeLinker.Link`.
- It stops at indirect jumps, `ret`/`iret` and invalid instructions. For a call or an `int` it enqueues the callee
  but **not the code after it**, except under "trust": `SeedKnownSafe` explores the emulator's hardware interrupt
  handlers with continuation following, called through
  `ExecutionContextManager.SeedKnownSafeHandlersAndRegisterEntryPoints` (`Spice86DependencyInjection.cs` around
  line 778), which also registers each handler entry as an execution-context entry point.
- `ExploreItem` is `(Target, Predecessor, EdgeType, FollowContinuations)`. `Drain` decodes each target, converges on
  an existing node with the same final signature, skips zero-filled memory and enqueues successors.
- Nodes restored by `--ReloadCfgGraph` (default true) never go through `ExploreFrom` again.

### Why a wrong speculative guess is harmless for behaviour

- A speculative instruction is checked against memory before it runs: in the interpreter by
  `SpeculativeReconciler` (promote on match, sweep on mismatch), in generated code by `VerifySpeculativeEntryOrFail`.
- An indirect jump or call prints as a `switch` over the instruction's CFG successors, on the target value read at
  run time, with `FailAsUntested` as the default (`InstructionLowerer.BuildNearRuntimeDispatch`,
  `CfgGeneratorContext.GetSuccessorEdges`). An extra wrong case is never taken by a value that does not match it.
- So a wrong guess costs junk speculative code and, at worst, junk partitions in the generated program. It never
  changes what the program computes.

### What a wrong guess does cost

- **Poison is permanent.** An invalid speculative decode adds the address to `CfgNodeIndex.PoisonSet`
  (`SpeculativeExplorer.Drain`). A speculative node that conflicts with the real code is swept and, when its opcode
  differs, poisoned (`SpeculativeReconciler.Reconcile`). Speculation never returns to a poisoned address. A guess
  decoded too early, while the memory held garbage, therefore blocks speculation exactly where the real code will
  later be.
- **Zero-filled memory** (`00 00 00 00`) stops exploration without being remembered (`StartsZeroChain`), so a zero
  area can be decoded later, but nothing comes back to it: only newly observed instructions start exploration.

### Memory changes over time

Other recompilers read a file. Spice86 reads emulated memory, which changes: a table, a pointer or a target can
hold zeros or garbage when first seen (not loaded, not decompressed, not initialized yet) and different bytes at
dump time (an overlay swapped in, a buffer reused).

- `ChangedMemoryMap.IsArmed(address)` (`LoadableFile/ChangedMemoryMap.cs`) is true for a byte of a loaded image that
  still holds what its loader wrote. Images are registered in `LoadedImageRegistry`: DOS programs, DOS overlays
  loaded with `int 21h/4B03h`, BIOS binaries (the ASM test fixtures), boot sectors. Memory outside images is not
  tracked, including code a program loads with its own loader (for example Borland's overlay manager, VROOMM, in
  Betrayal at Krondor).

### Facts the items use

- **Return evidence.** `FunctionHandler.Ret` classifies each return as aligned (`CallToReturn`), redirected
  (`CallToRedirectedReturn`) or misaligned (`CallToMisalignedReturn`); the CFG keeps it as a typed successor edge of
  the call instruction. `HandleReturn` also records it in the callee's `FunctionInformation`
  (`AddReturn` / `AddUnalignedReturn`), but that record **is not saved** (`GhidraSymbolsExporter` writes names and
  addresses only). The typed CFG edges **are** saved and restored (`CfgReloadExporter`, `CfgGraphReloader`).
- **Function entries from a file.** `spice86dumpGhidraSymbols.txt` is read at startup into `FunctionCatalogue`,
  before any program is loaded. `CfgPartitionRootCollector` uses an entry only if the CFG already has a block there.
- **Interrupt vectors.** `DosInt21Handler.SetInterruptVector` (`int 21h/25h`, AL = vector, DS:DX = handler) writes the
  IVT and nothing else. A handler the program installs but never sees fire during discovery is absent from the
  generated code (fixture `interrupt_contract_unseen_handler.asm` installs IRQ0 by a direct IVT write and the timer
  never fires). ASM fixtures can call `int 21h` (`int_service_calls.asm`).
- **Writes into code.** `CurrentInstructions` puts a write breakpoint on every byte of every current observed
  instruction; `OnBreakPointReached` evicts the instruction when a write changes one of its bytes. Selectors
  (`SelectorNode`) are created only between two observed variants: `NodeLinker.CreateSelectorNodeBetween` throws on
  a speculative operand, and the explorer relies on that (comment in `SpeculativeExplorer.Drain`).
  `ExecutionAddresses.ExecutableAddressWrittenBy` is declared but never filled.
- **Instruction shapes.** Every `CfgInstruction` has an `ExecutionAst` (CfgCpu AST nodes: `JumpNearNode`,
  `CallNearNode`, `SegmentedPointerNode`, `RegisterNode`, `SegmentRegisterNode`, `BinaryOperationNode`, ...). The
  recognisers below match on these nodes and on the instruction's fields, not on raw bytes.
- **Failure messages** (`CfgCodeGeneration/UntestedMessages.cs`) each have their own text: `Untested jump at`,
  `Untested call at`, `Untested fallthrough at`, `Untested fallthrough after`, `Untested indirect <kind> at`
  (an indirect transfer with no target at all), `Untested near <kind> target` / `Untested far <kind> target` (a
  target value no case matches), `Untested code variant at`, `Untested callback target`,
  `Untested return from call at`, `Redirected return target not observed at`, `Untested entry offset`.

### Starting point measured on the Watcom program

`compiled_compiler_idioms` (an Open Watcom executable; golden
`tests/Spice86.Tests/Resources/cpuTests/res/GeneratedCode/compiled_compiler_idioms.ivt.spec.cs.txt`, listing
`.../DumpedListing/compiled_compiler_idioms.txt`):

| Kind | Sites | Shapes (listing addresses) |
|---|---|---|
| `Untested return from call` | 28 | code after calls that never returned in the run |
| indirect call, register | 11 | `call near DI` (printf's output callback): `13A8`, `1488`, `1519` have targets, `14A1`, `14B4`, `14DB`, `14FB`, `1533`, `1546`, `1562` have none |
| indirect call, pointer global | 4 | `call near word ptr DS:[0x02FC]` (`165B`, `1668`), `DS:[0x02FE]` (`166C`), `DS:[0x038C]` (`1884`, no target) |
| indirect call, pointer in register | 1 | `call near word ptr DS:[BX]` (`05C5`) |
| switch | 1 | `cmp AL,0x37; ja; xor AH,AH; mov BX,AX; shl BX,1; jmp near word ptr CS:[BX+0x0E24]` (`0F64`) |

The switch compares AL, not AX: a pattern that only accepts `cmp ax, N` misses the only switch in this program.

## 3. Design decisions (settled; do not ask again)

### 3.1 Trigger on use

A static read of memory is only valid at a moment. Every resolver reads its data **when the program uses it**:

- a table, when the indirect transfer that reads it executes;
- a register or pointer value for a speculative site, when the observed instruction the speculative path starts
  from (its **anchor**) executes, using the CPU's register values at that moment (D8);
- an interrupt vector, when `int 21h/25h` executes or when both words of the IVT entry have been written (D6, D7);
- a function entry from the symbols file, when the image containing it is loaded (D5);
- a code variant, when the program writes it (D12).

Reading at first sight (when the explorer first reaches a site) or at dump time would read the wrong bytes.

### 3.2 Trusted bytes, pending candidates, retry, no poison

- **Trusted bytes.** A candidate address read from data (a table entry, a pointer, a vector, a catalogue entry) is
  decoded only when every byte of the decoded instruction lies in a loaded image and is `IsArmed`, or an observed
  instruction that matches memory already sits at that address. A candidate taken from instruction bytes (the
  address after a call, a pushed immediate) is decoded when the instruction it comes from is `IsLive`, like any
  static edge.
- **Pending candidates.** A candidate whose bytes are not trusted is kept, not decoded and not poisoned.
- **Retry.** A trigger with pending candidates retries them every time it fires (one emptiness test when nothing is
  pending), not only when it reads new data. A trigger that reads new data (a new target taken, a register value not
  seen before) also re-reads its table or pointer.
- **New sources never poison.** Every item descended from a guessed root - a data-sourced candidate or a
  `PushedReturn` - that decodes as invalid is dropped, not added to `PoisonSet`, no matter how far down the
  speculative chain the invalid decode sits. Only the existing static-edge exploration poisons;
  `CallContinuation` descendants keep that rule since they come from instruction bytes.
- **Refused values.** A candidate offset of `0x0000` or `0xFFFF`, or a far candidate whose segment is `0x0000` or
  `0xFFFF`, is refused: these are the values of uninitialized memory.
- **Observed ⊆ static.** When a resolver reads a table at a site whose observed targets are not all in the read, it
  adds nothing for that read and logs it at debug level: the recogniser is wrong for this site.
- **Cap.** A site gets at most 32 distinct speculative targets from resolvers; past that it stops and logs. This
  bounds junk when a register walks over data.

### 3.3 Discovery does not use the generator's analyses

The generator has precise analyses (`IrValueRanges`, `IrSegmentValues`, `IrSegmentSummaries`,
`IrGlobalAccesses.TryTableAccess`, `IrEffectsVisitor`). Discovery does not call them:

- They run on a method's SSA, which needs partitions, which need the whole CFG; discovery runs during execution,
  instruction by instruction.
- They describe all executions; discovery needs values at one moment (3.1), and the CPU already has those values.
  Register values at an anchor replace the segment and value proofs; a block-local pattern replaces the range proof
  for table bounds.
- `IrEffectsVisitor` only accepts lowered IR statements: it throws on raw instruction ASTs (`JumpNearNode`,
  `CallNearNode`, ...).
- `TryTableAccess` accepts `R*width + c` for word tables, but the common 16-bit switch reads `[bx+disp]` with BX
  already scaled.

The one helper discovery needs and the generator does not offer at instruction level is "which registers may this
instruction write" (D8). It is a conservative over-approximation written in CfgCpu (D8 step 1), not a copy of
`IrEffects`.

The generator is a consumer: items that add new kinds of speculative edges first check that the generator prints
them (D3 step 0), and change it only when it does not.

### 3.4 Evidence survives reload

Evidence is taken from the CFG (saved), never from `FunctionInformation` (not saved). After a reload, one pass
applies D2 to the reloaded call nodes. Pending candidates and anchor dependencies are not saved. Pending candidates come back at
the next firing of their trigger. Anchors do not: a restored node is never parsed again, so the same pass marks every restored
observed instruction, and it runs its anchor walk the first time it executes (D23). The registers a callee was seen to preserve (D31) are not saved either: they are rebuilt as calls execute after a reload.

### 3.5 Related plan: `tasks/overlayCodeImages.md`

That plan makes speculative nodes and the poison set per "code image" (code that replaces earlier code) and changes
the same classes (`SpeculativeReconciler`, `CfgNodeIndex`, `InstructionsFeeder`). Whichever plan lands second
rebases on the first; do not run both in parallel on the same files. D13 extends the trusted-bytes rule to code
images once that plan exists.

## 4. Rules

Tests:
- TDD: the failing test first. Every new fixture follows the `speculative_*` convention: a selector byte at
  `0000:0500`; the discovery run uses 0 (`SpeculativeArm.Observed`); the catalogue also runs the generated code with
  the selector the discovery run did not take (`SpeculativeArm.Unobserved`, `AsmFixtureCatalog.SpeculativeFixture`).
  Each case writes a distinct marker byte. Oracles read **memory**, never final registers.
- Every positive fixture has a **negative twin** that differs in one detail and must still fail as untested on the
  unexecuted case. Without negative twins a resolver that guesses would pass.
- Each rule an item adds gets a recorded mutation check: drop the rule, and a named fixture's oracle (or golden, when
  no oracle can see it) fails. Many discovery rules are golden-only, because a wrong speculative target is guarded;
  say so in the item report rather than forcing an oracle.
- Fixtures: fasm sources in `tests/Spice86.Tests/Resources/cpuTests/asmsrc/` (header `; compile it with fasm`,
  `use16`, 64 KB image loaded at F000, built by `regen-asm-bins.sh`), registered in
  `tests/Spice86.Tests/AsmFixtures/`.
- Goldens are regenerated, never edited (`AGENTS.md`, "ASM golden regeneration rule"). Every golden change must be
  explained by the item's expected changes. New speculative nodes change the `DumpedListing`, `DumpedCfgBlocks`,
  `DumpedCfgPartitions` and `GeneratedCode` goldens of fixtures that contain the shape; review that diff first.
- Test runs: `AGENTS.md` commands; exclude `SingleStepTest` (nothing here touches decoding or execution).
  `CfgGraphReloadTest` covers reload.

Performance: D2, D3, D7 and D8 add work to hot paths (returns, indirect transfers, anchor executions, IVT writes).
D0 records a baseline; each of those items and D14 benchmark one real program, the same build with and without the
item, with `--HttpApiPort 0 --McpHttpPort 0 --GdbPort 0` (`AGENTS.md`, "Real program runs"). A slowdown above 2%
needs a reason in the item report. Keep the common case (nothing pending, no dependents) to one flag or emptiness
test per event.

Code: follow `AGENTS.md` (no scripts, no optional parameters, low complexity, one source of truth: extend
`SpeculativeExplorer`, the CFG's typed edges and `FunctionCatalogue`; do not add parallel models).

Docs: `doc/cfgcpuReadme.md` describes speculative exploration; each item updates the paragraph it changes. A
generator change also gets its rows in `doc/codeGeneratorLegality.md` and its paragraph in
`doc/codeGeneratorReadme.md`. When the plan is finished, mark in `tasks/codeDiscoveryTechniques.md` which
techniques were implemented.

## 5. Order

One item report (`tasks/codeDiscovery/<ID>.md`: Facts / Plan / Tests / Expected golden changes / Result) and one
commit per row. Mark a row `(done, <hash>)`, `(partial, <hash>; open: <new row>)` or `(skipped: <reason>)`; never
delete rows.

**Conditional items** (marked "if") start by re-running D0's census on the current commit. If the message kinds the
item targets have no remaining site that the item's shapes would cover, in the catalogue and in the real program,
the item is closed as skipped with the numbers.

| # | ID | In plain words | Family | Needs |
|---|----|----------------|--------|-------|
| 1 | D0 | count the untested failures by kind (goldens and a real program run) and benchmark (done, no commit) | - | - |
| 2 | D1 | explorer infrastructure: item sources, trusted bytes, pending candidates, retry, no poison, cap (done, 457b39f46, f2812b5a9) | - | - |
| 3 | D2 | follow the code after a call or `int` once the callee is known to return (done, 9109bddfc, d7ecbaa7f) | 3 | D1 |
| 4 | D3 | switch and call tables, resolved when the transfer executes, any segment (done, 0847c1d09, bef61c5f4) | 1, 2 | D1 |
| 5 | D4 | `push imm16; jmp <indirect>`: explore the pushed return address (done, 40f98c7bb, 168db2d8e) | 3 | D1 |
| 6 | D5 | `FunctionCatalogue` entries seed exploration when their image loads (done, 51aa82194) | 4 | D1 |
| 7 | D6 | handlers installed with `int 21h/25h` seed exploration and become entry points (done, 45f18a91c) | 4 | D1 |
| 8 | D7 | watched pointer cells; handlers written directly into the IVT (done, 551222b26, da2c176cf, 5a5b60364) | 4 | D1, D6 |
| 9 | D8 | register values at the anchor: `call/jmp reg`, pointer globals, `[seg:reg]` on speculative paths (done, 00434f2c9, f536e6a6c) | 2, 4 | D1, D7 |
| 10 | D9 | dump-time retry of pending candidates whose bytes are still as loaded (done, e86463c17) | all | D1 |
| 11 | D10 | if: table bounds beyond the fixed patterns (scaled index registers, masks, byte indexes) (done, 646b14409) | 1, 2 | D3 |
| 12 | D11 | if: code after calls to callees proved to return by their own scan (done, b27b3587b) | 3 | D2 |
| 13 | D12 | REJECTED 2026-11-29, do not implement: code variants the program writes but never executes (a write over code is not a variant: Dune overwrites init code with data; CfgCpu records variants only when executed) | 5 | D1 |
| 14 | D13 | trusted bytes for code images (skipped: needs `overlayCodeImages.md`) | all | `overlayCodeImages.md` |
| 15 | D14 | final census, benchmark, pending report, doc updates (done: docs 40287b634 (pre-rebase); completed on Dune with census, benchmark and pending report, 183c50663) | - | all |
| 16 | R0 | rebase on `feature/codegen-round2`, regenerate goldens, Dune generation completes (done, 9ee4b0d81; older hashes above are pre-rebase, see `feature/code-discovery-pre-rebase`) | - | - |
| 17 | D15 | table entries at multiples of the entry size when no scale is seen (done, ff5170af0) | 1, 2 | D10 |
| 18 | D16 | nothing explored from a guess poisons (done, b062fac5a) | all | D1 |
| 19 | D17 | discovery work at instruction boundaries, once, under the right trigger (done, 5e474d1f3) | 4 | D7, D8 |
| 20 | D18 | `RegisterWriteSet` sees stack and side-effecting values (done, 3e3caddb5) | 2, 4 | D8 |
| 21 | D19 | code rules: no optional parameters, explicit anchor dependent kinds (done, 7a2580fbd) | - | D8 |
| 22 | D20 | if: anchors lost to pruning (measure first) (skipped: measured 1 lost target on idioms, 0 on Dune; reopen if lost anchors become a broader issue) | 2, 4 | D8 |
| 23 | D21 | if approved: a guess whose own code reaches invalid bytes is discarded (done, cf1d05e1e, 0b4548985) | all | D21a |
| 24 | R1 | rebase on the current tip of `feature/codegen-round2` (done, b17f77e16) | - | - |
| 25 | D21a | the explorer drops its own state when a node is removed (done, ca1ff64cb) | - | R1 |
| 26 | D22-0 | census of the indirect sites the next items could resolve (done, no commit: D22-0.md, tmp/codeDiscovery/D22-census.tsv) | - | R1 |
| 27 | D22a | the backward walk follows every predecessor (skipped: 0 sites of the shape, D22-skipped.md) | 1, 2 | D22-0 |
| 28 | D22b | constants loaded on a speculative path resolve `call reg` and `[seg:const]` (skipped: 0 sites) | 2, 4 | D22-0 |
| 29 | D22c | record arrays walked by a search loop (partial, no commit; open: the rule as written refuses Dune D93E, options 2-3 need approval, D22c.md) | 2 | D22a |
| 30 | D22d | two-level tables (skipped: 0 sites) | 1, 2 | D22a |
| 31 | D22e | small value sets at joins (skipped: 0 sites) | 2, 4 | D22b |
| 32 | D22f | relative-offset tables (skipped: 0 sites) | 1, 2 | D22a |
| 33 | D22g | table refinements from pcrecomp (skipped: 0 sites) | 1, 2 | D22a |
| 34 | D22h | code-pointer arrays in data (census and design note only) (skipped: needs D22c, partial) | 2 | D22c |
| 35 | D22-end | Dune checkpoint (done, no commit: D22-end.md) | - | all |
| 36 | R2 | rebase on the current tip of `feature/codegen-round2` (done, no commit needed: new base 04f14acdd, no golden change, HEAD a45b4fc7b) | - | - |
| 37 | D23 | reloaded instructions become anchors the first time they execute (done, 6fb8f45df) | 4 | R2 |
| 38 | D24 | one callee write scan: which registers a callee may write (done, 983d3ed1e, 0b407a8d9) | 2, 4 | R2 |
| 39 | D25 | register knowledge survives a call continuation when the callee does not write the register (done, 6b2ece99e, b2b5ba03b) | 2, 4 | D24 |
| 40 | D22c | (row 29) reopened with the relaxed rule of follow-up 3 (done on the fixture, 3a4936aee, 534f0d2a7; Dune D93E unchanged: D65A and DBB2 are unknown to the write scan, see D22c.md) | 2 | D24 |
| 41 | D26 | Dune checkpoint (done, no commit: D26.md; D93E still 3 cases, no 3F1A) | - | all |
| 42 | R3 | rebase on the current tip of `feature/codegen-round2` (done, f98ed643a goldens: new base 1fe6930c1, 40 bounds raised, R3.md) | - | - |
| 43 | D27 | the write scan sees registers a callee saves and restores (done, 85d13615c, dd97e55f8) | 2, 4 | R3 |
| 44 | D28 | the write scan crosses indirect calls through their observed targets (done, 666b9f84e, 25aa42512) | 2, 4 | R3 |
| 45 | D29 | CS stays known across every call continuation (done, 05ec60be9, 485a93aed) | 2, 4 | R3 |
| 46 | D30 | Dune checkpoint (done, no commit: D30.md; no Dune site gained a target; D93E still 3 cases, no 3F1A/3F24) | - | all |
| 47 | R4 | rebase on the current tip of `feature/codegen-round2` (partial, no commit; open: round-2 generator defect, a typed method returns BP without `BP = SP`; rebased result kept on `feature/code-discovery-r4-attempt`, see R4.md) | - | - |
| 48 | D31 | registers a callee was seen to preserve, used when the static write scan is unknown (done, be468a6a3, d23f2a8d3; benchmark +3.8%, explained in D31.md) | 2, 4 | R4 |
| 49 | D32 | the write scan reads interrupt services selected by AX or AL (done, d734ecd48, no golden change) | 2, 4 | R4 |
| 50 | D33 | the write scan ignores callee paths that cannot reach a return (done, 2661df8b8, no golden change) | 2, 4 | R4 |
| 51 | D34 | `CalleeReturnScanner`: `mov sp,bp` after `mov bp,ax` (done, 9520e6a73, no golden change) | 2, 4 | R4 |
| 52 | D35 | checkpoint: fixture modelled on `D93E`, Dune numbers, instructions for the user session (done, no commit: D35.md; fresh run gains DEA5; user dump unchanged; D93E not fixed; final build +3.5%) | - | all |
| 53 | D36 | the record-array walk uses restored instructions whose bytes still equal memory (done, 9f644f63c, no golden change) | 2 | D22c |
| 54 | D37 | `RecordArrayRecognizer.MaxTransitions` 4 to 16 (partial, a780123b1, 7c94058db; open: N4/N5/N6 of `speculative_record_array` gain constant records from flag-blind paths, N5 no longer guards the observed-targets check, D37.md) | 2 | D22c |
| 55 | D38 | checkpoint: the walk at `D93E` on the user dump, census and benchmark, the user's session instructions (done, no commit: D38.md; the walk reads restored code; as built it stops at `D65A`; with `D65A` forced it finds `1AE6`/`1B48` after 11 block changes; Dune unchanged; D37 build +1.8% wall, inside the spread; D93E not fixed) | - | D36, D37 |
| 56 | D39 | diagnosis on the user's new dump (done, no commit: D39-diag.md; the full walk needs 109 paths vs cap 32 and survives only on DFS order; `D65A`/`D1F2` stay `3DFF`; observed targets are exactly the `1B48` records; `D65A` preserves DI so evidence timing composes with the path budget) | - | D37, D38 |
| 57 | D40 | `RecordArrayRecognizer.MaxPaths` 32 to 256, walk diagnostics and one Information log per live recognition (partial, fe390a50f, ebf61fc90; open: the N5 twin documents that the observed-targets refusal is not caught by any catalogue golden — anchor dependents propose records while the site is still speculative and nothing retracts them, D40.md) | 2 | D37, D39 |
| 58 | D41 | retract record-array proposals when a later observation contradicts the shape (open; the N5 twin shows proposals made while the site is speculative are never reconsidered — needs per-site tracking of proposed targets, edges carry no `ExploreSource`) | 2 | D40 |
| 59 | R5 | rebase on `feature/codegen-round2` `da0be7e9a` (partial, `aec776426`; open: strict differential still differs by 2 bytes at `0x0FFFC` despite the regenerated `g` assignment; attempt `7dc09c977` retained, branch restored, see R5.md) | - | - |
| 60 | D42 | bracketed saves: a straight-line `push R` ... `pop R` anywhere in the callee (done, `51f2ae76c`; every visited writer covered by a same-slot bracket, crossing only known-returning calls/int contracts; S9/N8 fixture, see D42.md) | 2, 4 | R5 (or the current base) |
| 61 | D43 | checkpoint on the newest dump, census, benchmark and user-session steps (partial, `51f2ae76c`; open: `D1F2` and hence `D65A` still unknown on a headless reload; `D93E` lists none, see D43.md) | - | D42 |

If D0 shows that indirect targets dominate and `Untested return from call` is rare, swap D2 and D3 and record it.

## 6. Items

### D0. Count the untested failures by kind

- Count each `UntestedMessages` text (section 2) in every golden under
  `tests/Spice86.Tests/Resources/cpuTests/res/GeneratedCode/`, per fixture and in total, with grep one-liners (no
  script files). Also count `VerifySpeculativeEntryOrFail` (speculative entries) as a measure of what discovery
  already adds.
- For indirect transfers, classify each site by the shape of its instruction in the matching `DumpedListing`
  (register, `[seg:const]`, `[seg:reg]`, `[seg:reg+disp]` with or without a guard), as in the table of section 2.
  This classification is what the conditional items are judged against.
- **Real program (required).** The user names it; ask if not given. Run it, generate its code, run the generated
  project on the same scenario, and record which `FailAsUntested` messages it hits and how often, by kind. Static
  counts are secondary: the plan is judged by the failures a run hits.
- Benchmark baseline on that program (section 4).
- Output: `tmp/codeDiscovery/D0-census.tsv` (source, message kind, shape, static count, runtime hits) and a summary
  table in the report. No code change.

### D1. Explorer infrastructure

Plan:
1. Give `ExploreItem` its source: `Static` (today's items) or `CallContinuation`, `TableEntry`, `PushedReturn`,
   `CatalogueEntry`, `InterruptVector`, `RegisterValue`, `PointerValue`, `CodeVariant`. One enum, no booleans per
   source. Items record their source on the node they create (debug display and the D14 report).
2. In `Drain`, an invalid decode of a non-`Static` item is dropped without poisoning (3.2).
3. Trusted-bytes check (3.2) for data-sourced items (`TableEntry`, `CatalogueEntry`, `InterruptVector`,
   `RegisterValue`, `PointerValue`), after parsing and before inserting the node. Pass `ChangedMemoryMap` to the
   explorer through its constructor (wired in `Spice86DependencyInjection`).
4. Refused values and the per-site cap (3.2).
5. A pending set keyed by trigger and a retry entry point the triggers call each time they fire. Keep the empty case
   to one lookup. Triggers are added by the items that need them.

Tests: unit tests on `SpeculativeExplorer` (the entry points that let a fixture see D1 arrive with later items):
(a) a non-static invalid decode does not poison, a static one still does; (b) a data-sourced item over changed
image bytes is pending, and decoded after the bytes are restored and the trigger retries; (c) a data-sourced item
outside every image stays pending; (d) a retry with nothing pending does nothing; (e) refused values and the cap.
Each later item adds the fixture that makes its rules visible to an oracle.

Expected golden changes: none.

### D2. Code after a call or `int` whose callee is known to return

Source: `tasks/codeDiscoveryTechniques.md` 4.11. Today every unexecuted path stops at its first `call`, so this gap
limits how much the existing speculative exploration finds; the Watcom program has 28 `Untested return from call`.

Plan:
1. **Evidence from the CFG.** A callee entry is "known to return" when at least one call instruction whose static
   target is that entry has a `CallToReturn` successor, and no call instruction targeting it has a
   `CallToMisalignedReturn` or `CallToRedirectedReturn` successor. Keep an index from callee entry to evidence,
   updated when such an edge is linked and rebuilt from the graph after a reload; it is a cache of CFG facts, not a
   second source.
2. **Emulator handlers.** An `int n` whose vector, when the `int` node is explored, points at a handler the emulator
   installed (the addresses `InterruptInstaller` / `AssemblyRoutineInstaller` record) is known to return, except
   `int 20h`, `int 27h`, and `int 21h` when the instruction before it in the block is `mov ah, 00h|31h|4Ch` or
   `mov ax, 00xxh|31xxh|4Cxxh` (program termination).
3. **Scope.** Near and far calls with a static target, and `int n` (its callee is the handler its vector held when
   the `int` was explored; an `iret` landing on the next instruction is an aligned return). Calls whose target is
   not static get their continuation from the same rule once D3 or D8 gives them a target.
4. **At exploration** (observed or speculative call): if the callee is known to return and the call node is
   `IsLive`, enqueue the address after the call as a `CallContinuation` item with a `CallToReturn` edge (the edge the
   trusted path already wires in `EnqueueContinuation`; the generator already prints it, see the seeded timer
   handler fixtures). Otherwise record the call node in a pending set keyed by the callee entry.
5. **Trigger.** When the first `CallToReturn` edge to a callee with no unaligned evidence is linked, drain the call
   sites waiting on it, skipping the ones no longer `IsLive`. Find the single place where the typed edge is added
   (`FunctionHandler.Ret` only sets `CfgInstruction.CurrentCorrespondingCall`; the edge is linked later) and hook
   there.
6. **After reload,** one pass over every reloaded call node applies step 4.
7. A callee that later gains unaligned evidence does not retract edges already added (they are speculative and
   guarded); new call sites to it stop being followed.

Tests (new fixture `speculative_call_continuation`):
- S1: an observed `call f` where `f` returns, then a selector branch whose unexecuted arm calls `f` and then writes
  a marker. The unobserved run reaches the marker (fails today with `Untested return from call`).
- S2, negative twin: the unexecuted arm calls `g`, which the run calls only from a site where `g` bumps its stacked
  return address (the `redirectedreturn.asm` shape). The arm still fails as untested. Mutation: drop the "no
  unaligned evidence" condition; S2's golden gains a continuation (golden-only).
- S3, ordering: the unexecuted call site is explored before `f` first returns. Mutation: drop the trigger of step 5;
  S3's unobserved run fails.
- S4, `int`: the program installs a handler for a free vector (direct IVT write), calls it once with `int n`, and an
  unexecuted arm does `int n` then writes a marker.
- S5, emulator handler: an unexecuted arm calls `int 21h` with a harmless function (AH=30h, get version) then writes
  a marker, with no `int 21h` executed before. Negative twin: `mov ah, 4Ch; int 21h` then a marker; the
  continuation is not explored (golden-only).
- Reload case in `CfgGraphReloadTest`: run S1's discovery, dump, reload in a new emulator that never executes `f`,
  and check the continuation is present. Mutation: take evidence from `FunctionInformation`; the case fails.
- Benchmark.

Expected golden changes: speculative continuations after calls and `int`s to callees known to return in every
fixture with such calls on unexecuted paths; fewer `Untested return from call`. Review a sample by hand, and report
the Watcom program's count.

### D3. Switch and call tables

Source: `tasks/codeDiscoveryTechniques.md` 4.1, 6.3 (dos_re `static_switch_targets`), 6.4 (Reko `calltables`).

Step 0, before any recogniser: check that the generator prints a speculative successor of an **observed** indirect
jump as a guarded `switch` case, and a speculative successor of an observed indirect call as a guarded call case,
with a hand-built CFG in a unit test or a temporary local hook (not committed). If it does not, the generator change
is part of this item.

Plan:
1. **Trigger:** an observed near indirect `jmp` or `call` whose operand is a word read `[seg:R+disp]` executes (the
   observed edge is linked in `CfgNodeFeeder.GetLinkedCfgNodeToExecute`). The recognition result is cached per node,
   so the walk below runs once per node.
2. **Recogniser.** Walking back at most 8 instructions through the transfer's block and its single predecessors,
   every instruction between the guard and the transfer must belong to the idiom:
   - guard: `cmp R1, imm` (word: `3D iw`, `83 F8+r ib`, `81 F8+r iw`; byte: `3C ib`, `80 F8+r ib`) followed by
     `ja default` (the transfer is on the fall-through) or `jbe dispatch` (the transfer is on the taken side, with
     `jmp default` on the fall-through); the polarity must match;
   - widening, only after a byte compare: `xor R1h, R1h` (the high byte of the compared register), or `cbw` when the
     bound is below `80h`;
   - copy into the index register: `mov R, R1` or `xchg R, R1` (either order), or R is R1;
   - scale: `shl R, 1` or `add R, R` for word entries; it must be **between** the guard and the transfer, so the
     compared value counts entries;
   - transfer: `jmp/call word [seg:R+disp]`.
   This covers dos_re's shape (`cmp ax, N; ja; xchg bx, ax; shl bx, 1`) and the Watcom shape at `017E:0F64`
   (`cmp al, 37h; ja; xor ah, ah; mov bx, ax; shl bx, 1`). Read the instructions from the CFG nodes, only when
   each of them `IsLive`.
3. **Read.** When the transfer takes a target not seen before, read N+1 words at `seg:disp`, where seg is the value
   of the transfer's segment register **in the CPU state at this execution** (any segment: the read happens at use
   time, so DS and ES tables are as valid as CS tables). N+1 is capped at 1024; any refused value refuses the whole
   table. Check observed ⊆ read. Enqueue each entry as a `TableEntry` item, `Normal` edge from a jump, the call's
   edge type from a call (D2 then applies to its continuation).
4. **Retry** pending entries every time the transfer executes.

Tests (new fixtures `speculative_switch_table` and `speculative_call_table`; the sketch in
`tasks/codeDiscoveryTechniques.md` 6.5): discovery runs case 0; the unobserved run takes case 2 and reaches its
marker. Positive sections: the dos_re `ja` and `jbe` forms, `cmp ax, imm16` and `cmp ax, imm8`, the Watcom byte
form, a DS table, a call table. Negative twins, each still failing as untested: `shl` before the compare
(`data_jump_tables.asm` must stay unchanged, it has this shape), a foreign instruction between guard and transfer, a
zero entry, `cbw` with a bound of `80h` or more. Mutation per check: dropping it makes the matching twin resolve
(golden-only).

Retry section: entry 2 points at image bytes the program changes before the first execution of the transfer (so it
is pending) and restores before the next one, which still takes case 0. Mutation: retry only on a new target;
the unobserved run (case 2) fails.

Poison section (makes the no-poison rule visible to an oracle): one entry names an address in the fixture's own
image that holds `FF FF` as assembled (trusted; it decodes as invalid) at the first execution. Later the program
writes code there whose observed conditional branch has, as its unexecuted arm, exactly that address; the unobserved
run takes the arm. Mutation: let `TableEntry` items poison; the arm is never explored and the unobserved run fails.

If an oracle-visible section for the trusted-bytes check can be built, add it; otherwise record it as unit-test-only
(D1) with the reason.

Benchmark. Expected golden changes: extra speculative cases at matching sites only; report the Watcom switch at
`0F64` (all 56 cases should appear, guarded).

### D4. `push imm16; jmp <indirect>`

Source: `tasks/codeDiscoveryTechniques.md` 4.5, 6.3 (dos_re `manufactured_return`). Hand-written and generated code
sometimes builds a call by hand: push the return address, then jump through a table. The callee's `ret` lands on the
pushed address; read as a tail jump, everything after it is invisible.

Plan: when the explorer (any source) reaches an indirect `jmp`, check its block: between the block leader and the
jump exactly one instruction touches the stack, and it is `push imm16`, or `push r16` where `r16` was last set by
`mov r16, imm16` in the same block. Stack depth alone cannot separate this from a dispatcher that pushes arguments
for the arms to pop, so nothing looser is accepted. If it matches and the jump node is `IsLive`, enqueue `CS:imm16`
as a `PushedReturn` item. Use the edge type the CFG already records for an observed `ret` landing on such an
address (check how a run of this shape is recorded first) so the generator needs no change.

Tests (new fixture `speculative_pushed_return`): both positive shapes; negative twins: pushed address outside the
image, nothing pushed, a dispatcher that pushes arguments for the arms to pop (a real tail jump). Mutation: accept
any push before the jump; the argument-pushing twin's oracle fails.

Expected golden changes: only fixtures with the shape (likely none outside the new fixture; say so).

### D5. Catalogue entries seed exploration

Source: `tasks/codeDiscoveryTechniques.md` 4.6 (debug symbols), 4.13 (hint files). The symbols file is the existing
hint file; this item makes its entries discover code instead of only naming blocks that already exist.

Plan: subscribe to `LoadedImageRegistry.ImageLoaded`; for each `FunctionCatalogue` entry inside the loaded image
with no node yet, drain a `CatalogueEntry` item (no predecessor). The bytes are as loaded, so the entries are
decoded at once. No new file format; a future debug-symbol reader (TDINFO, CodeView) only has to fill the catalogue.

Tests: check first how a fixture can supply a symbols file (`EmulationStateDataReader.ReadGhidraSymbolsFromFileOrCreate`
reads it from the recorded data directory); if the fixture runner cannot, add that to the runner here. A fixture
whose symbols file names a function the run never calls: the generated code contains it as a speculative method,
and nothing else changes. Negative: an entry naming bytes that decode as invalid adds no poison (build it like D3's
poison section).

Expected golden changes: only the new fixture.

### D6. Handlers installed with `int 21h/25h`

Source: `tasks/codeDiscoveryTechniques.md` 4.7.

Plan:
1. Trigger: `DosInt21Handler.SetInterruptVector(vector, segment, offset)` runs; the handler address comes from the
   registers at the moment of use.
2. Enqueue `segment:offset` as an `InterruptVector` item (no predecessor) through the trusted-bytes check; pending on
   the `int 21h` node otherwise, retried at its next execution.
3. When the vector is one the machine can invoke on its own (the hardware IRQ vectors `08h`-`0Fh` and `70h`-`77h`,
   and the vectors the emulator's own handlers call: find them in the BIOS/DOS stubs, at least `1Ch`, `1Bh`, `23h`,
   `24h`), register the decoded entry as an execution-context entry point the way
   `SeedKnownSafeHandlersAndRegisterEntryPoints` does, **without** trust (program code has not earned the emulator
   handlers' trust; D2 decides its continuations). Other vectors are only explored: an `int n` reaches them.
4. Check that the generated hardware-interrupt dispatch (`HardwareInterruptSetup`, the `HardwareInterruptFunction`
   switch) reaches an entry registered this way, as it does for the seeded emulator handlers; extend it here if not.

Tests (new fixture `speculative_set_vector`): the program sets an IRQ0 handler with `int 21h/25h` and programs the
PIT only on the selector-1 arm; the handler writes a marker. Discovery never fires the timer; the unobserved run
fires it and reaches the marker. Negative twin: the vector points outside the image at memory the program fills
later; the entry stays pending and the unobserved run fails as untested.

Expected golden changes: the new fixture, and fixtures that call `int 21h/25h` (check `int_service_calls.asm`).

### D7. Watched pointer cells; handlers written directly into the IVT

Source: `tasks/codeDiscoveryTechniques.md` 4.7. Programs often write the IVT directly
(`mov word [es:8*4], handler; mov [es:8*4+2], cs`), as `interrupt_contract_unseen_handler.asm` does.

Plan:
1. **Watched cells** (shared with D8): a memory cell (2 bytes for a near pointer, 4 for a far pointer) with
   dependents to re-evaluate when it is written. Use one `MultiAddressBreakPoint` the way `ChangedMemoryMap` does;
   a write that stores the value already there is ignored.
2. A far cell is re-evaluated when **both** its words have been written since its last evaluation, so the pair
   `(new offset, old segment)` between two writes is never read. D9 reads the cells whose second word never came.
3. **IVT:** watch the entries of the vectors D6 step 3 lists. On re-evaluation, treat the value as D6 steps 2-4
   do.

Tests (new fixture `speculative_ivt_write`): the program writes an IRQ0 handler directly into the IVT and enables
the PIT only on the selector-1 arm; the unobserved run reaches the handler's marker. Negative twin: the offset word
is written and the segment word is not; the vector is never evaluated during the run (golden-only). Mutation:
evaluate after each word; the twin's golden gains a junk entry.

Expected golden changes: the new fixture and `interrupt_contract_unseen_handler` (its handler is now present,
speculative).

### D8. Register values at the anchor

Source: `tasks/codeDiscoveryTechniques.md` 4.4 (known segment registers on speculative paths), extended to all
registers. This is what reaches the Watcom program's `call near DI` sites (11) and pointer globals (4).

Facts: a speculative path starts at an observed instruction, its **anchor** (the `observed` argument of
`ExploreFrom`). At that moment the CPU state is the state before the anchor executes. Along a speculative path, a
register keeps that value as long as no instruction on the path may write it. So for a speculative site reached
without such a write, the anchor's register value is the value the site would see on this path, at this execution.
Other paths may give other values; that is fine, since every candidate is guarded.

Plan:
1. **Register writes, in CfgCpu.** A conservative function from a `CfgInstruction` to the set of 16-bit general and
   segment registers it may write: walk its `ExecutionAst`; an assignment whose target is a `RegisterNode` or
   `SegmentRegisterNode` adds that register (any width adds the full 16-bit register); any node the walker does not
   understand (helper calls, string operations, stack operations, control-flow nodes other than the transfer
   itself) adds **all** registers except CS. A call or `int` adds all registers except CS (the callee may write
   anything). It over-approximates on purpose; it is not a model of effects.
2. **Known registers on items.** `ExploreItem` carries the set of registers still valid since the anchor and the
   anchor itself. `ExploreFrom` starts with all registers valid; each enqueued successor drops what the instruction
   may write. CS is always known (the item's own segment). Converging on an existing node stops, as today.
3. **Sites.** When a speculative node with known registers is one of:
   - `jmp/call R` (near): candidate `CS:R`;
   - `jmp/call word [seg:const]`, `[seg:R]`, `[seg:R+disp]` with seg (and R) known: the cell at that address;
   - `jmp/call dword [seg:...]` (far) with the same conditions: a 4-byte cell;
   register the site as a **dependent of its anchor** with the registers it needs.
4. **Evaluation.** Each time the anchor executes (a flag on the node keeps the common case to one test), evaluate
   its dependents with the CPU's current values: read the register, or read the cell. A cell value read is a
   `PointerValue` candidate, a register value a `RegisterValue` candidate; both go through the trusted-bytes check
   and the refused values (3.2), with the edge type of the transfer. The cell also becomes a watched cell (D7), so a
   later write by the program re-evaluates it.
5. **Observed sites** need nothing new: their targets are observed at each execution.
6. Out of scope here: `[seg:R+disp]` with a bound (a table on a speculative path). D10 covers it if the census shows
   it.

Tests (new fixture `speculative_anchor_values`): S1, a function called with a callback in DI that calls it on the
observed path; on the unexecuted arm of a branch in the same function, `call di` then a marker (the printf shape).
S2, `call [ds:const]` on an unexecuted arm, the global initialized in the image. S3, the same global written by the
program after the anchor first executes (watched cell). S4, `call [ds:bx]` with BX set before the branch. Negative
twins: DI written on the speculative path before `call di` (`mov di, ax`); a global holding 0. Mutations: ignore
writes on the path (S1's twin resolves, golden-only); no watched cell (S3's unobserved run fails); no anchor
re-evaluation (a variant of S1 whose callback differs between two executions of the function, the second one taken
only in the unobserved run, fails).

Benchmark. Expected golden changes: speculative targets at register and pointer call sites on unexecuted paths;
report the Watcom program's counts for `call near DI` and the pointer globals.

### D9. Dump-time retry

Plan: when the dump is written (before the CFG snapshot), retry every pending candidate whose bytes are still as
loaded (`IsArmed`) or match an observed node, and every far watched cell whose second word never came (D7 step 2).
Nothing outside the images is decoded. This is the only work done at dump time: final memory is not the memory the
code ran with (3.1).

Tests: a fixture whose only pending candidate becomes trusted after its trigger last fired (its bytes restored to the
as-loaded value), and a negative twin whose bytes stay changed. Mutation: retry everything; the twin gains a junk
entry (golden-only).

### D10. If: table bounds beyond the fixed patterns

Source: `tasks/codeDiscoveryTechniques.md` 4.2 (Reko's backward slicer, NX2navi's jump table resolver), 6.4
(Reko's `switch.asm`, `duffs_device.asm`).

Do it if the census shows indirect transfers reading `[seg:R+disp]` that D3 and D8 do not cover.

Plan: replace D3's fixed sequence by a small backward walk that tracks **one** index register through the
transfer's block and its single predecessors (at most 16 instructions) as a linear function of one guarded value:
`R = v * k + c`. Accepted steps: `mov`/`xchg` between registers, `shl R, 1..3`, `add R, R`, `add R, imm`,
`xor Rh, Rh` and `cbw` (as in D3), `mov Rl, byte [mem]` followed by `xor Rh, Rh` (byte index loaded from memory).
Accepted bounds: a guard `cmp v, N` with the right polarity, or `and v, 2^n - 1` (bound `2^n - 1`). Any other
instruction that writes a tracked register refuses. The entries are read at `disp + c + v * k` for `v = 0..bound`. When
the compared value is itself already scaled (`shl si, 1; cmp si, 6; ja; jmp [es:si+T]`, the `data_jump_tables.asm`
shape), the walk also records that v is a multiple of the scale, and only those values are read (`si = 0, 2, 4,
6`). When no scale step is found at all, the index is a byte offset into a word table, so only the even offsets
after the bias start a whole entry and are read (`Bound = (high - low) / 2`, `Step = 2`); reading every byte
offset produced junk targets made of two half entries at Dune `017D:A337`. Never accept a table whose bound was
not found. Speculative table sites (D8's out-of-scope case) use the anchor's segment value.

Tests: one section per accepted step and bound, each with a twin that breaks it; `data_jump_tables.asm` now gains
speculative cases (expected golden change).

### D11. If: callees proved to return by their own scan

Source: `tasks/codeDiscoveryTechniques.md` 4.11 (second kind of evidence).

Do it if the census still shows `Untested return from call` at calls to callees that never returned in the run.

Plan: a callee entry with no CFG evidence is "known to return" when its speculative subgraph (it is explored, D1)
ends only in `ret`/`ret n`/`retf` with the stack balanced on every path: track SP deltas through `push`/`pop` of
registers, segment registers and immediates, `sub/add sp, imm`, the `push bp; mov bp, sp ... mov sp, bp; pop bp`
and `leave` frame, and refuse on any other SP write, any indirect transfer, any call to a callee not known to
return, any `int` that D2 does not accept, and any write through `SS:[BP+n]` or `SS:[SP+n]` into the return
address. Re-evaluate when the subgraph changes.

Tests: a callee never called in the run, reached from an unexecuted arm, with a balanced frame: its continuation is
explored. Twins: an unbalanced `pop`, a write to `[bp+2]` in a `push bp; mov bp, sp` frame. Mutation: skip the
return-address write check; the second twin's continuation appears (golden-only).

### D12. REJECTED (2026-11-29, maintainer): code variants the program writes but never executes

Do not implement. A write over code is not evidence of a new variant: Dune, for example, overwrites init code with
data once it is no longer needed. `CfgCpu` records a variant only when it executes, never when code is overwritten.

Source: `tasks/codeDiscoveryTechniques.md` 4.8. Today a variant the run executed becomes a selector case
(`SelectorSignatureMatches`); a variant the program writes but the run never executes fails as
`Untested code variant at`.

Do it if the census shows `Untested code variant` hits in the real program.

Plan:
1. **Design note first, for approval before code:** how a speculative variant attaches to a selector without
   breaking the invariants the code states today (`NodeLinker.CreateSelectorNodeBetween` throws on a speculative
   operand; `SpeculativeExplorer.Drain` relies on selectors only joining observed variants; the reconciler and the
   pruner sweep speculative nodes). List every place that relies on the invariant, and say how the generator prints
   a selector with a speculative variant (guarded like any speculative entry).
2. **Trigger on write.** When `CurrentInstructions.OnBreakPointReached` evicts an observed instruction because a
   write changed its bytes, record its address. At the next instruction fetch (one emptiness test), decode the bytes
   now in memory at each recorded address as a `CodeVariant` item, unless a node with that final signature already
   exists there. The bytes are real at that moment: no constant-store analysis is needed (this is why dos_re's
   static approach and `ExecutableAddressWrittenBy` are not used).
3. A patch written over several instructions produces intermediate variants; they are speculative, never poisoned,
   and the report counts them.

Tests (new fixture `speculative_written_variant`, `selfmodifyterminator.asm`'s shape): the program always patches a
`jne` into a `jmp`, but executes the patched instruction only on the selector-1 arm; the discovery run (selector 0)
writes the variant and branches away. The unobserved run executes the variant and reaches its marker (fails today
with `Untested code variant`). Twin: a variant written and overwritten again before the next fetch is not decoded
(golden-only).

### D13. Trusted bytes for code images

Needs `tasks/overlayCodeImages.md` to have landed. Extend the trusted-bytes rule (3.2): a byte is also trusted when
it still holds what was written when the current code image at that address was loaded. Re-run D0's census on the
VROOMM program of that plan (Betrayal at Krondor) and report how many pending candidates become decodable.

### D14. Final checkpoint

- Re-run D0's census (static and runtime) and the benchmark on the final commit; report the difference per message
  kind and per item, and the Watcom program's table from section 2 before and after.
- Report the candidates still pending at the end of the real-program run, by source and by reason (outside every
  image, changed image bytes, refused value, cap reached).
- Update `doc/cfgcpuReadme.md` (one section on discovery sources and their triggers) and mark the implemented
  techniques in `tasks/codeDiscoveryTechniques.md`.

## 7. Not in this plan, and why

- **Indirect calls whose register comes from the caller and is not live at any anchor** (for example a callback
  parameter of a function never entered in the run): needs interprocedural value tracking, which only the generator
  has (3.3). Revisit with D14's numbers.
- **Seeds from MZ relocations** (`tasks/codeDiscoveryTechniques.md` 4.6): a relocated word preceded by a plausible
  offset is only a guess, and segment values are read at use time anyway (D3, D8). Bad seeds create junk partitions.
- **Seeds from immediates** (`mov reg, imm16` that happens to point into code, 4.7): same reason.
- **Switch arms as alternate entries, function boundary rules** (4.3, 4.10): the partitioner already handles shared
  code and cross-partition jumps; this affects readability, not coverage.
- **Shingled disassembly** (4.12): treats overlapping instructions as conflicts, which drops exactly the
  hand-written DOS code that jumps into the middle of instructions.
- **Unpackers and code blobs** (4.9): Spice86 runs the unpacker; code loaded at run time is observed when it runs.
- **Start-up code recognition** (4.6): naming only, not discovery.
