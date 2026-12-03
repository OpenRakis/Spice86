namespace Spice86.Core.CLI;

using Spice86.Audio.Filters;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.Input.Mouse;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.Devices.Sound.Blaster;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;
using Spice86.Shared.Emulator.Errors;
using Spice86.Shared.Utils;

using System;
using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

/// <summary>
/// Parses the command line options to create a <see cref="Configuration"/>.
/// </summary>
public class CommandLineParser {
    private const string ExeArgsShortName = "-a";
    private const string ExeArgsLongName = "--ExeArgs";

    private readonly TextWriter _errorOutput;
    private readonly InvocationConfiguration _invocationConfiguration;
    private readonly RootCommand _rootCommand;
    private readonly ParserConfiguration _parserConfiguration = new() {
        ResponseFileTokenReplacer = null,
        EnablePosixBundling = false
    };

    private readonly Option<int?> _cycles = new("--Cycles") { CustomParser = ParseOptionValue<int?> };
    private readonly Option<CpuModel> _cpuModel = new("--CpuModel") { CustomParser = ParseOptionValue<CpuModel>, DefaultValueFactory = _ => CpuModel.INTEL_80286 };
    private readonly Option<bool> _a20Gate = new("--A20Gate");
    private readonly Option<string?> _generatedCode = new("--GeneratedCode") { CustomParser = ParseOptionValue<string?> };
    private readonly Option<bool> _debug = new("--Debug");
    private readonly Option<string?> _cDrive = new("--CDrive", "-c") { CustomParser = ParseOptionValue<string?> };
    private readonly Option<string> _exe = new("--Exe", "-e") { CustomParser = ParseOptionValue<string>, Required = true };
    private readonly Option<string?> _exeArgs = new(ExeArgsLongName, ExeArgsShortName) { CustomParser = ParseOptionValue<string?> };
    private readonly Option<string?> _expectedChecksum = new("--ExpectedChecksum", "-x") { CustomParser = ParseOptionValue<string?> };
    private readonly Option<string?> _overrideSupplierClassName = new("--OverrideSupplierClassName", "-o") { CustomParser = ParseOptionValue<string?> };
    private readonly Option<bool?> _useCodeOverride = new("--UseCodeOverride", "-u");
    private readonly Option<HeadlessType?> _headlessMode = new("--HeadlessMode", "-h") { CustomParser = ParseOptionValue<HeadlessType?> };
    private readonly Option<bool> _failOnUnhandledPort = new("--FailOnUnhandledPort", "-f");
    private readonly Option<int> _gdbPort = new("--GdbPort", "-g") { CustomParser = ParseOptionValue<int>, DefaultValueFactory = _ => 10000 };
    private readonly Option<int> _httpApiPort = new("--HttpApiPort", "--http-api-port") { CustomParser = ParseOptionValue<int>, DefaultValueFactory = _ => 20000 };
    private readonly Option<string?> _recordedDataDirectory = new("--RecordedDataDirectory", "-r") { CustomParser = ParseOptionValue<string?> };
    private readonly Option<bool> _reloadCfgGraph = new("--ReloadCfgGraph") { DefaultValueFactory = _ => true };
    private readonly Option<bool?> _initializeDos = new("--InitializeDOS", "-v");
    private readonly Option<long?> _instructionTimeScale = new("--InstructionTimeScale", "-i") { CustomParser = ParseOptionValue<long?> };
    private readonly Option<int?> _clockJitterSeed = new("--ClockJitterSeed") { CustomParser = ParseOptionValue<int?> };
    private readonly Option<long?> _reproducibleRun = new("--ReproducibleRun") { CustomParser = ParseOptionValue<long?> };
    private readonly Option<string?> _replayInput = new("--ReplayInput") { CustomParser = ParseOptionValue<string?> };
    private readonly Option<ReplayInputKey> _replayInputBy = new("--ReplayInputBy") { CustomParser = ParseOptionValue<ReplayInputKey>, DefaultValueFactory = _ => ReplayInputKey.Cycle };
    private readonly Option<DateTimeOffset?> _clockStartTime = new("--ClockStartTime") { CustomParser = ParseOptionValue<DateTimeOffset?> };
    private readonly Option<double> _timeMultiplier = new("--TimeMultiplier", "-t") { CustomParser = ParseOptionValue<double>, DefaultValueFactory = _ => 1D };
    private readonly Option<ushort> _programEntryPointSegment = new("--ProgramEntryPointSegment", "-p") {
        CustomParser = result => ParseOptionValue(result, tokens => ParseHexDecBinUInt16(tokens[0].Value)),
        DefaultValueFactory = _ => 0x170
    };
    private readonly Option<ushort> _providedAsmHandlersSegment = new("--ProvidedAsmHandlersSegment") { CustomParser = ParseOptionValue<ushort>, DefaultValueFactory = _ => 0xF000 };
    private readonly Option<bool> _silencedLogs = new("--SilencedLogs", "-s");
    private readonly Option<bool> _verboseLogs = new("--VerboseLogs", "-l");
    private readonly Option<bool> _warningLogs = new("--WarningLogs", "-w");
    private readonly Option<string?> _mt32RomsPath = new("--Mt32RomsPath", "-m") { CustomParser = ParseOptionValue<string?> };
    private readonly Option<bool?> _ems = new("--Ems");
    private readonly Option<bool> _umb = new("--Umb") { DefaultValueFactory = _ => true };
    private readonly Option<MouseType> _mouse = new("--Mouse") { CustomParser = ParseOptionValue<MouseType>, DefaultValueFactory = _ => MouseType.Ps2 };
    private readonly Option<string?> _structureFile = new("--StructureFile") { CustomParser = ParseOptionValue<string?> };
    private readonly Option<AudioEngine> _audioEngine = new("--AudioEngine") { CustomParser = ParseOptionValue<AudioEngine>, DefaultValueFactory = _ => AudioEngine.CrossPlatform };
    private readonly Option<OplMode> _oplMode = new("--OplMode") { CustomParser = ParseOptionValue<OplMode>, DefaultValueFactory = _ => OplMode.Opl3 };
    private readonly Option<SbType> _sbType = new("--SbType") { CustomParser = ParseOptionValue<SbType>, DefaultValueFactory = _ => SbType.SBPro2 };
    private readonly Option<ushort> _sbBase = new("--SbBase") { CustomParser = ParseOptionValue<ushort>, DefaultValueFactory = _ => 0x220 };
    private readonly Option<byte> _sbIrq = new("--SbIrq") { CustomParser = ParseOptionValue<byte>, DefaultValueFactory = _ => (byte)7 };
    private readonly Option<byte> _sbDma = new("--SbDma") { CustomParser = ParseOptionValue<byte>, DefaultValueFactory = _ => (byte)1 };
    private readonly Option<byte> _sbHdma = new("--SbHdma") { CustomParser = ParseOptionValue<byte>, DefaultValueFactory = _ => (byte)5 };
    private readonly Option<bool?> _sbMixer = new("--SbMixer") { DefaultValueFactory = _ => true };
    private readonly Option<bool?> _xms = new("--Xms");
    private readonly Option<bool> _failOnInvalidOpcode = new("--FailOnInvalidOpcode") { DefaultValueFactory = _ => true };
    private readonly Option<bool> _cpuHeavyLog = new("--CpuHeavyLog");
    private readonly Option<string?> _cpuHeavyLogDumpFile = new("--CpuHeavyLogDumpFile") { CustomParser = ParseOptionValue<string?> };
    private readonly Option<string[]?> _cpuHeavyLogExpressions = new("--CpuHeavyLogExpressions") { CustomParser = ParseOptionValue<string[]?>, AllowMultipleArgumentsPerToken = true };
    private readonly Option<AsmRenderingStyle> _asmRenderingStyle = new("--AsmRenderingStyle") { CustomParser = ParseOptionValue<AsmRenderingStyle>, DefaultValueFactory = _ => AsmRenderingStyle.Spice86 };
    private readonly Option<long> _stopAfterCycles = new("--StopAfterCycles") { CustomParser = ParseOptionValue<long> };
    private readonly Option<int> _mcpHttpPort = new("--McpHttpPort") { CustomParser = ParseOptionValue<int>, DefaultValueFactory = _ => 8081 };
    private readonly Option<RenderingMode?> _renderingMode = new("--RenderingMode") { CustomParser = ParseOptionValue<RenderingMode?> };
    private readonly Option<JitMode> _jitMode = new("--JitMode") { CustomParser = ParseOptionValue<JitMode>, DefaultValueFactory = _ => JitMode.InterpretedThenCompiled };
    private readonly Option<bool> _allowIvtAddress0 = new("--AllowIvtAddress0");
    private readonly Option<bool> _hltStopsEmulation = new("--HltStopsEmulation");
    private readonly Option<bool> _jitGeneratorIr = new("--JitGeneratorIr");
    private readonly Option<bool> _enableSpeculativeCfgExploration = new("--EnableSpeculativeCfgExploration") { DefaultValueFactory = _ => true };

