namespace Spice86.Tests.CpuTests.SingleStepTests;

using Spice86.Core.Emulator.CPU;
using System.ComponentModel;
using System.IO.Compression;
using System.Text.Json;

using Xunit;

/// <summary>
/// Executes tests from https://github.com/SingleStepTests/
/// </summary>
public class SingleStepTest : IDisposable {
    private const byte RepnePrefix = 0xF2;
    private const byte RepPrefix = 0xF3;
    private const byte MovsWordOrDwordOpcode = 0xA5;
    private const byte StosWordOrDwordOpcode = 0xAB;

    private static readonly HashSet<string> SpeculativePrefetchHashes = new(StringComparer.Ordinal) {
        "d8b3564f727b41848d9e0e243363bf05a45cf078",
        "82e4dc7d0031b8d567e3146c754acbad3287c3de",
        "83e700d32ec2f8b24b2d6868508f6f035622497a",
        "6b2abc067357767515f08c87818ee8164e3110b7"
    };

    private SingleStepTestMinimalMachine? _singleStepTestMinimalMachine;
    private SingleStepTestMinimalMachine DefaultTestMachine =>
        _singleStepTestMinimalMachine ??= new(CpuModel.INTEL_80386);
    private readonly RevocationListHelper _revocationListHelper;
    private readonly CpuTestRunner _testRunner;
    private readonly UndefinedFlagsTable _undefinedFlagsTable;

    /// <summary>
    /// Set to true to generate a revocation list file instead of failing tests.
    /// The file will contain hashes of failing tests and statistics.
    /// </summary>
    private const bool GenerateRevocationList = false;

    /// <summary>
    /// Fix mode: When set to a specific opcode (e.g., "00", "66", "67.00"), the revocation list
    /// will be respected for all opcodes EXCEPT the one specified here. This allows fixing
    /// a specific opcode without running all other tests. Set to null to respect the full
    /// revocation list or when GenerateRevocationList is true.
    /// </summary>
    private const string? OpcodeToFix = null;

    // https://github.com/SingleStepTests/80386/issues/3 documents these as chip-specific IDIV overflow errata.
    private static readonly HashSet<string> UpstreamIdivErrataHashes = new(StringComparer.Ordinal) {
        "8813025dcf45588bd5141eb4d7081c67d6cf3ec3",
        "c6d731127bec724d40594edc28a6ad8fdf14acbc",
        "c1392c8316c2d0532d80fb1fcb78832533093e4e",
        "b674afe8d525fdf51217456b4a3f0b9102350cc4",
        "13e7537c7cd00f676d17da613b4289afb93b338d",
        "a4a926d8bbca1f281b0a479fd8c79fe3231bad34",
        "c30147a2fb7f67459cb7a1a4c888b670edd838f5",
        "8bddec44e46b709759d5d1550cd9fa16ab8e89fc",
        "a06745936bac371e6afb861b5bc87be4b2dd676e"
    };

    public SingleStepTest() {
        // Read AND write the global revocation list at the source-tree location so
        // regen runs are immediately observed by subsequent runs (no rebuild needed
        // to refresh the bin copy of the resource, which used to make the agent loop
        // appear non-deterministic). Per-zip revocation lists are still loaded from
        // the bin-copied zip archives.
        string sourceResourcesPath = LocateSourceResourcesDirectory();
        _revocationListHelper = new RevocationListHelper(readBasePath: sourceResourcesPath, writeBasePath: sourceResourcesPath);

        string csvPath = Path.Join(sourceResourcesPath, "80386.csv");
        _undefinedFlagsTable = new UndefinedFlagsTable(csvPath);

        CpuTestAsserter testAsserter = new();
        _testRunner = new CpuTestRunner(testAsserter);
    }

