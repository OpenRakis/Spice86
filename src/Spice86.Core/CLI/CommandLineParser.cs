namespace Spice86.Core.CLI;

using Spectre.Console;
using Spectre.Console.Cli;

using Spice86.Core.Emulator.Function;
using Spice86.Shared.Emulator.Errors;
using Spice86.Shared.Utils;

using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

/// <summary>
/// Parses the command line options to create a <see cref="Configuration"/>.
/// </summary>
public class CommandLineParser {
    private const string ExeArgsShortName = "-a";
    private const string ExeArgsLongName = "--ExeArgs";

    // Options that must be followed by a value, mapped to the value name shown in error messages.
    private static readonly Dictionary<string, string> OptionsRequiringValue = BuildOptionsRequiringValue();

    private static Dictionary<string, string> BuildOptionsRequiringValue() {
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        foreach (PropertyInfo property in typeof(Configuration).GetProperties()) {
            CommandOptionAttribute? attribute = property.GetCustomAttribute<CommandOptionAttribute>();
            if (attribute?.ValueName is null || attribute.ValueIsOptional) {
                continue;
            }
            foreach (string longName in attribute.LongNames) {
                options["--" + longName] = attribute.ValueName;
            }
            foreach (string shortName in attribute.ShortNames) {
                options["-" + shortName] = attribute.ValueName;
            }
        }
        return options;
    }

    /// <summary>
    /// Default emulated clock start date and time used by <c>--ReproducibleRun</c> when <c>--ClockStartTime</c> is omitted.
    /// </summary>
    public static readonly DateTimeOffset ReproducibleRunClockStartTime = new(1993, 6, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Parses the command line into a <see cref="Configuration"/> object.
    /// </summary>
    /// <param name="args">The application command line arguments</param>
    /// <returns>A <see cref="Configuration"/> object representing the command line arguments, or null when an
    /// option is unknown, a value is invalid or the executable is missing. Spectre.Console.Cli prints the error.</returns>
    public Configuration? ParseCommandLine(string[] args) {
        string[] reducedArgs = ProcessArgs(args, out string exeArgs);

        // Work around spectreconsole/spectre.console.cli#82: an option missing its value is
        // bound to __default_command under strict parsing instead of producing an error.
        if (ReportMissingOptionValue(reducedArgs)) {
            return null;
        }

        SpectreConfigurationCommand.LastParsedConfiguration = null;
        CommandApp<SpectreConfigurationCommand> commandApp = new();
        commandApp.Configure(config => {
            config.UseStrictParsing();
            config.ConfigureConsole(AnsiConsole.Console);
        });

        int exitCode = commandApp.Run(reducedArgs);
        Configuration? initialConfig = SpectreConfigurationCommand.LastParsedConfiguration;
        if ((exitCode != 0) || (initialConfig is null) || string.IsNullOrWhiteSpace(initialConfig.Exe)) {
            return null;
        }

        initialConfig.Exe = ParseExePath(initialConfig.Exe);
        initialConfig.CDrive ??= Path.GetDirectoryName(initialConfig.Exe);
        initialConfig.ExpectedChecksumValue = string.IsNullOrWhiteSpace(initialConfig.ExpectedChecksum) ? Array.Empty<byte>() : ConvertUtils.HexToByteArray(initialConfig.ExpectedChecksum);
        initialConfig.OverrideSupplier = ParseFunctionInformationSupplierClassName(initialConfig.OverrideSupplierClassName);
        initialConfig.Plugins = PluginLoader.Load(initialConfig.PluginPaths ?? []);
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

    private static bool ReportMissingOptionValue(string[] args) {
        for (int i = 0; i < args.Length && args[i] != "--"; i++) {
            if (!OptionsRequiringValue.TryGetValue(args[i], out string? valueName)) {
                continue;
            }
            if (i + 1 >= args.Length || IsOptionToken(args[i + 1])) {
                AnsiConsole.MarkupLineInterpolated($"[red]Error:[/] Option '{args[i]}' requires a value <{valueName}>.");
                return true;
            }
            i++;
        }
        return false;
    }

    private static bool IsOptionToken(string arg) {
        // Spectre treats a dash followed by a digit as a value, even for strings like -2026-dumps.
        return arg.StartsWith('-') && (arg.Length == 1 || !char.IsDigit(arg[1]));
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