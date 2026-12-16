# AGENTS

Guidance for AI agents working in the Spice86 repository.

## Project Overview
Spice86 is a .NET 10 cross-platform emulator for reverse engineering real-mode DOS programs. It enables running, analyzing, and incrementally rewriting DOS binaries in C# without source code.

## Architecture & Module Boundaries

### Project Structure
- **`Spice86.Core`**: Core emulation engine (CPU, memory, devices, DOS/BIOS handlers)
- **`Spice86`**: Main application with Avalonia UI (ViewModels, Views, manual composition root)
- **`Bufdio.Spice86`**: Audio subsystem (PortAudio bindings)
- **`Spice86.Logging`**: Serilog-based logging infrastructure
- **`Spice86.Shared`**: Shared interfaces and utilities
- **`Spice86.Tests`**: XUnit tests with FluentAssertions and NSubstitute

### Dependency Injection
The entire emulator is assembled in `Spice86DependencyInjection.cs`:
- Constructor creates the full object graph with explicit dependencies (no IoC container)
- Order matters: components are constructed in dependency order
- Components are wired together with event handlers and shared state
- Entry point is `Program.cs` which instantiates `Spice86DependencyInjection`
- **`Spice86DependencyInjection` is the central composition root** - understand its structure when working with dependencies
- The `Machine` class aggregates emulator components (CPU, memory, devices). Override code receives it (`CSharpOverrideHelper`). Emulator code does not: a component takes the specific components it needs (`CfgCpu`, `Memory`, `Stack`, ...) as constructor parameters, never `Machine`.

### CPU Execution Model
**`CfgCpu`** is the sole CPU implementation (Control Flow Graph-based executor):
- Builds dynamic CFG for analysis and future JIT compilation
- Tracks instruction variants for self-modifying code via selector nodes
- Maintains execution context hierarchy for hardware interrupts
- See `doc/cfgcpuReadme.md` for detailed CFG architecture

## Critical Workflows

### Building & Running
```text
# Build from repository root
dotnet build src/Spice86.sln

# Run with executable
dotnet run --project src/Spice86 -- -e path\to\program.exe

# Run tests (excluding SingleStepTest - see note below)
dotnet test --project tests/Spice86.Tests -- --filter-not-class '*SingleStepTest*'

# Run a single test class / method
dotnet test --project tests/Spice86.Tests -- --filter-class '*GeneratedCodeMachineTest*'
dotnet test --project tests/Spice86.Tests -- --filter-method '*TestStiPending*'

# Opt-in: compile the C# every test generates and append one row per test to a TSV coverage report (path must be absolute)
SPICE86_GENERATED_CODE_COVERAGE=$PWD/tmp/generated-code-coverage.tsv dotnet test --project tests/Spice86.Tests -- --filter-not-class '*SingleStepTest*' --filter-not-class '*GeneratedCodeCoverageReportTest*'

# Opt-in: run the tests with the JIT executing each instruction's execution AST after the IR round trip of the code generator (no filter, so SingleStepTest is included)
SPICE86_JIT_GENERATOR_IR=1 dotnet test --project tests/Spice86.Tests

# Opt-in: also run every catalogue scenario with the JIT-compiled CPU (JitMode.CompiledOnly) against its oracle and goldens, e.g. after updating the expression compiler
SPICE86_JIT_COMPILED_RUN=1 dotnet test --project tests/Spice86.Tests -- --filter-class '*AsmScenarioTest*'

# Opt-in: also generate every catalogue case at the AsmExact level and check it against the interpreter before every instruction (the asm-exact.yml CI job runs it)
SPICE86_ASM_EXACT=1 dotnet test --project tests/Spice86.Tests -- --filter-class '*AsmScenarioTest*'

# Opt-in: code coverage of the code generator (ReverseEngineer/CfgCodeGeneration) over the golden tests only; the settings path must be absolute (it is resolved from the test binary folder)
dotnet test --project tests/Spice86.Tests --no-build -- --filter-class '*AsmScenarioTest*' --filter-class '*GeneratedCodeMachineTest*' --filter-class '*SpeculativeCfgTest*' --coverage --coverage-output-format cobertura --coverage-output generator.cobertura.xml --coverage-settings "$PWD/tests/Spice86.Tests/GeneratorCoverage.config.xml" --results-directory "$PWD/tmp/generator-coverage"

# Opt-in: run an instrumented copy of every generated program and append one row per generated statement (ran or not) to a TSV report (path must be absolute)
SPICE86_GENERATED_CODE_PROBES=$PWD/tmp/generated-code-probes.tsv dotnet test --project tests/Spice86.Tests --no-build -- --filter-class '*AsmScenarioTest*' --filter-class '*GeneratedCodeMachineTest*' --filter-class '*SpeculativeCfgTest*'
```

