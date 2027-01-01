namespace Spice86.Tests;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using Spice86.Core.Emulator.VM;

using Xunit;

/// <summary>
/// Tests the pause acknowledgement handshake of <see cref="PauseHandler"/> with the test
/// thread registered as the execution thread.
/// </summary>
public class PauseHandlerTests {
    private static readonly TimeSpan GuardTimeout = TimeSpan.FromSeconds(10);

    private static Task<bool> StartWaiterWithResume(PauseHandler handler) {
        return Task.Run(() => {
            try {
                return handler.RequestPauseAndWait();
            } finally {
                handler.Resume();
            }
        });
    }

    // Runs one full pause cycle on the calling thread, which must stay the registered
    // execution thread: no awaits allowed between BeginExecution and here. Returns the
    // worker task for the caller to await after unregistration.
    private static Task<bool> RunPauseCycle(PauseHandler handler, ManualResetEventSlim requested) {
        requested.Reset();
        Task<bool> waiter = StartWaiterWithResume(handler);
        requested.Wait(GuardTimeout, TestContext.Current.CancellationToken).Should().BeTrue("the pause request must be initiated");
        handler.IsPaused.Should().BeFalse("the execution thread did not acknowledge yet");
        waiter.IsCompleted.Should().BeFalse("the waiter must block until acknowledgement");

        // Acknowledge on the registered thread; the worker resumes once it observes the
        // acknowledgement, which releases this call.
        handler.WaitIfPaused();
        handler.IsPauseRequested.Should().BeFalse("the worker resumed once acknowledged");
        return waiter;
    }

    [Fact]
    public async Task RequestPauseAndWait_BlocksUntilFreshAcknowledgementOnExecutionThread() {
        using PauseHandler handler = new(NullLogger.Instance);
        handler.BeginExecution();
        Task<bool> first;
        Task<bool> second;
        using (ManualResetEventSlim requested = new(false)) {
            handler.Pausing += requested.Set;
            first = RunPauseCycle(handler, requested);
            // The acknowledgement of the first cycle must not validate the second request.
            second = RunPauseCycle(handler, requested);
        }
        handler.EndExecution();

        (await first).Should().BeTrue("the first waiter initiated the pause");
        (await second).Should().BeTrue("the second waiter initiated the pause");
    }

    [Fact]
    public async Task TryRunWhilePaused_KeepsThePauseUntilTheActionReturns() {
        using PauseHandler handler = new(NullLogger.Instance);
        using ManualResetEventSlim resuming = new(false);
        handler.RequestPause();
        Task resume = Task.CompletedTask;
        bool pausedDuringAction = false;

        bool ran = handler.TryRunWhilePaused(() => {
            resume = Task.Run(() => {
                resuming.Set();
                handler.Resume();
            });
            resuming.Wait(GuardTimeout);
            pausedDuringAction = !resume.Wait(TimeSpan.FromMilliseconds(100)) && handler.IsPaused;
        });
        await resume;

        ran.Should().BeTrue();
        pausedDuringAction.Should().BeTrue("the resume waits for the action");
        handler.IsPaused.Should().BeFalse();
    }

    [Fact]
    public void TryRunWhilePaused_WhenNotPaused_DoesNotRunTheAction() {
        using PauseHandler handler = new(NullLogger.Instance);
        bool executed = false;

        handler.TryRunWhilePaused(() => executed = true).Should().BeFalse();

        executed.Should().BeFalse();
    }