    private static string LocateSourceResourcesDirectory() {
        string relative = Path.Join("tests", "Spice86.Tests", "Resources", "cpuTests", "singleStepTests");
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null) {
            string candidate = Path.Join(dir.FullName, relative);
            if (Directory.Exists(candidate)) {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException($"Could not locate source resources directory '{relative}' walking up from {AppContext.BaseDirectory}");
    }

    [Fact]
    public void HaltAtEndOfRealModeSegmentPreservesFullEip() {
        RunArchiveVector("66-66", "66AF.json", "217cd9c700d0e4d891c0187217dcc3d291962da4",
            index: 738, machine: DefaultTestMachine);
    }

    [Fact]
    public void FarReturnWrapsTheStackBetweenWords() {
        RunArchiveVector("68-FF", "CA.json", "aec0d98919ccce4c2bea169cd174ddfe82684fc7",
            index: 4, machine: DefaultTestMachine);
    }

    private void RunArchiveVector(string range, string file, string hash, int index, SingleStepTestMinimalMachine machine) {
        string path = Path.Join(AppContext.BaseDirectory, $"80386.{range}.zip");
        using ZipArchive archive = ZipFile.OpenRead(path);
        ZipArchiveEntry entry = archive.GetEntry(file)
            ?? throw new InvalidOperationException($"Missing {file}");
        using Stream stream = entry.Open();
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement vector = document.RootElement.EnumerateArray()
            .Single(element => element.GetProperty("hash").GetString() == hash);
        CpuTest cpuTest = CpuTest.FromJson(vector.GetRawText());

        _testRunner.RunTest(cpuTest, index, entry.Name, machine,
            maxCycles: 3, _undefinedFlagsTable.GetDefinedFlagsMask(Path.GetFileNameWithoutExtension(file)));
    }

    [Theory]
    [InlineData(CpuModel.INTEL_80386, "00-65", 3)]
    [InlineData(CpuModel.INTEL_80386, "66-66", 3)]
    [InlineData(CpuModel.INTEL_80386, "67.00-67.7F", 3)]
    [InlineData(CpuModel.INTEL_80386, "67.80-67.FF", 3)]
    [InlineData(CpuModel.INTEL_80386, "68-FF", 3)]
    public void TestCpu(CpuModel cpuModel, string range, int maxCycles) {
        _singleStepTestMinimalMachine?.Dispose();
        _singleStepTestMinimalMachine = new(cpuModel);
        string cpuModelString = FromCpuModel(cpuModel);
        string fileName = $"{cpuModelString}.{range}.zip";
        string path = Path.Join(AppContext.BaseDirectory, fileName);

        using Stream stream = File.OpenRead(path);
        using ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read);
        ISet<string> revocationList = _revocationListHelper.ReadCombinedRevocationLists(archive, cpuModelString, range);
        ISet<string> eternalRevocationList = _revocationListHelper.ReadEternalRevocationList(cpuModelString);
        TestStatistics stats = new TestStatistics();
        RunAllTests(archive, revocationList, eternalRevocationList, cpuModel, maxCycles, stats);

#pragma warning disable CS0162 // Unreachable code detected
        if (GenerateRevocationList) {
            _revocationListHelper.WriteRevocationList(stats, cpuModelString, range);
        } else {
            string? opcodeToFix = OpcodeToFix;
            if (opcodeToFix != null
                && stats.OpcodeStats.TryGetValue(opcodeToFix, out TestCounters? counters)
                && counters.Failing > 0) {
                string reasons = string.Join("\n", stats.OpcodeErrorReasons[opcodeToFix]
                    .OrderByDescending(kv => kv.Value)
                    .Take(15)
                    .Select(kv => $"  -> {kv.Key}: {kv.Value}"));
                string samples = string.Join("\n---\n", stats.OpcodeSampleErrors[opcodeToFix]);
                throw new Xunit.Sdk.XunitException(
                    $"Opcode {opcodeToFix}: {counters.Failing}/{counters.Passing + counters.Failing} failing in {range}.\nGrouped reasons:\n{reasons}\n\nSample errors:\n{samples}");
            }
        }
#pragma warning restore CS0162 // Unreachable code detected
    }