> **Generator audit tools**: the two commands above measure which generator paths no golden reaches and which generated statements never run. `tasks/done/phase3/14-generator-coverage-audit.md` ("Measurement runs") has the one-liners that turn their output into lists of uncovered lines and a per-construct table.

> **Test filter syntax rule**: the test project runs on xUnit v3 through Microsoft.Testing.Platform (`TestingPlatformDotnetTestSupport` in `tests/Directory.Build.props`). The VSTest-style `--filter 'FullyQualifiedName~...'` is **silently ignored** (warning `MTP0001`) and runs the whole suite, SingleStepTest included. Always pass filters after `--` using `--filter-class`, `--filter-not-class`, `--filter-method`, `--filter-not-method` with `*` wildcards.

> **SingleStepTest exclusion rule**: `SingleStepTest` runs millions of CPU instruction test cases and take an extremely long time to complete. **Always exclude it** using `-- --filter-not-class '*SingleStepTest*'` unless the change being tested directly touches CPU instruction decoding, execution, or flag handling (e.g. changes to `CfgCpu`, instruction parsers, ALU operations, or flag computation). When in doubt, exclude it.

> **Test output rule (agents only)**: no need to redirect `dotnet test` output to a file. On success the console summary is short (a single `Passed! - Failed: 0, Passed: N ...` line), so run it directly and read the summary. Only capture to a file when a run actually fails and you need the full failure detail.

> **Direct failure diagnostics**: if the MTP summary points to an inaccessible ignored `bin/` log, `dotnet run --project tests/Spice86.Tests --no-build -- -class- '*SingleStepTest*' -reporter quiet -noLogo -noColor` runs the xUnit executable directly and prints failures. This direct runner uses `-class` / `-class-` / `-method`, not the MTP `--filter-*` syntax above.

> **Temporary generated projects**: setting `TMPDIR` inside this repository makes the HTTP generated-client tests' temporary consumer projects inherit ancestor `Directory.Packages.props`; the reviewed tests then fail with NU1008. This is separate from ASM code generation. Do not change package security/settings to hide it.

> **Compile report scope**: `SPICE86_GENERATED_CODE_COVERAGE` only compiles dumps; it does not execute them or enforce golden coverage. Rows represent emulator lifetimes, not unique ASM scenarios. A report with zero compile errors is not proof of generated-mode behavioral coverage.

> **Long-running test rule (Kiro agents only)**: the foreground shell tool (`execute_bash`) enforces a hard wall-clock cap (roughly 25-60s in practice) that fires *before* the `timeout` argument. When it trips it force-returns exit 1 while the detached `dotnet` process keeps running and completes normally, which looks exactly like a crash (abrupt exit 1, no test summary, no dump) but is not one. Any test run expected to exceed ~25s (the full suite is ~2 min; `CfgGraphReloadTest` alone is ~55s) MUST be launched with the background-process tool (which has no such cap), writing a completion marker, then polled with short (<20s) foreground calls until the marker appears. Do not conclude a suite "crashed" from a bare exit 1 with no summary; re-run it in the background and check the real result first. Splitting the run with `--filter-class` so each foreground run stays under the cap also works.