    /// <summary>
    /// Default emulated clock start date and time used by <c>--ReproducibleRun</c> when <c>--ClockStartTime</c> is omitted.
    /// </summary>
    public static readonly DateTimeOffset ReproducibleRunClockStartTime = new(1993, 6, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Creates a parser writing help to <paramref name="output"/> and parse errors to <paramref name="errorOutput"/>.
    /// </summary>
    /// <param name="output">Where help and version output are written.</param>
    /// <param name="errorOutput">Where parse errors are written.</param>
    public CommandLineParser(TextWriter output, TextWriter errorOutput) {
        _errorOutput = errorOutput;
        _invocationConfiguration = new InvocationConfiguration { Output = output, Error = errorOutput };
        _generatedCode.Validators.Add(ValidateGeneratedCode);
        _rootCommand = new RootCommand("Spice86 DOS emulator") {
            TreatUnmatchedTokensAsErrors = true,
            Options = {
                _cycles, _cpuModel, _a20Gate, _generatedCode, _debug, _cDrive, _exe, _exeArgs,
                _expectedChecksum, _overrideSupplierClassName, _useCodeOverride, _headlessMode,
                _failOnUnhandledPort, _gdbPort, _httpApiPort, _recordedDataDirectory, _reloadCfgGraph,
                _initializeDos, _instructionTimeScale, _clockJitterSeed, _reproducibleRun, _replayInput,
                _replayInputBy, _clockStartTime, _timeMultiplier, _programEntryPointSegment,
                _providedAsmHandlersSegment, _silencedLogs, _verboseLogs, _warningLogs, _mt32RomsPath,
                _ems, _umb, _mouse, _structureFile, _audioEngine, _oplMode, _sbType, _sbBase, _sbIrq,
                _sbDma, _sbHdma, _sbMixer, _xms, _failOnInvalidOpcode, _cpuHeavyLog, _cpuHeavyLogDumpFile,
                _cpuHeavyLogExpressions, _asmRenderingStyle, _stopAfterCycles, _mcpHttpPort,
                _renderingMode, _jitMode, _allowIvtAddress0, _hltStopsEmulation, _jitGeneratorIr,
                _enableSpeculativeCfgExploration
            }
        };
        // The default help option takes -h, which is the alias of --HeadlessMode.
        _rootCommand.Options.Remove(_rootCommand.Options.OfType<HelpOption>().First());
        _rootCommand.Options.Add(new HelpOption("--help", "-?"));
    }

    // System.CommandLine feeds the token after an option to that option even when the token is the
    // name of a known option: --Cycles --Debug would parse "--Debug" as the value of --Cycles. Every
    // value-taking option reports a missing argument for such a token instead.
    private static T ParseOptionValue<T>(ArgumentResult result) {
        return ParseOptionValue(result, ConvertToken<T>);
    }

    private static T ParseOptionValue<T>(ArgumentResult result, Func<IReadOnlyList<Token>, T> convert) {
        string optionName = (result.Parent as OptionResult)?.IdentifierToken?.Value ?? "?";
        string token = result.Tokens.Count > 0 ? result.Tokens[0].Value : string.Empty;
        if (result.Tokens.Count == 0 || result.Tokens.Any(t => IsOptionName(result, t.Value))) {
            result.AddError($"Required argument missing for option: '{optionName}'.");
            return default!;
        }
        try {
            return convert(result.Tokens);
        } catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentException) {
            result.AddError($"Cannot parse argument '{token}' for option '{optionName}' as expected type '{typeof(T)}'.");
            return default!;
        }
    }

