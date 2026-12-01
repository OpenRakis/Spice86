namespace Spice86.Tests.Emulator.Devices.Video;

using Spice86.Core.CLI;
using Spice86.Tests.AsmFixtures;

using Xunit;

/// <summary>Runs the VGA phase-lock program with and without deterministic clock jitter.</summary>
public sealed class VgaPhaseLockTests {
    [Fact]
    public void SeededClockJitterBreaksTheVgaPhaseLock() {
        AsmFixtureRunner.RunScenario(BiosDeviceScenarioCatalog.VgaPhaseLock(clockJitterSeed: 1),
            JitMode.InterpretedOnly);
    }

    [Fact]
    public void MissingClockJitterKeepsTheVgaPhaseLock() {
        AsmFixtureRunner.RunScenario(BiosDeviceScenarioCatalog.VgaPhaseLock(clockJitterSeed: null),
            JitMode.InterpretedOnly);
    }
}