> **Readability baseline regeneration rule**: the readability baseline is one table, `tests/Spice86.Tests/Resources/GeneratedCodeReadability/bounds.tsv`, with one row per scenario key and part. It regenerates through the tightening path of the "Readability bound tightening rule" below. A missing minimum means 0; a missing optional maximum means no bound.
>
> **Codegen idioms document regeneration rule**: `doc/codegenIdioms.md` regenerates with `SPICE86_WRITE_CODEGEN_IDIOMS=1 dotnet test --project tests/Spice86.Tests -- --filter-class '*CodegenIdiomsDocTest*'`; the test fails when the committed document differs from the rendering.
>
> **Readability bound tightening rule**: the `bounds.tsv` bounds are tightened only by a deliberate pass. To tighten, enable the commented-out `GeneratedCodeMetricsAssertions.WriteTightenedBounds` call in `GeneratedCodeMachineTestRunner.CompileGeneratedProgram`, rebuild, run the catalogue command serially, require a second pass to change nothing, disable the call again, rebuild and review the diff. It only lowers maximums and raises minimums; a scenario without a baseline row gets one from its first measured values.

> **Real program runs (agents only)**: a run of the real program (`dotnet run --project src/Spice86 -- ...` or `dotnet .../Spice86.dll ...`, for example a benchmark, a profile or a manual check) opens three servers by default: the HTTP API on port 20000, MCP on port 8081 and GDB on port 10000, so a second run on the same machine (another agent, another worktree) fails to open them. Pass `--HttpApiPort 0 --McpHttpPort 0 --GdbPort 0` (0 disables each server) and keep only the ones the run needs. A benchmark compares two builds with the same flags (measurements taken before this rule ran with the three servers on). Tests are not concerned: `Spice86Creator` already sets the HTTP API and MCP ports to 0, and its GDB port stays 0.

### Automated PR reviews

After opening a non-draft PR, wait for CodeRabbit and Copilot reviews when enabled. Check each finding against the PR and its base branch. Treat suggestions as recommendations, not requirements.

- Fix and test regressions introduced by the PR. Accept simple changes that reduce complexity without expanding the scope.
- Decline nitpicks that add unnecessary code or complexity. Use evidence to explain false positives.
- Leave unrelated pre-existing issues out of the PR. If the PR makes an issue worse, fix the regression here and open a separate PR for any broader fix.
- Discuss major design changes with the maintainer before implementing them.
- Reply to each review thread with the decision and reason. For fixes, cite the commit and relevant tests.
- After pushing fixes, wait for CI and any new automated reviews. Do not repeat review cycles for minor preferences.
- Report unresolved findings and any unavailable checks or reviews before declaring the PR ready. Never merge without an explicit request.

### Debugging Workflow
- **GDB Integration**: Server runs on port 10000 by default (`--GdbPort 10000`)
  - Use `--Debug` to pause at startup for breakpoint setup
  - Custom GDB commands via `monitor` (e.g., `monitor dumpall`, `monitor breakCycles 1000`)
- **Seer Client**: Use `seergdb --project doc/spice86.seer` for GUI debugging
- **Internal Debugger**: UI-based debugger with disassembly, memory, CPU state views

