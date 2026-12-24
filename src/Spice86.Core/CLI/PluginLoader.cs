namespace Spice86.Core.CLI;

using Spice86.Core.Emulator.Plugin;
using Spice86.Shared.Emulator.Errors;

using System.Linq;
using System.Reflection;

/// <summary>Creates the plugins that the <c>--Plugin</c> option names.</summary>
internal static class PluginLoader {
    /// <summary>Creates every public <see cref="IMachinePlugin"/> class of each assembly, in the order of the
    /// paths and then of the class names.</summary>
    /// <exception cref="UnrecoverableException">An assembly cannot be loaded or has no usable plugin.</exception>
    public static IReadOnlyList<IMachinePlugin> Load(IReadOnlyList<string> paths) =>
        paths.SelectMany(LoadAssembly).ToArray();

    private static IMachinePlugin[] LoadAssembly(string path) {
        try {
            IMachinePlugin[] plugins = Assembly.LoadFrom(Path.GetFullPath(path)).GetExportedTypes()
                .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IMachinePlugin).IsAssignableFrom(type))
                .OrderBy(type => type.FullName, StringComparer.Ordinal)
                .Select(type => (IMachinePlugin)Activator.CreateInstance(type)!)
                .ToArray();
            if (plugins.Length == 0) {
                throw new UnrecoverableException($"Plugin {path} has no public class that implements {typeof(IMachinePlugin).FullName}");
            }
            return plugins;
        } catch (Exception exception) when (exception is IOException or BadImageFormatException or TypeLoadException
            or MemberAccessException or TargetInvocationException or ArgumentException or NotSupportedException) {
            throw new UnrecoverableException($"Could not load plugin {path}: {exception.Message}", exception);
        }
    }
}
