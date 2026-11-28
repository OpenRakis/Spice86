# Session 7, 2026-11-23: code discovery follow-up 7

Branch `feature/code-discovery` (worktree `tmp/wt-discovery`), not pushed; R5 attempted and reverted. Start
`aec776426`; D42 code tip `51f2ae76c`. D43 is documentation only.

## Summary

| Item | Status | Commit | One line |
|---|---|---|---|
| R5 | failed, restored | - | Golden-only rebase conflicts; strict differential still fails at `0x0FFFC` despite `g`'s restored assignment. Attempt `7dc09c977` retained; see R5.md. |
| D42 | done | `51f2ae76c` | Bracketed saves, S9/N8 fixture, eight unit tests; catalogue 551/551 and full suite 8146/8146; see D42.md. |
| D43 | partial | `51f2ae76c` (measured code) | Headless reload: `D1F2`/`D65A` unknown, `D93E` lists none; fresh/reload census unchanged, benchmark within run spread; see D43.md. |

## Decisions taken alone
- R5: treated the persistent strict-differential failure as a rebase failure per the plan, even though the missing
  assignment R4 reported is no longer visible; the cause of the remaining divergence is not isolated.
- R5: preserved the pass-1 regen output both as `tmp/r5/pass1-golden.diff` and as `stash@{0}`
  "r5-pass1-regen-and-writer-calls" instead of discarding it; the stash can be dropped once R5.md's evidence is
  no longer needed.

## Decisions taken alone (D42)
- Entry-value proof implemented as the stricter every-writer-covered rule instead of a predecessor
  reverse-walk (a pre-push write is simply an uncovered writer); noted in D42.md.
- SP-clobber refusal added on bracketed calls, matching `VerifyDepths`.
- Mutation evidence (post-rework): predecessor-count and 16-bit-pop-width mutations each isolate their
  new named negatives; writer-coverage and same-depth mutations fail the named negatives plus preexisting
  cases; the outside-visited successor edge has no isolating test (all multi-successor shapes are
  transfers anyway) - noted in D42.md.
- Rework review fixes: `pop eR` dword now rejected via the pop AST's `StackCallValueNode.Width`;
  `UniqueRegionSuccessor` requires exactly one *decoded* successor; `ApplyStackEffect` calls in
  `MarkBracket` are gated on `MayWrite & (SP|BP)` like the existing callers (`mov ah` otherwise
  misreads as SP - latent `CalleeReturnScanner` quirk, left as found).
- `CfgGraphReloadTest` hardcodes the s1 site/target addresses; updated to the shifted `F000:0132` /
  `F000:01BD` after the fixture grew.
- Readability bounds raised only to measured actuals of the regenerated `speculative_anchor_values`.

## Decisions taken alone (D43)
- A first reload passed `-r` a flat copy of the hash folder and did not load its CFG; excluded it and repeated
  only the reloads with the hash folder under `-r`. The three-per-build fresh benchmark was valid as run.
- No forced write answer or relaxation: the first stop is `D91C->D65A` (`3DFF`), and `D1F2` is also unknown.
  `D93E` is not fixed or confirmed by this headless run. The baseline benchmark's 2.7% spread is too large to
  establish the -1.3% median difference as a speedup.

## What needs you
1. **R5 blocker (round 2).** `speculative_call_continuation` still differs by 2 bytes at `0000:FFFC` with `g`
   correct. Reproducer on `feature/code-discovery-r5-attempt`:
   `dotnet test --project tests/Spice86.Tests -- --filter-method '*SpeculativeCallContinuation*'`. R5.md names the
   candidate sites (the `F000:0070` call of `g`, and the `push bp; mov bp,sp` callees under the saved-slots
   relaxation). After a round-2 fix, redo R5; the expected readability raises are in `tmp/r5/bounds.txt`.
2. **D43 blocker.** The reloaded dump alone does not provide a known across-mask for `D1F2`; the D42 bracket
   cannot cross `D65A`'s nested call. The walk stops at `017E:D91C->017E:D65A`, lists none. Do not treat the
   last screen's memory words as recognized cases.
3. **User session for a live check** (the user, not an agent, runs the interactive game). Back up the dump first:

   ```bash
   cp -a /home/kevin/Documents/spice86dumps/dune-discovery /home/kevin/Documents/spice86dumps/dune-discovery.bak-$(date +%F-%H%M)
   cd /home/kevin/Documents/git_clones/Spice86/tmp/wt-discovery
   dotnet run --project src/Spice86 -c Release -- -e /home/kevin/Documents/spiceexe/dune/dncdprg.exe \
     -r /home/kevin/Documents/spice86dumps/dune-discovery --UseCodeOverride false --HttpApiPort 0 --McpHttpPort 0 --GdbPort 0 \
     2>&1 | tee /home/kevin/Documents/spice86dumps/dune-session.log
   ```

   In the game, go to the screen where `3F1A` failed; click a button never clicked in a recorded session
   (recognition runs only when the click links a new target); exit cleanly. In the next dump check, read the
   `Record array at 017E:D93E` lines of the log and the guarded cases at `D93E` in generated code. Only a
   live session can establish whether `3F1A` and `3F24` appear. If lists remain absent, capture the first
   uncrossed call and its write mask; do not force or infer targets from the memory file.

## Final gate
- Final build: zero warnings/errors; final non-SingleStep suite: 8146/8146
  (`tmp/d42/full-final.log`). All three golden writers are commented out; no uncommitted `src/` or `tests/`
  changes and no processes started by this work remain running. D43 has no code changes.