    private static bool IsOptionName(ArgumentResult result, string token) {
        return (result.Parent as OptionResult)?.Parent is CommandResult commandResult &&
               commandResult.Command.Options.Any(option => option.Name == token || option.Aliases.Contains(token));
    }

    private static T ConvertToken<T>(IReadOnlyList<Token> tokens) {
        Type type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        string token = tokens[0].Value;
        if (type == typeof(string[])) {
            return (T)(object)tokens.Select(t => t.Value).ToArray();
        }
        if (type == typeof(string)) {
            return (T)(object)token;
        }
        if (type.IsEnum) {
            return (T)Enum.Parse(type, token, ignoreCase: true);
        }
        if (type == typeof(DateTimeOffset)) {
            return (T)(object)DateTimeOffset.Parse(token, CultureInfo.InvariantCulture);
        }
        return (T)Convert.ChangeType(token, type, CultureInfo.InvariantCulture);
    }

    private void ValidateGeneratedCode(OptionResult result) {
        if (result.Implicit) {
            return;
        }
        try {
            GeneratedCodeSelection.Resolve(result.GetValueOrDefault<string?>());
        } catch (FormatException exception) {
            result.AddError(exception.Message);
        }
    }

    /// <summary>
    /// Parses the command line into a <see cref="Configuration"/> object.
    /// </summary>
    /// <param name="args">The application command line arguments</param>
    /// <returns>A <see cref="Configuration"/> object representing the command line arguments, or null when an
    /// option is unknown, a value is invalid or the executable is missing. Errors are written to the
    /// error writer and help and version output to the output writer given to the constructor.</returns>
    public Configuration? ParseCommandLine(string[] args) {
        string[] reducedArgs = ProcessArgs(args, out string exeArgs);

        ParseResult result = _rootCommand.Parse(reducedArgs, _parserConfiguration);
        if (result.Action is not null and not ParseErrorAction) {
            // Help, version or another terminating built-in action.
            result.Invoke(_invocationConfiguration);
            return null;
        }
        if (result.Errors.Count > 0) {
            foreach (ParseError error in result.Errors) {
                _errorOutput.WriteLine($"Error: {error.Message}");
            }
            return null;
        }

        Configuration initialConfig = new() {
            Cycles = result.GetValue(_cycles),
            CpuModel = result.GetValue(_cpuModel),
            A20Gate = result.GetValue(_a20Gate),
            GeneratedCode = result.GetValue(_generatedCode),
            Debug = result.GetValue(_debug),
            CDrive = result.GetValue(_cDrive),
            Exe = result.GetValue(_exe) ?? string.Empty,
            ExpectedChecksum = result.GetValue(_expectedChecksum),
            OverrideSupplierClassName = result.GetValue(_overrideSupplierClassName),
            UseCodeOverride = result.GetValue(_useCodeOverride),
            HeadlessMode = result.GetValue(_headlessMode),
            FailOnUnhandledPort = result.GetValue(_failOnUnhandledPort),
            GdbPort = result.GetValue(_gdbPort),
            HttpApiPort = result.GetValue(_httpApiPort),
            RecordedDataDirectory = result.GetValue(_recordedDataDirectory),
            ReloadCfgGraph = result.GetValue(_reloadCfgGraph),
            InitializeDOS = result.GetValue(_initializeDos),
            InstructionTimeScale = result.GetValue(_instructionTimeScale),
            ClockJitterSeed = result.GetValue(_clockJitterSeed),
            ReproducibleRun = result.GetValue(_reproducibleRun),
            ReplayInput = result.GetValue(_replayInput),
            ReplayInputBy = result.GetValue(_replayInputBy),
            ClockStartTime = result.GetValue(_clockStartTime),
            TimeMultiplier = result.GetValue(_timeMultiplier),
            ProgramEntryPointSegment = result.GetValue(_programEntryPointSegment),
            ProvidedAsmHandlersSegment = result.GetValue(_providedAsmHandlersSegment),
            SilencedLogs = result.GetValue(_silencedLogs),
            VerboseLogs = result.GetValue(_verboseLogs),
            WarningLogs = result.GetValue(_warningLogs),
            Mt32RomsPath = result.GetValue(_mt32RomsPath),
            Ems = result.GetValue(_ems),
            Umb = result.GetValue(_umb),
            Mouse = result.GetValue(_mouse),
            StructureFile = result.GetValue(_structureFile),
            AudioEngine = result.GetValue(_audioEngine),
            OplMode = result.GetValue(_oplMode),
            SbType = result.GetValue(_sbType),
            SbBase = result.GetValue(_sbBase),
            SbIrq = result.GetValue(_sbIrq),
            SbDma = result.GetValue(_sbDma),
            SbHdma = result.GetValue(_sbHdma),
            SbMixer = result.GetValue(_sbMixer),
            Xms = result.GetValue(_xms),
            FailOnInvalidOpcode = result.GetValue(_failOnInvalidOpcode),
            CpuHeavyLog = result.GetValue(_cpuHeavyLog),
            CpuHeavyLogDumpFile = result.GetValue(_cpuHeavyLogDumpFile),
            CpuHeavyLogExpressions = result.GetValue(_cpuHeavyLogExpressions),
            AsmRenderingStyle = result.GetValue(_asmRenderingStyle),
            StopAfterCycles = result.GetValue(_stopAfterCycles),
            McpHttpPort = result.GetValue(_mcpHttpPort),
            RenderingMode = result.GetValue(_renderingMode),
            JitMode = result.GetValue(_jitMode),
            AllowIvtAddress0 = result.GetValue(_allowIvtAddress0),
            HltStopsEmulation = result.GetValue(_hltStopsEmulation),
            JitGeneratorIr = result.GetValue(_jitGeneratorIr),
            EnableSpeculativeCfgExploration = result.GetValue(_enableSpeculativeCfgExploration)
        };

        if (string.IsNullOrWhiteSpace(initialConfig.Exe)) {
            return null;
        }

        initialConfig.Exe = ParseExePath(initialConfig.Exe);
        initialConfig.CDrive ??= Path.GetDirectoryName(initialConfig.Exe);
        initialConfig.ExpectedChecksumValue = string.IsNullOrWhiteSpace(initialConfig.ExpectedChecksum) ? Array.Empty<byte>() : ConvertUtils.HexToByteArray(initialConfig.ExpectedChecksum);
        initialConfig.OverrideSupplier = ParseFunctionInformationSupplierClassName(initialConfig.OverrideSupplierClassName);
        initialConfig.ExeArgs = exeArgs;
        ExpandReproducibleRun(initialConfig);
        if (initialConfig.Cycles != null) {
            initialConfig.InstructionTimeScale = null;
        }
        if (initialConfig.CpuHeavyLogDumpFile != null) {
            initialConfig.CpuHeavyLog = true;
        }
        return initialConfig;
    }