### Reverse Engineering Process
1. Run DOS program in Spice86
2. Emulator dumps `spice86dumpMemoryDump.bin` and `spice86dumpExecutionFlow.json` to `--RecordedDataDirectory`
3. Load dumps in Ghidra via [spice86-ghidra-plugin](https://github.com/OpenRakis/spice86-ghidra-plugin)
4. Generate C# override classes from decompiled functions
5. Implement `IOverrideSupplier` to register overrides at segmented addresses
6. Run with `--UseCodeOverride true` to replace assembly with C# incrementally

## Code Override System

### Override Registration Pattern
```csharp
public class MyOverrideSupplier : IOverrideSupplier {
    public IDictionary<SegmentedAddress, FunctionInformation> GenerateFunctionInformations(
        ILogger loggerService, Configuration configuration,
        ushort programStartSegment, Machine machine) {
        return new MyOverrides(new(), machine, loggerService, configuration).FunctionInformations;
    }
}

public class MyOverrides : CSharpOverrideHelper {
    public MyOverrides(IDictionary<SegmentedAddress, FunctionInformation> funcInfos,
                       Machine machine, ILogger logger, Configuration config)
        : base(funcInfos, machine, logger, config) {
        DefineFunction(0xF000, 0xA1E8, MyFunction_F000_A1E8_FA1E8);
        OverrideInstruction(0xF000, 0xFFF0, MyInstructionOverride);
        DoOnTopOfInstruction(0xF000, 0xFFF3, MyInstructionHook);
    }
    
    public Action MyFunction_F000_A1E8_FA1E8(int loadOffset) {
        // C# implementation
        return NearRet(); // or FarRet(), FarJump(), etc.
    }
}
```

Hand-written overrides registered with `DefineFunction` hand control back to the interpreter at whatever CS:IP their action leaves. Generated code is strict because its helper sets `ObservedTransfersOnly => true`, which `DefineFunction` copies into each registration. Its transfers must land on another override or the expected return address and never fall back to the interpreter.

### CSharpOverrideHelper Capabilities
- Access CPU state via `State`, `Stack`, `Memory`, `UInt8/16/32` indexers
- Control flow: `NearRet()`, `FarRet()`, `NearCall()`, `FarCall()`, `FarJump()`, `Hlt()`
- Jump dispatching for computed/self-modifying jumps via `JumpDispatcher`
- See `tests/Spice86.Tests/CSharpOverrideHelperTest.cs` for patterns

### Memory Data Structures
Wrap memory regions in typed accessors:
```csharp
public class GlobalsOnDs : MemoryBasedDataStructureWithDsBaseAddress {
    public GlobalsOnDs(IByteReaderWriter memory, SegmentRegisters segmentRegisters) 
        : base(memory, segmentRegisters) { }
    
    public int GetDialogueCount47A8() => UInt16[0x47A8];
    public void SetDialogueCount47A8(int value) => UInt16[0x47A8] = (ushort)value;
}
```
Variants: `MemoryBasedDataStructureWithCsBaseAddress`, `MemoryBasedDataStructureWithSsBaseAddress`, etc.

## Project-Specific Conventions

### Critical AI Agent Guidelines
- **This is a C# project** - never suggest Python solutions
- **No scripts outside the project** - do NOT create temporary scripts (Python, Bash, PowerShell, Node, etc.) anywhere on the filesystem, including `/tmp`, the user's home directory, or any location outside the workspace. Do not create throwaway helper scripts inside the workspace either. Use the available tools (file editing, grep, search, terminal one-liners) directly. If a multi-step computation is truly needed, run it as an inline shell one-liner in the terminal without writing a file.
- **Use `tmp/` for temporary files** - if a temporary file must be written (e.g., captured command output, intermediate data), place it inside the `tmp/` folder at the root of the repository. Never write to `/tmp` or any path outside the workspace.
- **Avoid complexity** - keep cyclomatic complexity low, prefer simple, linear code over nested conditionals
- **Default parameters, not forwarding overloads** - when most callers pass the same value, an optional parameter with a constant default is fine (`bool verify = false`, `int maxLinesPerFile = MaxLinesPerFile`). Do not write an overload or a constructor whose only job is to call another one with a default value: use one member with optional parameters instead. A default that cannot be a constant (an object such as `GenerationPolicy.Strict`) is passed explicitly by every caller; do not make the parameter nullable just to default it. At a call site, name a `bool` or bare-number argument whose meaning is not obvious (`verify: true`).
- **Nullable only for a real absent state** - prefer non-nullable types; a field or dependency is nullable only when its absence is a real, distinct state (e.g. a feature disabled by a flag). When a nullable feature-gate would otherwise force `?.`/`is not null` guards across many call sites, prefer a null-object (no-op) implementation or unconditional construction over a nullable reference.
- **No complex ternary expressions** - avoid nested, chained, or multi-line ternaries; simple single-line ternaries with short operands are allowed (e.g. `int x = a > b ? a : b;`). When both branches of an `if`/`else` only assign the same variable and each branch is a single simple expression, write it as a ternary instead: CodeQL flags the `if`/`else` form as a missed ternary opportunity. A condition or a branch that is not a single simple expression must use explicit `if/else`
- **Comments** - write self-documenting code with clear names. XML doc comments are required on public types and members only (the compiler checks them), in one or two sentences that say what the member does, not how; do not repeat the signature or list obvious parameters. On internal and private members, write a doc comment only when the name and types are not enough: a non-obvious contract, an invariant, a reason. No inline comment that restates the next line
- **Removals shrink the diff** - when asked to remove something, delete it. Do not add replacement code, compatibility shims, flags, fallbacks or "removed" comments unless asked. Check with `git diff --stat` that the diff removes more lines than it adds.
- **One source of truth: factor, do not add** - before adding a type, record, table, list, enum, flag or analysis, search for an existing one that holds the same fact (the same registers, addresses, names, read/write sets or rule) and reuse or extend it. Do not add: a second model of a fact with a converter between the two; a table that repeats another table in another order or with other names; a record that copies the fields of another object (hold the object); a side dictionary keyed by an object that already has a record; a property set after construction; the same algorithm in two classes (move it into one shared helper). A bigger diff is not "safer": when new code covers old code, delete the old code in the same change, and prefer the change that removes more lines than it adds. Production code must not change shape for tests: no nullable inputs, settable properties, counters or members that only tests use. In the report, list each new type and table and say why no existing one could hold its data, and explain every file where `git diff --stat` shows many more additions than removals.
- **Simple English, short answers** - many readers are not native English speakers. In messages, comments, docs, commits and PR descriptions, use common words, short sentences and active voice; avoid idioms. When one sentence is enough, write one sentence.
- **No references to plan/spec sections in code** - never point comments, XML docs, or test names at sections of a plan, spec, or implementation-tracking document (e.g. "Phase 5", "Gap D", "Rule 4", "section S6.1.1", "Test 18", "implementation plan"). Those documents are temporary or drift over time, leaving dangling pointers that mean nothing to a future reader. Describe the actual behavior, invariant, or scenario directly instead.
- **Docs describe current behaviour** - the documents under `doc/` describe what the code does now and how it is tested. History ("no longer", "used to"), mutation results and maintainer decisions go into commit messages and PR descriptions, not into the documents.
- **Build and test** - for any task that changes code or tests: while iterating (fix, review rework), build and run only the narrow test classes that cover the change, plus the golden catalogue when generated output can change. A change under `src/Spice86.Core/Emulator/ReverseEngineer/` or `src/Spice86.Core/Emulator/CPU/` also runs the catalogue once with `SPICE86_ASM_EXACT=1`. On the final state of the task, right before it is committed or handed back, build with no warning and run the full suite (without `SingleStepTest`) once; run it again only if code changed after that run. Do not stop until it is green.
- **Enforce TDD** - write the test first and see it fail for the expected reason, then make it pass by changing the implementation.
- **Clear test code style** use explicit Arrange/Act/Assert structure, avoid long setup blocks, and reduce duplication with small helpers.
- **Generator pass legality** - a new code-generator pass states each legality condition with the IR effects model (`IrValues`, `IrTokens`, `MayFault`, `DeliversInterrupts`; `IrSsa.SameVersions` is the move/merge rule) in its summary, and adds one ASM fixture section per condition whose result region fails when the condition is dropped (a mutation check).
- **Generated-code readability gates are requirements** - preserve their intent across refactors, even when helper classes, method names or emitted shapes change. Raising an upper bound, lowering a lower bound, deleting a metric/assertion, excluding fixtures or methods, or changing the collector so it counts less is generally a red flag and needs explicit justification. Do not weaken a gate merely to make a failing implementation pass, and do not automatically refresh metric baselines during golden regeneration.
  - For every relaxation, identify the affected fixture and metric, old/new limits and measured values, show before/after generated C#, and explain the concrete correctness requirement or readability improvement that warrants the tradeoff. Include relevant behavioral validation. "The old API was removed", "the goldens changed" and "the tests now pass" are not sufficient reasons.
  - Prefer adapting the collector/assertion to the replacement implementation while retaining the original quality requirement. Report any relaxation prominently in the completion report and PR description. Without a justified tradeoff, fix the implementation or report the unresolved regression; do not declare the task complete by removing the check.
  - Measure readability per fixture, with method-level diagnostics where available. New fixtures or improvements elsewhere must not hide an existing fixture's regression. Fewer repository lines do not compensate for worse generated C#. Metrics supplement behavioral tests and golden review; they do not replace them.
- **Test features, not bricks** - test behavior through a real entry point: an ASM scenario (preferred for anything the emulator executes), an interrupt call, the HTTP API, a view model. Before adding a test, check whether an existing test already fails when the new code is broken; if one does, add nothing. Add a unit test only for a case no end-to-end test can show (for example, a refusal condition or an edge case no fixture reaches). Do not test private helpers, constructors, property getters, registry contents or method signatures found by reflection. Delete tests that only helped during development once an end-to-end test covers the behavior. In the report, list each added test and the behavior it proves.
- **Pause-refresh rule for new ViewModels** - view models that refresh from a dispatcher timer must refresh at most once per pause cycle. Gate updates on `IPauseHandler.IsPaused`, track a per-pause boolean flag, and reset it on resume.

### Avalonia Telemetry
- **Avalonia telemetry must be disabled** when working on the codebase.
- The repository already has telemetry disabled in code, but it may still cause issues for AI agents.
- Be aware of this configuration to avoid telemetry-related blocking issues.

### Code Style (enforced by `.editorconfig`)
- **No `var` keyword**: Use explicit types instead (enforced by `.editorconfig`)
  ```csharp
  // Wrong
  var count = 10;
  
  // Correct
  int count = 10;
  ```
- **One top-level type per file**: Do not place multiple classes/structs/enums in the same file
  - Exception: private nested/inner types declared inside a class are allowed
  - Group related types via namespaces, not by co-locating multiple top-level types
- **No generic catch clauses**: catch the specific exceptions the code can handle.
  ```csharp
  // Wrong
  } catch (Exception ex) {

  // Correct: one clause per type, or one filtered clause when the handling is the same
  } catch (IOException ex) {
  } catch (Exception ex) when (ex is InvalidOperationException or IOException) {
  ```
  - Never an unfiltered `catch (Exception)`, `catch (Exception e)` or an empty `catch`. No build rule checks this: reviewers do.

- **No null-forgiving operator (!)**: The null-forgiving operator is **BANNED**
  ```csharp
  // Wrong - NEVER use !
  string value = nullable!.ToString();
  
  // Correct
  if (nullable != null) {
      string value = nullable.ToString();
  }
  // Or
  string value = nullable?.ToString() ?? "default";
  ```
  - Properly handle null cases with null checks, null-coalescing, or null-conditional operators
  - Don't ignore nullable warnings - fix the underlying issue
- **Avoid non-ASCII Unicode characters**: Prefer plain ASCII in source code and documentation; only use Unicode when necessary for languages that require characters outside the ASCII range (for example, Chinese). Some editors or tools may not assume UTF-8 and can render or save these characters incorrectly.
- **Do not use `#region`**: Avoid `#region`/`#endregion` blocks; keep code organized via clear structure and namespaces
- **Do not suppress warnings with pragmas**: Never disable warnings using preprocessor directives (e.g., `#pragma warning disable`). Fix the underlying issue instead.
- **Use `Path.Join`, not `Path.Combine`**: Never use `System.IO.Path.Combine`. It silently discards all earlier segments if a later argument is rooted, and CodeQL flags every call ("Path.Combine may silently drop its earlier arguments") because it cannot prove the arguments are relative. Always use `Path.Join`, which concatenates segments without dropping any. This is a very frequent CodeQL finding - prefer `Path.Join` everywhere paths are assembled.
- **Async usage restrictions**:
  - **Do NOT let async "infect" the `Spice86.Core` assembly**
  - Keep async code in the UI layer (`Spice86` project) only
  - For the UI, use Dispatcher-based timer updates (mainly used on pause)
  - **Never use sync-over-async patterns** (`Task.Result`, `Task.Wait()`, `GetAwaiter().GetResult()`) in production code or tests
  - Propagate async flow end-to-end when needed instead of blocking threads
  - This separation maintains clean architecture boundaries
- **Brace style**: Java-style (opening brace on same line)
  ```csharp
  if (condition) {
      // code
  }
  ```
- **Namespaces**: File-scoped only
  ```csharp
  namespace Spice86.Core.Emulator.CPU;
  ```
- **Nullable**: Enabled project-wide with `<WarningsAsErrors>nullable</WarningsAsErrors>`
- **Documentation**: `<GenerateDocumentationFile>true</GenerateDocumentationFile>`; see "Comments" above for what needs a doc comment
- **No fake implementations**: a method that pretends to work (returns a made-up value, silently does nothing where behavior is expected) is not allowed; implement it or throw `NotSupportedException`. A null-object for a feature that is switched off is allowed (see "Nullable only for a real absent state").
- **No magic values**: define enums or consts with clear names

### Testing Patterns
- What to test and how is in "Test features, not bricks" and "No unit tests that repeat the goldens" above.
- **Every runnable ASM scenario is catalogue-driven**
  - Register it in `tests/Spice86.Tests/AsmFixtures/AsmScenarioCatalog.cs` with one behavioral oracle. Keep child programs, overlays, includes, and data files as dependencies of the scenario that loads them, not as standalone scenarios.
  - `AsmScenarioTest` derives one theory case per generated-source golden from the catalogue; the cases run in parallel under the assembly-wide `ParallelMode.All`. Each case runs the non-discovery variants interpreted against the machine goldens, performs interpreted discovery, generates and compiles C#, executes each registered variant with the same oracle, and checks the generated-source golden. Adding a scenario therefore adds interpreted and generated coverage automatically.
  - Engine checks of the finished machine (CFG nodes and blocks, CPU shadow state) live in `AsmScenarioEngineAssertions` and attach to the fixture with `AsmFixture.WithEngineAssertions`; every emulated run of that fixture then performs them after the oracle.
  - `GeneratedCodeMachineTest` and `SpeculativeCfgTest` retain focused engine, speculative, and fault-injection checks. They are not the registration source of truth.
- Use FluentAssertions for assertions: `result.Should().Be(expected)`
- Mock with NSubstitute: `Substitute.For<IInterface>()`
- CPU tests in `tests/Spice86.Tests/CpuTests/` use SingleStepTests NuGet packages for validation

### Logging
- Inject `ILogger` (Microsoft.Extensions.Logging), check the level before expensive operations:
  ```csharp
  if (_loggerService.IsEnabled(LogLevel.Trace)) {
      _loggerService.LogTrace("Details: {Value}", expensiveOperation());
  }
  ```
- Log levels controlled by CLI: `--VerboseLogs`, `--WarningLogs`, `--SilencedLogs`

## Key Integration Points

### External Dependencies
- **Avalonia**: Cross-platform UI framework (MVVM pattern)
- **PortAudio**: Audio output via `Bufdio.Spice86` (requires `libportaudio` on Unix)
- **Serilog**: Structured logging with console/debug/file sinks
- **Morris.Moxy**: Code generation for CPU instruction parsing mixins
- **CommandLineParser**: CLI argument parsing into `Configuration` class

### Hardware Emulation Entry Points
- Memory access: `IMemory` interface in `Spice86.Core/Emulator/Memory/`
- I/O ports: `IOPortDispatcher` routes port reads/writes to device handlers
- Interrupts: `InterruptVectorTable` + handlers in `InterruptHandlers/` (BIOS/DOS/Timer/Input)
- Timer: `Timer` class wraps Intel 8254 PIT with three counters
- Video: `VgaCard` + `Renderer` for VGA/EGA/CGA modes

### Cross-Component Communication
- **GDB Protocol**: `Spice86.Core/Emulator/Gdb/` implements remote debugging protocol
- **Breakpoints**: `EmulatorBreakpointsManager` coordinates memory/IO/execution breakpoints
- **Pause Handling**: `IPauseHandler` allows pausing/resuming from UI or debugger
- **Function Tracking**: `FunctionHandler` intercepts calls/rets for CFG building and override dispatch

## Writing Task Files for an Implementer (e.g. a local LLM)

Task files (for example under `tasks/done/phase2/`) are executed by an implementer that does not share the
author's context. Write them so the implementer executes, not researches or redesigns:

- **Start with the intent**: one short paragraph on what the maintainer wants and why, before any detail.
- **Settled facts**: put everything the author measured or verified in one section that starts with:
  "These facts were measured by the task author. Do not re-check or re-derive them. The failing-first
  test is their check: if it does not fail exactly as described, stop and report." Give each surprising
  fact its one-line cause, and the path of the raw evidence (command output saved under `tmp/`).
- **Decisions (do not revisit)**: list the maintainer's choices separately from facts. Leave no options
  open for the implementer; if something really is open, say so explicitly and say who decides.
- **Exact design**: give the file, visibility and signature of every new or changed member, and say where
  each piece goes (a table works well). Show code for the tricky parts. Name the existing helper or seam
  to reuse.
- **Exact tests**: give the class, method names, arrange data and assertions; write the code for the
  central test. For each failing-first test, state the failure expected today.
- **Behavior changes**: list every intended behavior change. Everything else must stay the same.
- **Acceptance on behavior, not incidental details**: do not require an existing test to pass "unedited"
  when it also pins an implementation detail (such as host stack depth) the new design may change.
- **Stop conditions**: list the situations where the implementer must stop and report instead of working
  around them, and say what to report.
- **Golden changes**: describe the expected golden diff and give commands that prove it (for example an
  `rg` over `git diff -U0` that must print nothing). Never let the implementer edit goldens by hand.
- **File operations**: list every file the implementer may delete, restore or rename. Nothing else.
- **Verification**: give the narrowest commands that cover the change, plus one full-suite run. Check
  that every test class named in a filter exists when writing the task.
- **No stale references**: check that referenced tasks, classes, line numbers and baselines are current;
  refer to code by member name, with line numbers only as hints.
- **Completion report**: say exactly what to append (failing-first output, changed files, check outputs,
  build and test summary lines). Ask for honest gaps instead of invented evidence.
- **Plain language**: short sentences, one fact per sentence, ASCII only.

## Common Gotchas
- **Segmented addressing**: Use `SegmentedAddress` not raw offsets; linear address = segment * 16 + offset. Avoid computing addresses from `SegmentedAddress.Linear` because segmented addresses can roll over and `.Linear` does not handle this correctly. Use the `IMmu` (`TranslateAddress`) for address translation instead, as it handles rollover and access validation. Passing `.Linear` to an API that already expects a linear address is fine.
- **A20 Gate**: Memory wrapping at 1MB boundary controlled by `A20Gate` (toggle via `--A20Gate` flag)
- **EMS/XMS**: Enabled by default; disable with `--Xms false` / `--Ems false`
- **Emulated time**: every time or date the DOS program can observe (timers, DOS and BIOS date and time, file timestamps, device timing such as DMA progress and IRQs) comes from `IEmulatedClock`, or from the `DeviceScheduler`, which uses it. Emulation code never reads host time (`DateTime.Now`, `DateTime.UtcNow`, `Stopwatch`, `Environment.TickCount64`), and a host thread (audio mixer, UI, renderer) never decides emulated state, with one exception: while `IEmulatedClock.FollowsHostTime` is true (host time source, multiplier 1), the Sound Blaster runs its code from before #2562, which follows DOSBox Staging, so mixer demand, mixer channel sleep and a stopped output queue can change its DMA and IRQ timing. On any other clock they do not. Host time is allowed only where the program cannot see it: host pacing (`CpuCycleLimiter`), audio output, UI, logs, dump file names. The default clock follows host time; `--InstructionTimeScale` derives time from `State.Cycles` so that a run is reproducible (input replay depends on it), and one host time read breaks that. `--TimeMultiplier` scales the emulated clock, never one device.
- **Internal visibility**: `Spice86.Tests` has `InternalsVisibleTo` for testing internal APIs

## Reference Examples
- Override system: `tests/Spice86.Tests/CSharpOverrideHelperTest.cs`
- DI setup: `src/Spice86/Spice86DependencyInjection.cs`
- CFG CPU: `src/Spice86.Core/Emulator/CPU/CfgCpu/` + `doc/cfgcpuReadme.md`
- Real-world usage: [Cryogenic project](https://github.com/OpenRakis/Cryogenic) (Dune rewrite)