    [Fact]
    public async Task RequestPauseAndWait_WhenResumedBeforeAcknowledgement_Throws() {
        using PauseHandler handler = new(NullLogger.Instance);
        // Register an execution thread that never acknowledges, so the request stays pending.
        handler.BeginExecution();
        using ManualResetEventSlim requested = new(false);
        handler.Pausing += requested.Set;
        Task<bool> waiter = Task.Run(() => handler.RequestPauseAndWait());
        requested.Wait(GuardTimeout, TestContext.Current.CancellationToken).Should().BeTrue();

        handler.Resume();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await waiter);
        handler.IsPauseRequested.Should().BeFalse();
    }

    [Fact]
    public async Task RequestPauseAndWait_WhenExecutionEnds_Throws() {
        using PauseHandler handler = new(NullLogger.Instance);
        handler.BeginExecution();
        using ManualResetEventSlim requested = new(false);
        handler.Pausing += requested.Set;
        Task<bool> waiter = Task.Run(() => handler.RequestPauseAndWait());
        requested.Wait(GuardTimeout, TestContext.Current.CancellationToken).Should().BeTrue();

        handler.EndExecution();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await waiter);
        handler.IsPaused.Should().BeFalse();
    }

    [Fact]
    public async Task RequestPauseAndWait_WhenDisposed_Throws() {
        using PauseHandler handler = new(NullLogger.Instance);
        handler.BeginExecution();
        using ManualResetEventSlim requested = new(false);
        handler.Pausing += requested.Set;
        Task<bool> waiter = Task.Run(() => handler.RequestPauseAndWait());
        requested.Wait(GuardTimeout, TestContext.Current.CancellationToken).Should().BeTrue();

        handler.Dispose();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await waiter);
    }

    [Fact]
    public void RequestPauseAndWait_FromExecutionThread_Throws() {
        using PauseHandler handler = new(NullLogger.Instance);
        handler.BeginExecution();
        try {
            Assert.Throws<InvalidOperationException>(() => handler.RequestPauseAndWait());
        } finally {
            handler.EndExecution();
        }
    }

    [Fact]
    public void RequestPauseAndWait_WithoutExecutionThread_AcknowledgesImmediately() {
        using PauseHandler handler = new(NullLogger.Instance);
        handler.RequestPauseAndWait().Should().BeTrue("the call initiated the pause");
        handler.IsPaused.Should().BeTrue("with no execution thread the pause is acknowledged immediately");
        handler.RequestPauseAndWait().Should().BeFalse("the pause was already requested");
        handler.Resume();
        handler.IsPaused.Should().BeFalse();
        handler.IsPauseRequested.Should().BeFalse();
    }

    [Fact]
    public async Task NewRequest_DuringPausingCallback_IsNotOverwrittenBySupersededRequest() {
        using PauseHandler handler = new(NullLogger.Instance);
        void OnPausing() {
            handler.Pausing -= OnPausing;
            handler.Resume();
            handler.RequestPause("second");
        }
        handler.Pausing += OnPausing;

        Task<bool> waiter = Task.Run(() => handler.RequestPauseAndWait("first"));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await waiter);
        handler.IsPauseRequested.Should().BeTrue("the second request must survive the superseded first publication");
        handler.IsPaused.Should().BeTrue("the second request was acknowledged in quiescent state");
        handler.Resume();
    }

    [Fact]
    public void Resume_DuringPausingSubscriber_NotifiesResumedAfterPausingCompletes() {
        using PauseHandler handler = new(NullLogger.Instance);
        List<string> events = new();
        void ResumeFromPausing() {
            handler.Pausing -= ResumeFromPausing;
            handler.Resume();
        }
        handler.Pausing += ResumeFromPausing;
        handler.Pausing += () => events.Add("Pausing");
        handler.Resumed += () => events.Add("Resumed");

        handler.RequestPause();

        events.Should().Equal("Pausing", "Resumed");
        handler.IsPauseRequested.Should().BeFalse("the reentrant resume superseded the request before publication");
    }

    [Fact]
    public void Events_OrderedAcrossImmediateReplacement() {
        using PauseHandler handler = new(NullLogger.Instance);
        List<string> events = new();
        bool replaced = false;
        handler.Pausing += () => events.Add("Pausing");
        handler.Paused += () => {
            events.Add("Paused");
            if (!replaced) {
                replaced = true;
                handler.Resume();
                handler.RequestPause("second");
            }
        };
        handler.Resumed += () => events.Add("Resumed");

        handler.RequestPause("first");

        events.Should().Equal("Pausing", "Paused", "Resumed", "Pausing", "Paused");
        handler.IsPaused.Should().BeTrue("the replacement pause is still in effect");
        handler.Resume();
    }

    [Fact]
    public async Task Stop_ReleasesPendingWaiterAndRejectsFurtherRequests() {
        using PauseHandler handler = new(NullLogger.Instance);
        handler.BeginExecution();
        try {
            using ManualResetEventSlim requested = new(false);
            handler.Pausing += requested.Set;
            Task<bool> waiter = Task.Run(() => handler.RequestPauseAndWait());
            requested.Wait(GuardTimeout, TestContext.Current.CancellationToken).Should().BeTrue();

            handler.Stop();

            await Assert.ThrowsAsync<InvalidOperationException>(async () => await waiter);
            handler.IsPauseRequested.Should().BeFalse();

            handler.RequestPause();
            handler.IsPauseRequested.Should().BeFalse("a stopped handler silently ignores non-blocking requests");

            handler.Resume();
            handler.RequestPause();
            handler.IsPauseRequested.Should().BeFalse("a later resume must not reopen a stopped handler");
            Assert.Throws<InvalidOperationException>(() => handler.RequestPauseAndWait());
        } finally {
            handler.EndExecution();
        }
    }

    [Fact]
    public void CompletionCallback_WhenCancelledBeforeAcknowledgement_InvokedFalseExactlyOnce() {
        using PauseHandler handler = new(NullLogger.Instance);
        int callCount = 0;
        bool? result = null;
        void OnCompleted(bool acknowledged) {
            callCount++;
            result = acknowledged;
        }
        handler.BeginExecution();
        try {
            handler.RequestPause("watchpoint", OnCompleted);
            handler.IsPauseRequested.Should().BeTrue("the registered execution thread never acknowledges");

            handler.Resume();
            callCount.Should().Be(1);
            result.Should().BeFalse();

            handler.Resume();
            callCount.Should().Be(1, "there is no request left to cancel");
        } finally {
            handler.EndExecution();
        }
        callCount.Should().Be(1, "end of execution must not invoke the callback again");
    }

    [Fact]
    public void CompletionCallback_WhenJoinedDuplicate_InvokedTrueExactlyOnce() {
        using PauseHandler handler = new(NullLogger.Instance);
        int callCount = 0;
        bool? result = null;
        void OnCompleted(bool acknowledged) {
            callCount++;
            result = acknowledged;
        }
        handler.Paused += () => handler.Resume();
        handler.BeginExecution();
        try {
            // Two hits of the same breakpoint in one instruction register the same delegate
            // on the same pending request: it must complete only once.
            handler.RequestPause("watchpoint", OnCompleted);
            handler.RequestPause("watchpoint", OnCompleted);

            handler.WaitIfPaused();

            callCount.Should().Be(1);
            result.Should().BeTrue();
        } finally {
            handler.EndExecution();
        }
    }

    [Fact]
    public void CompletionCallback_WhenThrowing_DoesNotStrandQueuedNotifications() {
        using PauseHandler handler = new(NullLogger.Instance);
        bool pausedNotified = false;
        handler.Paused += () => pausedNotified = true;

        // Quiescent acknowledgement queues the completion callback before the Paused
        // notification: the throw must not strand Paused behind it.
        Assert.Throws<InvalidOperationException>(() => handler.RequestPause("test", _ => throw new InvalidOperationException("test")));

        pausedNotified.Should().BeTrue("the Paused notification must still be delivered");
        handler.IsPaused.Should().BeTrue();
        handler.Resume();
        handler.IsPauseRequested.Should().BeFalse("resume must work after the exceptional drain");
    }

    [Fact]
    public void CompletionCallbacks_WhenFirstThrowsOnCancellation_OthersAndResumedStillRun() {
        using PauseHandler handler = new(NullLogger.Instance);
        int secondCalls = 0;
        bool? secondResult = null;
        bool resumedFired = false;
        handler.Resumed += () => resumedFired = true;
        handler.BeginExecution();
        try {
            // The registered execution thread never acknowledges: the request stays pending.
            handler.RequestPause("test", _ => throw new InvalidOperationException("test"));
            handler.RequestPause("test", acknowledged => {
                secondCalls++;
                secondResult = acknowledged;
            });

            // Each completion is a separate queued notification: the throw must not suppress
            // the second callback or the Resumed transition behind them.
            Assert.Throws<InvalidOperationException>(() => handler.Resume());

            secondCalls.Should().Be(1);
            secondResult.Should().BeFalse();
            resumedFired.Should().BeTrue();
        } finally {
            handler.EndExecution();
        }
    }

    [Fact]
    public async Task Resume_FromOtherThread_NotBlockedByInFlightNotification() {
        using PauseHandler handler = new(NullLogger.Instance);
        using ManualResetEventSlim subscriberEntered = new(false);
        using ManualResetEventSlim releaseSubscriber = new(false);
        handler.Pausing += () => {
            subscriberEntered.Set();
            releaseSubscriber.Wait(GuardTimeout, TestContext.Current.CancellationToken);
        };
        Task requester = Task.Run(() => handler.RequestPause(), TestContext.Current.CancellationToken);
        subscriberEntered.Wait(GuardTimeout, TestContext.Current.CancellationToken).Should().BeTrue("the Pausing notification must be in flight");

        // Notifications are not invoked under the pause lock, so a resume from another
        // thread completes even while the Pausing subscriber is still blocked. A blocking
        // implementation would trip the guard timeout here.
        await Task.Run(() => handler.Resume(), TestContext.Current.CancellationToken).WaitAsync(GuardTimeout, TestContext.Current.CancellationToken);

        releaseSubscriber.Set();
        await requester.WaitAsync(GuardTimeout, TestContext.Current.CancellationToken);
        handler.IsPauseRequested.Should().BeFalse("the resume superseded the request before publication");
    }
}