    private static void ExpandReproducibleRun(Configuration configuration) {
        if (configuration.ReproducibleRun is not { } cyclesPerSecond) {
            return;
        }
        if (configuration.InstructionTimeScale is not null) {
            throw new UnrecoverableException("--ReproducibleRun cannot be combined with --InstructionTimeScale: it sets the instruction time scale.");
        }
        if (configuration.Cycles is not null) {
            throw new UnrecoverableException("--ReproducibleRun cannot be combined with --Cycles: it sets the emulated clock speed.");
        }
        if (configuration.RenderingMode == RenderingMode.Async) {
            throw new UnrecoverableException("--ReproducibleRun cannot be combined with --RenderingMode Async: it needs synchronous rendering.");
        }
        configuration.InstructionTimeScale = cyclesPerSecond;
        configuration.RenderingMode = RenderingMode.Sync;
        configuration.ClockStartTime ??= ReproducibleRunClockStartTime;
    }

    private static string[] ProcessArgs(string[] args, out string exeArgs) {
        List<string> processedArgs = new();
        exeArgs = string.Empty;
        for (int i = 0; i < args.Length; i++) {
            if (IsExeArg(args[i]) && (i + 1 < args.Length)) {
                exeArgs = args[i + 1];
                i++;
            } else {
                processedArgs.Add(args[i]);
            }
        }
        return processedArgs.ToArray();
    }

