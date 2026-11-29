namespace Spice86.Tests.Dos;

using Spice86.Core.Emulator.CPU;
using NSubstitute;

using Spice86.Core.Emulator.InterruptHandlers.Dos;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.OperatingSystem;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Tests.Utility;
using Spice86.Shared.Interfaces;

/// <summary>
/// Shared test fixture for DOS components (FileManager, FcbManager, etc.)
/// Provides a fully wired DOS environment for testing.
/// </summary>
public class DosTestFixture : IDisposable {
    private readonly Spice86Creator _creator;
    private readonly Spice86DependencyInjection _spice86;
    private readonly TempFile _tempExeDir;

    public DosFileManager DosFileManager => _spice86.Machine.Dos.FileManager;
    public DosFcbManager DosFcbManager => _spice86.Machine.Dos.FcbManager;
    public Dos Dos => _spice86.Machine.Dos;
    public IMemory Memory => _spice86.Machine.Memory;
    public State CpuState => _spice86.Machine.CpuState;
    public State State => _spice86.Machine.CpuState;
    public DosDriveManager DriveManager => Dos.DosDriveManager;
    public DosProcessManager ProcessManager => Dos.ProcessManager;
    public DosInt21Handler DosInt21Handler => _spice86.Machine.Dos.DosInt21Handler;
    public IEmulatedClock EmulatedClock => _spice86.Machine.RealTimeClock.Clock;
    public IOPortDispatcher IoPortDispatcher => _spice86.Machine.IoPortDispatcher;

    public DosTestFixture(string mountPoint, DateTimeOffset? clockStartTime = null) {
        _tempExeDir = new TempFile("DosTestFixture");
        string exePath = Path.Join(_tempExeDir.Path, "EXIT.COM");
        // MOV AX, 4C00h / INT 21h -- minimal DOS exit stub
        File.Copy(Path.Join(AppContext.BaseDirectory, "Resources", "DosConsoleProgramTests", "exit_code_0.com"),
            exePath, overwrite: true);
        _creator = new Spice86Creator(
            binName: exePath,
            installInterruptVectors: true,
            cDrive: mountPoint,
            clockStartTime: clockStartTime);
        _spice86 = _creator.Create();
    }

    public void Dispose() {
        _spice86.Dispose();
        _creator.Dispose();
        _tempExeDir.Dispose();
    }
}
