namespace Spice86.ViewModels.Services;

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;

using Spice86.Core.Emulator.VM;

public interface IExceptionHandler {
    void Handle(Exception e);
}

/// <summary>
///     Handles exceptions when the application is running in headless mode.
/// </summary>
/// <remarks>
///     If the application lifetime exists, it will attempt a graceful shutdown.
///     Otherwise, it terminates the application with an exit code.
/// </remarks>
public class HeadlessModeExceptionHandler(IUIDispatcher uiDispatcher) : IExceptionHandler {
    // Unix keeps only the low 8 bits of an exit code, and those of an exception's HRESULT can be 0.
    private const int FailureExitCode = 1;

    public void Handle(Exception e) {
        if (Application.Current?.ApplicationLifetime is IControlledApplicationLifetime lifetime) {
            uiDispatcher.Post(() => lifetime.Shutdown(FailureExitCode));
        } else {
            Environment.Exit(FailureExitCode);
        }
    }
}

public class MainWindowExceptionHandler(IPauseHandler pauseHandler) : IExceptionHandler {
    public void Handle(Exception e) {
        pauseHandler.RequestPause("Inspect emulator error");
    }
}