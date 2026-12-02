namespace Spice86.Tests.Emulator.Devices.Sound;

using Spice86.Core.CLI;
using Spice86.Tests.AsmFixtures;

using Xunit;

/// <summary>
/// Integration tests for Sound Blaster reset and DMA interrupt timing. Setup, the SBPro2
/// model and each oracle live in <see cref="BiosDeviceScenarioCatalog.SoundBlasterScenarios"/>,
/// shared with generated execution.
/// </summary>
[Trait("Category", "Sound")]
public class SoundIntegrationTests {
    /// <summary>Identities of the Sound Blaster timing scenarios.</summary>
    public static IEnumerable<object[]> SoundBlasterScenarioIds =>
        BiosDeviceScenarioCatalog.SoundBlasterScenarios.Select(scenario => new object[] { scenario.Identity });

    /// <summary>Runs a Sound Blaster program and checks its timing oracle.</summary>
    /// <param name="scenarioIdentity">Stable identity of the Sound Blaster scenario.</param>
    [Theory]
    [MemberData(nameof(SoundBlasterScenarioIds))]
    public void SoundBlasterProgramMeetsHardwareTimingContract(string scenarioIdentity) {
        // Arrange
        AsmScenario scenario = AsmScenarioCatalog.BiosDeviceScenario(scenarioIdentity);

        // Act & Assert: the scenario's own oracle runs inside the shared runner
        AsmFixtureRunner.RunScenario(scenario, JitMode.InterpretedOnly);
    }
}