    private static bool IsExeArg(string arg) {
        return string.Equals(ExeArgsShortName, arg, StringComparison.Ordinal) ||
               string.Equals(ExeArgsLongName, arg, StringComparison.Ordinal);
    }

    private static string ParseExePath(string exePath) {
        string unixPathValue = exePath.Replace('\\', '/');
        return File.Exists(exePath) ? new FileInfo(exePath).FullName : unixPathValue;
    }

    public static IOverrideSupplier? ParseFunctionInformationSupplierClassName(string? supplierClassName) {
        if (supplierClassName == null) {
            return null;
        }

        try {
            Type? supplierClass = Type.GetType(supplierClassName);
            if (!typeof(IOverrideSupplier).IsAssignableFrom(supplierClass)) {
                string error = $"Provided class {supplierClassName} does not implement the {typeof(IOverrideSupplier).FullName} interface ";
                throw new UnrecoverableException(error);
            }

            return (IOverrideSupplier?)Activator.CreateInstance(supplierClass);
        } catch (MethodAccessException exception) {
            throw new UnrecoverableException($"Could not load provided class {supplierClassName}", exception);
        } catch (TargetInvocationException exception) {
            throw new UnrecoverableException($"Could not instantiate provided class {supplierClassName}", exception);
        } catch (NotSupportedException exception) {
            throw new UnrecoverableException($"Could not instantiate provided class {supplierClassName}", exception);
        } catch (ArgumentException exception) {
            throw new UnrecoverableException($"Could not instantiate provided class {supplierClassName}", exception);
        } catch (MemberAccessException exception) {
            throw new UnrecoverableException($"Could not instantiate provided class {supplierClassName}", exception);
        } catch (TypeLoadException exception) {
            throw new UnrecoverableException($"Could not instantiate provided class {supplierClassName}", exception);
        }
    }

    public static long ParseHexDecBinInt64(string input) {
        if (input is null)
            throw new ArgumentNullException(nameof(input));

        // Local regex: validates overall shape, no whitespace allowed
        Regex numberRegex = new Regex(
            @"^(0[xX][0-9a-fA-F]+|0[bB][01]+|[-+]?[0-9]+)$",
            RegexOptions.CultureInvariant);

        if (!numberRegex.IsMatch(input))
            throw new FormatException("Invalid number format.");

        int pos = 0;

        // Optional sign
        if (input[0] == '+' || input[0] == '-') {
            pos = 1;
        }

        ReadOnlySpan<char> s = input.AsSpan(pos);

        // Hexadecimal: 0x...
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) {
            return Convert.ToInt64(s.ToString(), 16);
        }

        // Binary: 0b...
        if (s.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) {
            return Convert.ToInt64(input[2..], 2);
        }

        // Decimal
        return Convert.ToInt64(input, 10);
    }

    public static ushort ParseHexDecBinUInt16(string input) {
        long value = ParseHexDecBinInt64(input);

        if ((value < UInt16.MinValue) || (value > UInt16.MaxValue)) {
            throw new FormatException("value does not fit in UInt16");
        }

        return (ushort)value;
    }

}
