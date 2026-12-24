namespace Spice86.Core.Emulator.Plugin;

using Microsoft.Extensions.Logging;

using Spice86.Core.Emulator.VM;

/// <summary>
/// Code from outside Spice86 that works on the machine, for example a fix for one game. The
/// <c>--Plugin</c> option loads it. It needs a public class with a public constructor without parameters.
/// Spice86 can create more instances than it attaches, so do the work in <see cref="Attach"/>.
/// </summary>
/// <remarks>
/// Unlike an <see cref="Function.IOverrideSupplier"/>, a plugin replaces no function, so the control flow
/// graph and the C# code generated from it are still dumped. They describe the program as the plugin left it.
/// </remarks>
public interface IMachinePlugin {
    /// <summary>
    /// Called at most once per instance, before the first program is loaded. Subscribe to <see cref="Machine.LoadedImages"/> here to
    /// change a program after it is loaded and before its first instruction runs.
    /// </summary>
    /// <param name="machine">The emulated machine.</param>
    /// <param name="logger">The logger.</param>
    void Attach(Machine machine, ILogger logger);
}
