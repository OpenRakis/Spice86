namespace Spice86.Tests;
using Microsoft.Extensions.Logging.Abstractions;

using FluentAssertions;
using System.Diagnostics;
using System.Threading;
using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.VM.Clock;
using Xunit;

/// <summary>
/// Tests for clock synchronization architecture.
/// </summary>
public class ClockTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmulatedClock_HostWorkKeepsNestedIntervalsFrozen(bool pausedDuringHostWork) {
        // Arrange
        using EmulatedClock clock = new(null, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        clock.BeginHostWork();
        clock.BeginHostWork();
        double frozen = clock.ElapsedTimeMs;

        // Act
        clock.EndHostWork();
        clock.OnPause();
        if (!pausedDuringHostWork) {
            clock.OnResume();
        }
        Thread.Sleep(10);
        double nested = clock.ElapsedTimeMs;
        clock.EndHostWork();
        Thread.Sleep(10);
        double after = clock.ElapsedTimeMs;

        // Assert
        nested.Should().Be(frozen);
        if (pausedDuringHostWork) {
            after.Should().Be(frozen);
        } else {
            after.Should().BeGreaterThan(frozen);
        }
    }

    [Fact]
    public void EmulatedClock_EndingHostWorkAfterDisposeDoesNotRestartTime() {
        // Arrange
        using EmulatedClock clock = new(null, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        clock.BeginHostWork();
        clock.Dispose();
        double frozen = clock.ElapsedTimeMs;

        // Act
        clock.EndHostWork();
        clock.OnResume();
        Thread.Sleep(10);

        // Assert
        clock.ElapsedTimeMs.Should().Be(frozen);
    }

    [Fact]
    public void EmulatedClock_ReadsCurrentTimeWithoutWaitingForMoreClockReads() {
        // Arrange
        using EmulatedClock clock = new(null, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        double before = clock.ElapsedTimeMs;
        Stopwatch elapsed = Stopwatch.StartNew();

        // Act
        SpinWait.SpinUntil(() => elapsed.ElapsedMilliseconds >= 2);
        double after = clock.ElapsedTimeMs;

        // Assert
        after.Should().BeGreaterThanOrEqualTo(before + 1);
    }

    /// <summary>
    /// Tests that CyclesClock correctly calculates CurrentDateTime from StartTime and cycles.
    /// </summary>
    [Fact]
    public void CyclesClock_CurrentDateTime_ShouldReflectStartTimePlusElapsed() {
        // Arrange
        State state = new State(CpuModel.INTEL_80286);
        DateTimeOffset startTime = new DateTimeOffset(2000, 1, 1, 12, 0, 0, TimeSpan.Zero);
        CyclesClock clock = new CyclesClock(state, 1000, null, startTime, NullLogger.Instance); // 1000 cycles per second

        // Act - simulate 2000 cycles (2 seconds)
        for (int i = 0; i < 2000; i++) {
            state.IncCycles();
        }
        DateTimeOffset currentDateTime = clock.CurrentDateTime;

        // Assert
        DateTimeOffset expectedDateTime = startTime.AddSeconds(2);
        currentDateTime.Should().BeCloseTo(expectedDateTime, TimeSpan.FromMilliseconds(100));
    }

    /// <summary>
    /// Tests that EmulatedClock constructed with a start time correctly reports CurrentDateTime.
    /// </summary>
    [Fact]
    public void EmulatedClock_StartTime_CanBeSetAndCurrentDateTimeCalculated() {
        // Arrange
        DateTimeOffset startTime = new DateTimeOffset(2000, 1, 1, 12, 0, 0, TimeSpan.Zero);
        EmulatedClock clock = new EmulatedClock(null, startTime, NullLogger.Instance);
        
        // Act
        DateTimeOffset currentDateTime = clock.CurrentDateTime;

        // Assert - CurrentDateTime should be StartTime plus elapsed time
        // Since the stopwatch has been running, it should be after StartTime
        currentDateTime.Should().BeOnOrAfter(startTime);
    }

    /// <summary>
    /// Tests that CyclesClock constructed with a start time stores and retrieves it correctly.
    /// </summary>
    [Fact]
    public void Clock_StartTime_CanBeSetAndRetrieved() {
        // Arrange
        State state = new State(CpuModel.INTEL_80286);
        DateTimeOffset expectedStartTime = new DateTimeOffset(2000, 1, 1, 12, 0, 0, TimeSpan.Zero);
        CyclesClock clock = new CyclesClock(state, 1000, null, expectedStartTime, NullLogger.Instance);

        // Act
        DateTimeOffset actualStartTime = clock.AnchorDateTime;

        // Assert
        actualStartTime.Should().Be(expectedStartTime);
    }

    /// <summary>
    /// Tests that pause/resume methods can be called without throwing exceptions.
    /// </summary>
    [Fact]
    public void Clock_OnPauseAndOnResume_ShouldNotThrow() {
        // Arrange
        State state = new State(CpuModel.INTEL_80286);
        CyclesClock clock = new CyclesClock(state, 1000, null, DateTimeOffset.UnixEpoch, NullLogger.Instance);

        // Act
        Action act = () => {
            clock.OnPause();
            clock.OnResume();
        };

        // Assert
        act.Should().NotThrow();
    }

    /// <summary>
    /// Tests that CyclesClock with no jitter seed returns an exact baseline value.
    /// </summary>
    [Fact]
    public void CyclesClock_WithNullSeed_ReturnsExactBaselineTime() {
        State state = new State(CpuModel.INTEL_80286);
        CyclesClock clock = new CyclesClock(state, 1000, null, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        for (int i = 0; i < 1000; i++) {
            state.IncCycles();
        }

        clock.ElapsedTimeMs.Should().Be(1000.0);
    }

    /// <summary>
    /// Tests that CyclesClock with a seed produces a value that differs from the no-seed baseline
    /// but remains within the ±0.01 ms jitter bound.
    /// </summary>
    [Fact]
    public void CyclesClock_WithSeed_AddsBoundedJitterToBaselineTime() {
        State stateBase = new State(CpuModel.INTEL_80286);
        State stateJitter = new State(CpuModel.INTEL_80286);
        CyclesClock clockBase = new CyclesClock(stateBase, 1000, null, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        CyclesClock clockJitter = new CyclesClock(stateJitter, 1000, 42, DateTimeOffset.UnixEpoch, NullLogger.Instance);

        for (int i = 0; i < 1000; i++) {
            stateBase.IncCycles();
            stateJitter.IncCycles();
        }

        double baseTime = clockBase.ElapsedTimeMs;
        double jitteredTime = clockJitter.ElapsedTimeMs;

        Math.Abs(jitteredTime - baseTime).Should().BeLessThanOrEqualTo(0.01);
    }

    /// <summary>
    /// Tests that CyclesClock with the same seed produces identical ElapsedTimeMs across runs.
    /// </summary>
    [Fact]
    public void CyclesClock_WithSameSeed_ProducesReproducibleJitter() {
        State state1 = new State(CpuModel.INTEL_80286);
        CyclesClock clock1 = new CyclesClock(state1, 1000, 12345, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        for (int i = 0; i < 1000; i++) {
            state1.IncCycles();
        }
        double time1 = clock1.ElapsedTimeMs;

        State state2 = new State(CpuModel.INTEL_80286);
        CyclesClock clock2 = new CyclesClock(state2, 1000, 12345, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        for (int i = 0; i < 1000; i++) {
            state2.IncCycles();
        }
        double time2 = clock2.ElapsedTimeMs;

        time1.Should().Be(time2);
    }

    /// <summary>
    /// Tests that CyclesClock instances with different seeds stay within the expected jitter bounds.
    /// </summary>
    [Fact]
    public void CyclesClock_WithDifferentSeeds_JitterIsBounded() {
        State baseState = new State(CpuModel.INTEL_80286);
        State state1 = new State(CpuModel.INTEL_80286);
        State state2 = new State(CpuModel.INTEL_80286);
        CyclesClock baseClock = new CyclesClock(baseState, 1000, null, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        CyclesClock clock1 = new CyclesClock(state1, 1000, 1, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        CyclesClock clock2 = new CyclesClock(state2, 1000, 2, DateTimeOffset.UnixEpoch, NullLogger.Instance);

        for (int i = 0; i < 1000; i++) {
            baseState.IncCycles();
            state1.IncCycles();
            state2.IncCycles();
        }

        double baseTime = baseClock.ElapsedTimeMs;
        Math.Abs(clock1.ElapsedTimeMs - baseTime).Should().BeLessThanOrEqualTo(0.01);
        Math.Abs(clock2.ElapsedTimeMs - baseTime).Should().BeLessThanOrEqualTo(0.01);
    }

    /// <summary>
    /// Tests that EmulatedClock with a seed produces a non-negative elapsed time;
    /// jitter must not push the value below zero. Tight bound testing requires a fake time
    /// source and is not reliable with a real Stopwatch.
    /// </summary>
    [Fact]
    public void EmulatedClock_WithSeed_ElapsedTimeMsIsNonNegative() {
        EmulatedClock clock = new EmulatedClock(99, DateTimeOffset.UnixEpoch, NullLogger.Instance);

        for (int i = 0; i < 300; i++) {
            clock.ElapsedTimeMs.Should().BeGreaterThanOrEqualTo(0.0);
        }
    }

    /// <summary>
    /// Tests that SetCurrentDateTime on a CyclesClock makes CurrentDateTime return the new value
    /// at once, without changing ElapsedTimeMs.
    /// </summary>
    [Fact]
    public void CyclesClock_SetCurrentDateTime_UpdatesCurrentDateTimeWithoutJumpInElapsed() {
        // Arrange
        State state = new State(CpuModel.INTEL_80286);
        DateTimeOffset startTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        CyclesClock clock = new CyclesClock(state, 1000, null, startTime, NullLogger.Instance);
        for (int i = 0; i < 2000; i++) {
            state.IncCycles();
        }
        double elapsedBefore = clock.ElapsedTimeMs;
        DateTimeOffset target = new DateTimeOffset(2024, 3, 15, 13, 14, 15, TimeSpan.Zero);

        // Act
        clock.SetCurrentDateTime(target);

        // Assert
        clock.CurrentDateTime.Should().Be(target);
        clock.ElapsedTimeMs.Should().Be(elapsedBefore, "the set moves the date offset, not the elapsed time");
    }

    /// <summary>
    /// Tests that SetCurrentDateTime on an EmulatedClock makes CurrentDateTime return the new
    /// value at once, without a jump in ElapsedTimeMs.
    /// </summary>
    [Fact]
    public void EmulatedClock_SetCurrentDateTime_UpdatesCurrentDateTimeWithoutJumpInElapsed() {
        // Arrange
        using EmulatedClock clock = new(null, new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero), NullLogger.Instance);
        double elapsedBefore = clock.ElapsedTimeMs;
        DateTimeOffset target = new DateTimeOffset(2024, 3, 15, 13, 14, 15, TimeSpan.Zero);

        // Act
        clock.SetCurrentDateTime(target);

        // Assert
        clock.CurrentDateTime.Should().BeCloseTo(target, TimeSpan.FromMilliseconds(100));
        clock.ElapsedTimeMs.Should().BeApproximately(elapsedBefore, 100,
            "the set moves the date offset, not the elapsed time");
    }

    /// <summary>
    /// Tests that after a set, the CyclesClock keeps advancing from the new value.
    /// </summary>
    [Fact]
    public void CyclesClock_AfterSet_CurrentDateTimeKeepsAdvancing() {
        // Arrange
        State state = new State(CpuModel.INTEL_80286);
        CyclesClock clock = new CyclesClock(state, 1000, null, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        DateTimeOffset target = new DateTimeOffset(2024, 3, 15, 13, 14, 15, TimeSpan.Zero);
        clock.SetCurrentDateTime(target);

        // Act: 1000 cycles are one second at 1000 cycles per second.
        for (int i = 0; i < 1000; i++) {
            state.IncCycles();
        }

        // Assert
        clock.CurrentDateTime.Should().Be(target.AddSeconds(1));
    }
}

public class ClockTimeMultiplierTests {
    private static CyclesClock CreateCyclesClock(State state, int? jitterSeed = null) =>
        new(state, 1000, jitterSeed, DateTimeOffset.UnixEpoch, NullLogger.Instance); // 1 cycle = 1 ms raw

    [Fact]
    public void Multiplier2AdvancesElapsedTimeTwiceAsFastAsRaw() {
        State state = new State(CpuModel.INTEL_80286);
        using CyclesClock clock = CreateCyclesClock(state);
        clock.SetTimeMultiplier(2);

        state.IncCycles();
        double before = clock.ElapsedTimeMs;
        for (int i = 0; i < 100; i++) {
            state.IncCycles();
        }
        double after = clock.ElapsedTimeMs;

        (after - before).Should().Be(200.0);
    }

    [Fact]
    public void MultiplierChangeDoesNotMakeTimeJump() {
        State state = new State(CpuModel.INTEL_80286);
        using CyclesClock clock = CreateCyclesClock(state);
        for (int i = 0; i < 100; i++) {
            state.IncCycles();
        }

        double beforeChange = clock.ElapsedTimeMs;
        clock.SetTimeMultiplier(3);
        double afterChange = clock.ElapsedTimeMs;

        afterChange.Should().Be(beforeChange);
    }

    [Fact]
    public void MultiplierFoldDoesNotBakeJitterIntoTheBase() {
        State state = new State(CpuModel.INTEL_80286);
        using CyclesClock clock = CreateCyclesClock(state, jitterSeed: 42);
        for (int i = 0; i < 100; i++) {
            state.IncCycles();
        }

        // With a jitter seed, reads differ by up to 0.01 ms; the fold must not accumulate it.
        double beforeChange = clock.ElapsedTimeMs;
        clock.SetTimeMultiplier(3);
        double afterChange = clock.ElapsedTimeMs;

        afterChange.Should().BeApproximately(beforeChange, 0.02);
        // Elapsed time must not go back beyond the jitter amplitude either.
        afterChange.Should().BeGreaterThan(beforeChange - 0.02);

        // Repeated folds: a fold computed from the jittered value would add up to 0.01 ms to the
        // base on every change, so 20 changes drift by up to 0.2 ms — far beyond the noise band.
        for (int i = 0; i < 10; i++) {
            clock.SetTimeMultiplier(2);
            clock.SetTimeMultiplier(3);
        }
        double afterManyFolds = clock.ElapsedTimeMs;
        afterManyFolds.Should().BeApproximately(beforeChange, 0.03,
            "repeated multiplier changes must not accumulate jitter into the base");
    }

    [Fact]
    public void Multiplier0StopsTimeAndResumeContinuesFromTheSameValue() {
        State state = new State(CpuModel.INTEL_80286);
        using CyclesClock clock = CreateCyclesClock(state, jitterSeed: 42);
        for (int i = 0; i < 100; i++) {
            state.IncCycles();
        }

        clock.SetTimeMultiplier(0);
        double frozen1 = clock.ElapsedTimeMs;
        for (int i = 0; i < 100; i++) {
            state.IncCycles();
        }
        double frozen2 = clock.ElapsedTimeMs;
        double frozen3 = clock.ElapsedTimeMs;

        frozen2.Should().Be(frozen1, "a frozen clock is constant, even across advancing cycles");
        frozen3.Should().Be(frozen1, "a frozen clock is constant, even with a jitter seed");

        clock.SetTimeMultiplier(1);
        double resumed = clock.ElapsedTimeMs;
        resumed.Should().BeApproximately(frozen1, 0.02, "time resumes where it froze");
        for (int i = 0; i < 10; i++) {
            state.IncCycles();
        }
        double advanced = clock.ElapsedTimeMs;
        (advanced - resumed).Should().BeApproximately(10.0, 0.02);
    }

    [Fact]
    public void NegativeMultiplierIsRejectedAndKeepsTheCurrentValue() {
        State state = new State(CpuModel.INTEL_80286);
        using CyclesClock clock = CreateCyclesClock(state);
        clock.SetTimeMultiplier(2);
        clock.SetTimeMultiplier(-1);

        state.IncCycles();
        double before = clock.ElapsedTimeMs;
        for (int i = 0; i < 100; i++) {
            state.IncCycles();
        }
        double after = clock.ElapsedTimeMs;

        (after - before).Should().Be(200.0, "the multiplier must still be 2 after the rejected negative value");
    }

    [Fact]
    public void SetCurrentDateTimeWorksWithMultiplierOtherThan1() {
        State state = new State(CpuModel.INTEL_80286);
        using CyclesClock clock = CreateCyclesClock(state);
        clock.SetTimeMultiplier(4);
        DateTimeOffset target = new DateTimeOffset(2024, 5, 17, 10, 30, 0, TimeSpan.Zero);

        clock.SetCurrentDateTime(target);

        clock.CurrentDateTime.Should().BeCloseTo(target, TimeSpan.FromMilliseconds(1));
        for (int i = 0; i < 25; i++) {
            state.IncCycles();
        }
        // 25 raw ms at multiplier 4 = 100 emulated ms
        clock.CurrentDateTime.Should().BeCloseTo(target.AddMilliseconds(100), TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public void EmulatedClockMultiplier2AdvancesTwiceAsFastAsRealTime() {
        using EmulatedClock reference = new(null, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        using EmulatedClock doubled = new(null, DateTimeOffset.UnixEpoch, NullLogger.Instance);
        doubled.SetTimeMultiplier(2);

        Stopwatch elapsed = Stopwatch.StartNew();
        SpinWait.SpinUntil(() => elapsed.ElapsedMilliseconds >= 10);
        double referenceAdvanced = reference.ElapsedTimeMs;
        double doubledAdvanced = doubled.ElapsedTimeMs;

        doubledAdvanced.Should().BeGreaterThan(referenceAdvanced * 1.5,
            "the doubled clock must advance clearly faster than real time");
    }
}
