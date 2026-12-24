namespace Spice86.Core.Emulator.StateSerialization;

using Microsoft.Extensions.Logging;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.Plugin;
using Spice86.Shared.Utils;

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Computes context information for saving or loading emulator state.
/// </summary>
public class EmulatorStateSerializationFolderFactory(ILogger loggerService) {
    /// <summary>
    /// Creates an instance of <see cref="EmulatorStateSerializationFolder"/>.
    /// The folder is created on the disk either from configuration, from env var or from current path.
    /// </summary>
    /// <param name="configuration">Emulation configuration containing the executable path, optional explicit data directory, and emulation options.</param>
    /// <exception cref="ArgumentNullException">Thrown when configuration is null.</exception>
    /// <exception cref="ArgumentException">Thrown when <see cref="Configuration.Exe"/> is null or whitespace.</exception>
    /// <exception cref="FileNotFoundException">Thrown when the executable file doesn't exist.</exception>
    public EmulatorStateSerializationFolder ComputeFolder(Configuration configuration) {
        ArgumentNullException.ThrowIfNull(configuration);
        string exePath = configuration.Exe;
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);

        if (!File.Exists(exePath)) {
            throw new FileNotFoundException($"Executable file not found: {exePath}", exePath);
        }

        string dumpIdentityHash = ComputeDumpIdentityHash(configuration);
        string baseDirectory = DetermineBaseDirectory(configuration.RecordedDataDirectory);
        // Always append dump identity hash as subdirectory to isolate dumps per executable and emulation options
        string dataDirectory = Path.GetFullPath(Path.Join(baseDirectory, dumpIdentityHash));
        CreateIfNotExist(dataDirectory);
        if (loggerService.IsEnabled(LogLevel.Information)) {
            loggerService.LogInformation("Data folder for dump identity hash {DumpIdentityHash} is here {DumpDirectory}",
                dumpIdentityHash, dataDirectory);
        }

        return new(dataDirectory);
    }

    private static void CreateIfNotExist(string directoryPath) {
        if (!Directory.Exists(directoryPath)) {
            Directory.CreateDirectory(directoryPath);
        }
    }

    private static string ComputeDumpIdentityHash(Configuration configuration) {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(File.ReadAllBytes(configuration.Exe));
        hash.AppendData(Encoding.UTF8.GetBytes(BuildOptionText(configuration)));
        return ConvertUtils.ByteArrayToHexString(hash.GetHashAndReset());
    }

    private static string BuildOptionText(Configuration configuration) {
        StringBuilder builder = new();
        builder.Append(CultureInfo.InvariantCulture, $"CpuModel={configuration.CpuModel}\n");
        builder.Append(CultureInfo.InvariantCulture, $"A20Gate={configuration.A20Gate}\n");
        builder.Append(CultureInfo.InvariantCulture, $"ExeArgs={configuration.ExeArgs}\n");
        builder.Append(CultureInfo.InvariantCulture, $"InitializeDOS={configuration.InitializeDOS}\n");
        builder.Append(CultureInfo.InvariantCulture, $"ProgramEntryPointSegment={configuration.ProgramEntryPointSegment}\n");
        builder.Append(CultureInfo.InvariantCulture, $"ProvidedAsmHandlersSegment={configuration.ProvidedAsmHandlersSegment}\n");
        builder.Append(CultureInfo.InvariantCulture, $"Ems={configuration.Ems}\n");
        builder.Append(CultureInfo.InvariantCulture, $"Umb={configuration.Umb}\n");
        builder.Append(CultureInfo.InvariantCulture, $"Xms={configuration.Xms}\n");
        builder.Append(CultureInfo.InvariantCulture, $"Mouse={configuration.Mouse}\n");
        builder.Append(CultureInfo.InvariantCulture, $"SbType={configuration.SbType}\n");
        builder.Append(CultureInfo.InvariantCulture, $"SbBase={configuration.SbBase}\n");
        builder.Append(CultureInfo.InvariantCulture, $"SbIrq={configuration.SbIrq}\n");
        builder.Append(CultureInfo.InvariantCulture, $"SbDma={configuration.SbDma}\n");
        builder.Append(CultureInfo.InvariantCulture, $"SbHdma={configuration.SbHdma}\n");
        builder.Append(CultureInfo.InvariantCulture, $"OplMode={configuration.OplMode}\n");
        foreach (IMachinePlugin plugin in configuration.Plugins) {
            // The module version identifies the build, so a rebuilt plugin gets its own folder.
            builder.Append(CultureInfo.InvariantCulture, $"Plugin={plugin.GetType().FullName} {plugin.GetType().Module.ModuleVersionId}\n");
        }
        return builder.ToString();
    }

    private string DetermineBaseDirectory(string? explicitDirectory) {
        // Priority 1: Explicit directory from command line
        if (!string.IsNullOrWhiteSpace(explicitDirectory)) {
            return explicitDirectory;
        }

        // Priority 2: SPICE86_DUMPS_FOLDER environment variable (if directory exists)
        string? envFolder = Environment.GetEnvironmentVariable("SPICE86_DUMPS_FOLDER");
        if (!string.IsNullOrWhiteSpace(envFolder) && Directory.Exists(envFolder)) {
            return envFolder;
        }

        // Priority 3: Current directory
        return ".";
    }
}