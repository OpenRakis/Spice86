namespace Spice86.Tests.Emulator.VM.Clock;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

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
        using CyclesClock clock = new(state, CyclesPerSecond, jitterSeed, StartTime, NullLogger.Instance);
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
        using EmulatedClock clock = new(null, StartTime, NullLogger.Instance);
        clock.OnPause();
        EmulatedClockState captured = clock.CaptureState();
        DateTimeOffset dateAtCapture = clock.CurrentDateTime;
        clock.OnResume();
        bool advanced = SpinWait.SpinUntil(() => clock.CurrentDateTime > dateAtCapture.AddMilliseconds(5),
            TimeSpan.FromSeconds(10));
        clock.OnPause();
        double elapsedBeforeRestore = clock.ElapsedTimeMs;

        // Act
        clock.RestoreState(captured);
        DateTimeOffset dateAfterRestore = clock.CurrentDateTime;
        bool isPausedAfterRestore = clock.IsPaused;
        double elapsedAfterRestore = clock.ElapsedTimeMs;
        clock.OnResume();

        // Assert
        advanced.Should().BeTrue();
        dateAfterRestore.Should().Be(dateAtCapture);
        isPausedAfterRestore.Should().BeTrue();
        elapsedAfterRestore.Should().Be(elapsedBeforeRestore);
        SpinWait.SpinUntil(() => clock.CurrentDateTime > dateAtCapture, TimeSpan.FromSeconds(10)).Should().BeTrue();
    }

    [Theory]
    [InlineData(JitterSeed, null)]
    [InlineData(null, JitterSeed)]
    public void RestoreOfAStateFromAClockWithOtherSettingsThrowsAndChangesNothing(int? otherJitterSeed, int? jitterSeed) {
        // Arrange: an identical clock that nothing is restored into gives the expected date
        State state = new(CpuModel.INTEL_80286) { Cycles = 12345 };
        using CyclesClock clock = new(state, CyclesPerSecond, jitterSeed, StartTime, NullLogger.Instance);
        using CyclesClock unchanged = new(state, CyclesPerSecond, jitterSeed, StartTime, NullLogger.Instance);
        using CyclesClock other = new(state, CyclesPerSecond, otherJitterSeed, StartTime.AddYears(1), NullLogger.Instance);

        // Act
        Action restore = () => clock.RestoreState(other.CaptureState());

        // Assert
        restore.Should().Throw<InvalidOperationException>();
        clock.CurrentDateTime.Should().Be(unchanged.CurrentDateTime);
    }

    [Fact]
    public void ProgramSetDatesCaptureTheSameAnchorAtDifferentCycleCounts() {
        // Arrange: two clocks with the same start reach a program date set after different cycle counts,
        // like an interpreted and a generated run of the same program.
        DateTimeOffset setDate = new(1994, 3, 15, 12, 0, 0, TimeSpan.Zero);
        State stateA = new(CpuModel.INTEL_80286) { Cycles = 1000 };
        State stateB = new(CpuModel.INTEL_80286) { Cycles = 1000 };
        using CyclesClock clockA = new(stateA, CyclesPerSecond, null, StartTime, NullLogger.Instance);
        using CyclesClock clockB = new(stateB, CyclesPerSecond, null, StartTime, NullLogger.Instance);

        // Act
        stateA.Cycles += 100000;
        stateB.Cycles += 250000;
        clockA.SetCurrentDateTime(setDate);
        clockB.SetCurrentDateTime(setDate);
        stateA.Cycles += 4000;
        stateB.Cycles += 9000;
        EmulatedClockState captureA = clockA.CaptureState();
        EmulatedClockState captureB = clockB.CaptureState();

        // Assert: the anchor is the set date in both runs, only the elapsed time differs
        captureA.AnchorDateTime.Should().Be(setDate);
        captureB.AnchorDateTime.Should().Be(setDate);
        captureA.ElapsedSinceAnchorMs.Should().NotBe(captureB.ElapsedSinceAnchorMs);

        // And with different set dates the anchor differs
        clockB.SetCurrentDateTime(setDate.AddDays(1));
        clockB.CaptureState().AnchorDateTime.Should().Be(setDate.AddDays(1));
    }

    [Fact]
    public void RestoreGivesBackTheCapturedDateExactlyAndDoesNotChangeElapsedTime() {
        // Arrange
        State state = new(CpuModel.INTEL_80286) { Cycles = 12345 };
        using CyclesClock clock = new(state, CyclesPerSecond, null, StartTime, NullLogger.Instance);
        clock.SetCurrentDateTime(new DateTimeOffset(1994, 3, 15, 12, 0, 0, TimeSpan.Zero));
        state.Cycles += 7777;
        EmulatedClockState captured = clock.CaptureState();
        DateTimeOffset dateAtCapture = clock.CurrentDateTime;

        // Act
        state.Cycles += 555555;
        clock.RestoreState(captured);

        // Assert
        clock.CurrentDateTime.Should().Be(dateAtCapture);
        clock.ElapsedTimeMs.Should().Be((12345 + 7777 + 555555) * 1000.0 / CyclesPerSecond);
    }

    [Fact]
    public void ElapsedTimeMsWithoutJitterLeavesTheJitterGeneratorStateUntouched() {
        // Arrange
        State state = new(CpuModel.INTEL_80286) { Cycles = 12345 };
        using CyclesClock clock = new(state, CyclesPerSecond, JitterSeed, StartTime, NullLogger.Instance);
        ulong? jitterState = clock.CaptureState().JitterState;

        // Act
        for (int i = 0; i < 1000; i++) {
            state.IncCycles();
            _ = clock.ElapsedTimeMsWithoutJitter;
        }

        // Assert
        clock.CaptureState().JitterState.Should().Be(jitterState);
    }

    [Fact]
    public void ElapsedTimeMsAdvancesTheJitterGeneratorState() {
        // Arrange
        State state = new(CpuModel.INTEL_80286) { Cycles = 12345 };
        using CyclesClock clock = new(state, CyclesPerSecond, JitterSeed, StartTime, NullLogger.Instance);
        ulong? jitterState = clock.CaptureState().JitterState;

        // Act
        _ = clock.ElapsedTimeMs;

        // Assert
        clock.CaptureState().JitterState.Should().NotBe(jitterState);
    }

    [Fact]
    public void DifferentJitterSeedsCaptureADifferentJitterStateAfterTheSameReads() {
        // Arrange: two identical clocks, differing only in the jitter seed, advanced by the same cycles
        State stateA = new(CpuModel.INTEL_80286) { Cycles = 12345 };
        State stateB = new(CpuModel.INTEL_80286) { Cycles = 12345 };
        using CyclesClock clockA = new(stateA, CyclesPerSecond, 12345, StartTime, NullLogger.Instance);
        using CyclesClock clockB = new(stateB, CyclesPerSecond, 54321, StartTime, NullLogger.Instance);

        // Act: the same reads of ElapsedTimeMs consume each clock's own jitter sequence
        for (int i = 0; i < 100; i++) {
            stateA.IncCycles();
            stateB.IncCycles();
            _ = clockA.ElapsedTimeMs;
            _ = clockB.ElapsedTimeMs;
        }

        // Assert: the jitter seed must decide the clock state a capture leaves behind
        clockB.CaptureState().JitterState.Should().NotBe(clockA.CaptureState().JitterState);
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
