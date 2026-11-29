namespace Spice86.Tests.Emulator.VM.Clock;

using FluentAssertions;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.VM.Clock;

using System.Text.Json;

using Xunit;

/// <summary>
/// Checks the cases of <see cref="IEmulatedClock" /> capture and restore that a whole machine does not show:
/// rounding, jitter, pause and refused states.
/// </summary>
public sealed class EmulatedClockStateTests {
    // One cycle lasts 3.33 ticks of DateTimeOffset, so two dates in three are rounded.
    private const long CyclesPerSecond = 3000000;
    private const int JitterSeed = 42;
    private static readonly DateTimeOffset StartTime = new(1993, 6, 1, 10, 20, 30, TimeSpan.Zero);

    [Theory]
    [InlineData(null)]
    [InlineData(JitterSeed)]
    public void RestoredCyclesClockReadsTheDatesOfTheCapturedOneToTheTickAfterAJsonRoundTrip(int? jitterSeed) {
        // Arrange
        State state = new(CpuModel.INTEL_80286) { Cycles = 12345 };
        using CyclesClock clock = new(state, CyclesPerSecond, jitterSeed, StartTime);
        string json = JsonSerializer.Serialize(clock.CaptureState());
        List<DateTimeOffset> datesAfterCapture = ReadDates(clock, state);

        // Act
        state.Cycles += 7654321;
        double elapsedBeforeRestore = ElapsedWithoutJitter(state);
        clock.RestoreState(JsonSerializer.Deserialize<EmulatedClockState>(json));
        double elapsedAfterRestore = clock.ElapsedTimeMs;
        clock.RestoreState(JsonSerializer.Deserialize<EmulatedClockState>(json));
        List<DateTimeOffset> datesAfterRestore = ReadDates(clock, state);

        // Assert: the elapsed time is compared within the largest jitter
        datesAfterRestore.Should().Equal(datesAfterCapture);
        elapsedAfterRestore.Should().BeInRange(elapsedBeforeRestore, elapsedBeforeRestore + 0.01);
    }

    [Fact]
    public void RestoreOfAPausedWallClockGivesTheDateAtCaptureAndKeepsItPaused() {
        // Arrange
        using EmulatedClock clock = new(null, StartTime);
        clock.OnPause();
        EmulatedClockState captured = clock.CaptureState();
        DateTimeOffset dateAtCapture = clock.CurrentDateTime;
        clock.OnResume();
        SpinWait.SpinUntil(() => clock.CurrentDateTime > dateAtCapture.AddMilliseconds(5));
        clock.OnPause();
        double elapsedBeforeRestore = clock.ElapsedTimeMs;

        // Act
        clock.RestoreState(captured);
        DateTimeOffset dateAfterRestore = clock.CurrentDateTime;
        bool isPausedAfterRestore = clock.IsPaused;
        double elapsedAfterRestore = clock.ElapsedTimeMs;
        clock.OnResume();

        // Assert
        dateAfterRestore.Should().Be(dateAtCapture);
        isPausedAfterRestore.Should().BeTrue();
        elapsedAfterRestore.Should().Be(elapsedBeforeRestore);
        SpinWait.SpinUntil(() => clock.CurrentDateTime > dateAtCapture, TimeSpan.FromSeconds(10)).Should().BeTrue();
    }

    [Theory]
    [InlineData(CyclesPerSecond + 1, null)]
    [InlineData(CyclesPerSecond, JitterSeed)]
    public void RestoreOfAStateFromAClockWithOtherSettingsThrowsAndChangesNothing(long otherCyclesPerSecond,
        int? otherJitterSeed) {
        // Arrange
        State state = new(CpuModel.INTEL_80286) { Cycles = 12345 };
        using CyclesClock clock = new(state, CyclesPerSecond, null, StartTime);
        using CyclesClock other = new(state, otherCyclesPerSecond, otherJitterSeed, StartTime.AddYears(1));
        DateTimeOffset dateBeforeRestore = clock.CurrentDateTime;

        // Act
        Action restore = () => clock.RestoreState(other.CaptureState());

        // Assert
        restore.Should().Throw<InvalidOperationException>();
        clock.CurrentDateTime.Should().Be(dateBeforeRestore);
    }

    private static double ElapsedWithoutJitter(State state) => (double)state.Cycles * 1000 / CyclesPerSecond;

    private static List<DateTimeOffset> ReadDates(CyclesClock clock, State state) {
        List<DateTimeOffset> dates = new();
        for (int i = 0; i < 1000; i++) {
            state.IncCycles();
            dates.Add(clock.CurrentDateTime);
        }
        return dates;
    }
}