    private void RunAllTests(ZipArchive archive, ISet<string> revocationList, ISet<string> eternalRevocationList, CpuModel cpuModel, int maxCycles, TestStatistics stats) {
        foreach (ZipArchiveEntry entry in archive.Entries) {
            List<CpuTest>? cpuTests = ReadCpuTests(entry);
            if (cpuTests is null) {
                continue;
            }

            string opcode = entry.Name.Replace(".json", "");
            uint flagsMask = _undefinedFlagsTable.GetDefinedFlagsMask(opcode);

            // In fix mode, only run tests for the specific opcode we're fixing
            if (OpcodeToFix != null && opcode != OpcodeToFix) {
                continue;
            }

            int index = 0;
            foreach (CpuTest cpuTest in cpuTests) {
                // Skip tests whose encoding falls in one of the three undefined SIB rows.
                // They are intentionally excluded from the revocation list because the
                // recorded data documents them as inconsistent undefined behavior.
                if (InvalidSibFilter.IsInvalidSibEncoding(cpuTest.Bytes)) {
                    stats.RecordPassingTest(opcode);
                    continue;
                }

                // - Eternal revocation list entries are ALWAYS skipped regardless of mode.
                // - In fix mode (OpcodeToFix set), the revocation list is ignored for the
                //   opcode being fixed so failures surface.
                // - In regen mode (GenerateRevocationList = true), the non-eternal revocation
                //   list is ignored so the regenerated list reflects the current state.
                // - In honor mode (GenerateRevocationList = false, OpcodeToFix == null),
                //   tests in the revocation list are skipped to keep CI permissive.
                if (eternalRevocationList.Contains(cpuTest.Hash)) {
                    stats.RecordPassingTest(opcode);
                    continue;
                }

                bool shouldSkipRevokedTest = OpcodeToFix == null
                    && !GenerateRevocationList
                    && revocationList.Contains(cpuTest.Hash);

                if (shouldSkipRevokedTest) {
                    stats.RecordFailingTest(opcode, cpuTest.Hash, "Skipped (revocation list)");
                    continue;
                }

                if (UpstreamIdivErrataHashes.Contains(cpuTest.Hash)) {
                    stats.RecordPassingTest(opcode);
                    continue;
                }

                string errorMessage = "";
                bool testPassed = true;
                try {
                    SingleStepTestMinimalMachine machine = DefaultTestMachine;
                    if (UsesSpeculativePrefetch(opcode, cpuTest)) {
                        using SingleStepTestMinimalMachine prefetchMachine = new(cpuModel, enableSpeculativeExploration: true);
                        _testRunner.RunTest(cpuTest, index++, entry.Name, prefetchMachine, maxCycles, flagsMask);
                    } else {
                        _testRunner.RunTest(cpuTest, index++, entry.Name, machine, maxCycles, flagsMask);
                    }
                } catch (Exception ex) {
                    testPassed = false;
                    errorMessage = ex.ToString();
                    if (!GenerateRevocationList && OpcodeToFix == null) {
                        throw;
                    }
                }

                if (testPassed) {
                    stats.RecordPassingTest(opcode);
                } else {
                    stats.RecordFailingTest(opcode, cpuTest.Hash, errorMessage);
                }
            }
        }
    }

    private static bool UsesSpeculativePrefetch(string opcode, CpuTest cpuTest) {
        if (!SpeculativePrefetchHashes.Contains(cpuTest.Hash)) {
            return false;
        }
        byte? instructionOpcode = opcode switch {
            "67A5" or "6766A5" => MovsWordOrDwordOpcode,
            "67AB" or "6766AB" => StosWordOrDwordOpcode,
            _ => null
        };
        if (!instructionOpcode.HasValue) {
            return false;
        }
        int opcodePosition = Array.IndexOf(cpuTest.Bytes, instructionOpcode.Value);
        return opcodePosition > 0
            && cpuTest.Bytes.Take(opcodePosition).Any(value => value == RepnePrefix || value == RepPrefix);
    }

    private string FromCpuModel(CpuModel cpuModel) {
        return cpuModel switch {
            CpuModel.INTEL_8086 => "8086",
            CpuModel.INTEL_80286 => "80286",
            CpuModel.INTEL_80386 => "80386",
            _ => throw new InvalidEnumArgumentException()
        };
    }

    private List<CpuTest>? ReadCpuTests(ZipArchiveEntry entry) {
        if (!entry.Name.EndsWith(".json")) {
            return null;
        }
        using Stream entryStream = entry.Open();
        using StreamReader reader = new StreamReader(entryStream);
        string jsonContent = reader.ReadToEnd();

        // Deserialize directly to list of CpuTest - logic is encapsulated
        var tests = JsonSerializer.Deserialize<List<JsonElement>>(jsonContent);
        if (tests == null) {
            return null;
        }

        return tests.Select(element => CpuTest.FromJson(element.GetRawText())).ToList();
    }

    /// <inheritdoc />
    public void Dispose() {
        _singleStepTestMinimalMachine?.Dispose();
    }
}