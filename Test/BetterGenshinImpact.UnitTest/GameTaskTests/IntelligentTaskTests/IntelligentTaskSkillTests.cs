using BetterGenshinImpact.GameTask.IntelligentTask;
using BetterGenshinImpact.GameTask.IntelligentTask.Model;
using BetterGenshinImpact.GameTask.IntelligentTask.Skills;
using Microsoft.Extensions.Time.Testing;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.IntelligentTaskTests;

public sealed class IntelligentTaskSkillTests
{
    private static readonly TimeSpan WaitGuard = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CaptureInterval = TimeSpan.FromMilliseconds(200);
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 16, 0, 0, TimeSpan.FromHours(8));

    [Theory]
    [InlineData("ok")]
    [InlineData("empty")]
    [InlineData("fallback")]
    [InlineData("insufficient_evidence")]
    public async Task WaitObserveAcceptedStatusesReturnSucceededAndNextObservationId(string observationStatus)
    {
        var time = new FakeTimeProvider(Now);
        var skill = new WaitObserveSkill(null!, time);
        using var lease = NewLease();
        var observation = new Observation
        {
            ObservationId = $"obs-{observationStatus}",
            Status = observationStatus,
            Reason = $"reason-{observationStatus}"
        };

        var result = await skill.ExecuteAsync(_ =>
        {
            time.Advance(TimeSpan.FromSeconds(1));
            return observation;
        }, TimeSpan.FromMinutes(1), lease);

        Assert.Same(observation, result.Observation);
        Assert.Equal("succeeded", result.SkillResult.Status);
        Assert.Equal(observationStatus, result.SkillResult.ReasonCode);
        Assert.Equal(observation.Reason, result.SkillResult.Reason);
        Assert.Equal(observation.ObservationId, result.SkillResult.NextObservationId);
        Assert.Equal(time.GetUtcNow(), result.SkillResult.EndedAtUtc);
        Assert.Equal(result.SkillResult.StartedAtUtc!.Value.AddSeconds(1), result.SkillResult.EndedAtUtc);
        AssertMetadata(result.SkillResult, "wait_observe");
    }

    [Fact]
    public async Task WaitObserveErrorReturnsFailedWithManagedError()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new WaitObserveSkill(null!, time);
        using var lease = NewLease();
        var observation = new Observation
        {
            ObservationId = "obs-error",
            Status = "error",
            Reason = "ignored-reason",
            Error = nameof(InvalidOperationException)
        };

        var result = await skill.ExecuteAsync(_ => observation, TimeSpan.FromMinutes(1), lease);

        Assert.Same(observation, result.Observation);
        Assert.Equal("failed", result.SkillResult.Status);
        Assert.Equal("observation-error", result.SkillResult.ReasonCode);
        Assert.Equal(nameof(InvalidOperationException), result.SkillResult.Reason);
        Assert.Equal(observation.ObservationId, result.SkillResult.NextObservationId);
        AssertMetadata(result.SkillResult, "wait_observe");
    }

    [Fact]
    public async Task WaitObserveObserverExceptionReturnsFailed()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new WaitObserveSkill(null!, time);
        using var lease = NewLease();

        var result = await skill.ExecuteAsync(
            _ => throw new InvalidOperationException("synthetic observer failure"), TimeSpan.FromMinutes(1), lease);

        Assert.Null(result.Observation);
        Assert.Equal("failed", result.SkillResult.Status);
        Assert.Equal("observation-exception", result.SkillResult.ReasonCode);
        Assert.Equal(nameof(InvalidOperationException), result.SkillResult.Reason);
        Assert.Null(result.SkillResult.NextObservationId);
        AssertMetadata(result.SkillResult, "wait_observe");
    }

    [Fact]
    public async Task WaitObserveExternalCancellationReturnsCancelled()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new WaitObserveSkill(null!, time);
        using var lease = NewLease();
        using var externalCancellation = new CancellationTokenSource();
        var observerStarted = NewSignal();
        var execution = skill.ExecuteAsync(token =>
        {
            observerStarted.SetResult(true);
            WaitForCancellation(token);
            return new Observation { Status = "ok" };
        }, TimeSpan.FromMinutes(1), lease, externalCancellation.Token);
        await observerStarted.Task.WaitAsync(WaitGuard);

        externalCancellation.Cancel();
        var result = await execution.WaitAsync(WaitGuard);

        Assert.Null(result.Observation);
        Assert.Equal("cancelled", result.SkillResult.Status);
        Assert.Equal("cancelled", result.SkillResult.ReasonCode);
        Assert.Equal("external cancellation", result.SkillResult.Reason);
        AssertMetadata(result.SkillResult, "wait_observe");
    }

    [Fact]
    public async Task WaitObserveLeaseCancellationReturnsLeaseCancelled()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new WaitObserveSkill(null!, time);
        using var lease = NewLease();
        var observerStarted = NewSignal();
        var execution = skill.ExecuteAsync(token =>
        {
            observerStarted.SetResult(true);
            WaitForCancellation(token);
            return new Observation { Status = "ok" };
        }, TimeSpan.FromMinutes(1), lease);
        await observerStarted.Task.WaitAsync(WaitGuard);

        lease.CancelInFlight();
        var result = await execution.WaitAsync(WaitGuard);

        Assert.Null(result.Observation);
        Assert.Equal("cancelled", result.SkillResult.Status);
        Assert.Equal("lease-cancelled", result.SkillResult.ReasonCode);
        Assert.Equal("lease cancellation", result.SkillResult.Reason);
        AssertMetadata(result.SkillResult, "wait_observe");
    }

    [Fact]
    public async Task WaitObserveFakeTimeProviderTimeoutReturnsTimeout()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new WaitObserveSkill(null!, time);
        using var lease = NewLease();
        var timeout = TimeSpan.FromSeconds(2);
        var observerStarted = NewSignal();
        var execution = skill.ExecuteAsync(token =>
        {
            observerStarted.SetResult(true);
            WaitForCancellation(token);
            return new Observation { Status = "ok" };
        }, timeout, lease);
        await observerStarted.Task.WaitAsync(WaitGuard);

        time.Advance(timeout);
        var result = await execution.WaitAsync(WaitGuard);

        Assert.Null(result.Observation);
        Assert.Equal("timeout", result.SkillResult.Status);
        Assert.Equal("timeout", result.SkillResult.ReasonCode);
        Assert.Equal("observation timeout", result.SkillResult.Reason);
        Assert.Equal(result.SkillResult.StartedAtUtc!.Value.Add(timeout), result.SkillResult.EndedAtUtc);
        AssertMetadata(result.SkillResult, "wait_observe");
    }

    [Fact]
    public async Task AutoDialogueFirstNonDialogueFrameReturnsNotActiveAndCleansUpOnce()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new AutoDialogueSkill(null!, time);
        using var lease = NewLease();
        var callbacks = new LifecycleProbe();
        var frameCalls = 0;

        var result = await skill.ExecuteAsync(_ =>
        {
            frameCalls++;
            return Task.FromResult(false);
        }, TimeSpan.FromMinutes(1), lease, enable: callbacks.Enable, disable: callbacks.Disable,
            releaseAll: callbacks.ReleaseAll);

        Assert.Equal(1, frameCalls);
        Assert.Equal("succeeded", result.Status);
        Assert.Equal("dialogue-not-active", result.ReasonCode);
        Assert.Equal("dialogue is not active", result.Reason);
        callbacks.AssertCalledOnce();
        AssertMetadata(result, "auto_dialogue");
    }

    [Fact]
    public async Task AutoDialogueProcessesFramesInOrderAndReturnsDialogueEnded()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new AutoDialogueSkill(null!, time);
        using var lease = NewLease();
        var callbacks = new LifecycleProbe();
        var responses = new[] { true, true, false };
        var frameSignals = new[] { NewSignal(), NewSignal(), NewSignal() };
        var frameIndex = 0;
        var execution = skill.ExecuteAsync(_ =>
        {
            var current = frameIndex++;
            frameSignals[current].SetResult(true);
            return Task.FromResult(responses[current]);
        }, TimeSpan.FromMinutes(1), lease, enable: callbacks.Enable, disable: callbacks.Disable,
            releaseAll: callbacks.ReleaseAll);

        await frameSignals[0].Task.WaitAsync(WaitGuard);
        time.Advance(CaptureInterval);
        await frameSignals[1].Task.WaitAsync(WaitGuard);
        time.Advance(CaptureInterval);
        await frameSignals[2].Task.WaitAsync(WaitGuard);
        var result = await execution.WaitAsync(WaitGuard);

        Assert.Equal(3, frameIndex);
        Assert.Equal("succeeded", result.Status);
        Assert.Equal("dialogue-ended", result.ReasonCode);
        Assert.Equal("dialogue ended", result.Reason);
        callbacks.AssertCalledOnce();
        AssertMetadata(result, "auto_dialogue");
    }

    [Fact]
    public async Task AutoDialogueExternalCancellationReturnsCancelledAndCleansUpOnce()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new AutoDialogueSkill(null!, time);
        using var lease = NewLease();
        var callbacks = new LifecycleProbe();
        using var externalCancellation = new CancellationTokenSource();
        var frameStarted = NewSignal();
        var execution = skill.ExecuteAsync(async token =>
        {
            frameStarted.SetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return true;
        }, TimeSpan.FromMinutes(1), lease, externalCancellation.Token, callbacks.Enable, callbacks.Disable,
            callbacks.ReleaseAll);
        await frameStarted.Task.WaitAsync(WaitGuard);

        externalCancellation.Cancel();
        var result = await execution.WaitAsync(WaitGuard);

        Assert.Equal("cancelled", result.Status);
        Assert.Equal("cancelled", result.ReasonCode);
        Assert.Equal("external cancellation", result.Reason);
        callbacks.AssertCalledOnce();
        AssertMetadata(result, "auto_dialogue");
    }

    [Fact]
    public async Task AutoDialogueLeaseCancellationReturnsLeaseCancelledAndCleansUpOnce()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new AutoDialogueSkill(null!, time);
        using var lease = NewLease();
        var callbacks = new LifecycleProbe();
        var frameStarted = NewSignal();
        var execution = skill.ExecuteAsync(async token =>
        {
            frameStarted.SetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return true;
        }, TimeSpan.FromMinutes(1), lease, enable: callbacks.Enable, disable: callbacks.Disable,
            releaseAll: callbacks.ReleaseAll);
        await frameStarted.Task.WaitAsync(WaitGuard);

        lease.CancelInFlight();
        var result = await execution.WaitAsync(WaitGuard);

        Assert.Equal("cancelled", result.Status);
        Assert.Equal("lease-cancelled", result.ReasonCode);
        Assert.Equal("lease cancellation", result.Reason);
        callbacks.AssertCalledOnce();
        AssertMetadata(result, "auto_dialogue");
    }

    [Fact]
    public async Task AutoDialogueFakeTimeProviderTimeoutReturnsTimeoutAndCleansUpOnce()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new AutoDialogueSkill(null!, time);
        using var lease = NewLease();
        var callbacks = new LifecycleProbe();
        var timeout = TimeSpan.FromSeconds(2);
        var frameStarted = NewSignal();
        var execution = skill.ExecuteAsync(async token =>
        {
            frameStarted.SetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return true;
        }, timeout, lease, enable: callbacks.Enable, disable: callbacks.Disable, releaseAll: callbacks.ReleaseAll);
        await frameStarted.Task.WaitAsync(WaitGuard);

        time.Advance(timeout);
        var result = await execution.WaitAsync(WaitGuard);

        Assert.Equal("timeout", result.Status);
        Assert.Equal("timeout", result.ReasonCode);
        Assert.Equal("dialogue timeout", result.Reason);
        Assert.Equal(result.StartedAtUtc!.Value.Add(timeout), result.EndedAtUtc);
        callbacks.AssertCalledOnce();
        AssertMetadata(result, "auto_dialogue");
    }

    [Fact]
    public async Task AutoDialogueFrameExceptionReturnsFailedAndCleansUpOnce()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new AutoDialogueSkill(null!, time);
        using var lease = NewLease();
        var callbacks = new LifecycleProbe();

        var result = await skill.ExecuteAsync(
            _ => Task.FromException<bool>(new InvalidOperationException("synthetic frame failure")),
            TimeSpan.FromMinutes(1), lease, enable: callbacks.Enable, disable: callbacks.Disable,
            releaseAll: callbacks.ReleaseAll);

        Assert.Equal("failed", result.Status);
        Assert.Equal("exception", result.ReasonCode);
        Assert.Equal(nameof(InvalidOperationException), result.Reason);
        callbacks.AssertCalledOnce();
        AssertMetadata(result, "auto_dialogue");
    }

    [Fact]
    public async Task AutoDialogueSucceededMainFlowWithCleanupExceptionsReturnsCleanupFailed()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new AutoDialogueSkill(null!, time);
        using var lease = NewLease();
        var callbacks = new LifecycleProbe
        {
            DisableError = new InvalidOperationException("disable failed"),
            ReleaseAllError = new ApplicationException("release failed")
        };

        var result = await skill.ExecuteAsync(_ => Task.FromResult(false), TimeSpan.FromMinutes(1), lease,
            enable: callbacks.Enable, disable: callbacks.Disable, releaseAll: callbacks.ReleaseAll);

        Assert.Equal("failed", result.Status);
        Assert.Equal("cleanup-failed", result.ReasonCode);
        Assert.Contains("dialogue is not active", result.Reason);
        Assert.Contains("OnDisabled=InvalidOperationException", result.Reason);
        Assert.Contains("disable failed", result.Reason);
        Assert.Contains("ReleaseAll=ApplicationException", result.Reason);
        Assert.Contains("release failed", result.Reason);
        callbacks.AssertCalledOnce();
        AssertMetadata(result, "auto_dialogue");
    }

    [Fact]
    public async Task AutoDialogueEnableExceptionReturnsFailedAndStillRunsCleanupOnce()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new AutoDialogueSkill(null!, time);
        using var lease = NewLease();
        var callbacks = new LifecycleProbe { EnableError = new InvalidOperationException("enable failed") };
        var frameCalls = 0;

        var result = await skill.ExecuteAsync(_ =>
        {
            frameCalls++;
            return Task.FromResult(false);
        }, TimeSpan.FromMinutes(1), lease, enable: callbacks.Enable, disable: callbacks.Disable,
            releaseAll: callbacks.ReleaseAll);

        Assert.Equal(0, frameCalls);
        Assert.Equal("failed", result.Status);
        Assert.Equal("exception", result.ReasonCode);
        Assert.Equal(nameof(InvalidOperationException), result.Reason);
        callbacks.AssertCalledOnce();
        AssertMetadata(result, "auto_dialogue");
    }

    [Fact]
    public async Task AutoDialogueSameInstanceReentryFailsImmediatelyThenFirstExecutionCanBeCancelled()
    {
        var time = new FakeTimeProvider(Now);
        var skill = new AutoDialogueSkill(null!, time);
        using var lease = NewLease();
        var callbacks = new LifecycleProbe();
        using var externalCancellation = new CancellationTokenSource();
        var firstFrame = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstFrameStarted = NewSignal();
        var secondFrameCalls = 0;
        var firstExecution = skill.ExecuteAsync(async token =>
        {
            firstFrameStarted.SetResult(true);
            using var registration = token.Register(() => firstFrame.TrySetCanceled(token));
            return await firstFrame.Task;
        }, TimeSpan.FromMinutes(1), lease, externalCancellation.Token, callbacks.Enable, callbacks.Disable,
            callbacks.ReleaseAll);
        await firstFrameStarted.Task.WaitAsync(WaitGuard);

        var secondExecution = skill.ExecuteAsync(_ =>
        {
            secondFrameCalls++;
            return Task.FromResult(false);
        }, TimeSpan.FromMinutes(1), lease, enable: callbacks.Enable, disable: callbacks.Disable,
            releaseAll: callbacks.ReleaseAll);
        try
        {
            Assert.True(secondExecution.IsCompleted);
            var secondResult = await secondExecution.WaitAsync(WaitGuard);
            Assert.Equal("failed", secondResult.Status);
            Assert.Equal("skill-already-running", secondResult.ReasonCode);
            Assert.Equal("skill already running", secondResult.Reason);
            Assert.Equal(0, secondFrameCalls);
            AssertMetadata(secondResult, "auto_dialogue");
        }
        finally
        {
            externalCancellation.Cancel();
        }

        var firstResult = await firstExecution.WaitAsync(WaitGuard);
        Assert.Equal("cancelled", firstResult.Status);
        Assert.Equal("cancelled", firstResult.ReasonCode);
        callbacks.AssertCalledOnce();
        AssertMetadata(firstResult, "auto_dialogue");
    }

    private static IntelligentTaskLease NewLease() =>
        new("skill-test", 1, Now.AddHours(1));

    private static void WaitForCancellation(CancellationToken token)
    {
        if (!token.WaitHandle.WaitOne(WaitGuard))
        {
            throw new TimeoutException("The test observation was not cancelled before the wait guard expired.");
        }

        token.ThrowIfCancellationRequested();
    }

    private static TaskCompletionSource<bool> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void AssertMetadata(SkillResult result, string skillName)
    {
        Assert.Equal(skillName, result.SkillName);
        Assert.True(Guid.TryParseExact(result.SkillResultId, "N", out _));
        Assert.NotNull(result.StartedAtUtc);
        Assert.NotNull(result.EndedAtUtc);
        Assert.Equal(TimeSpan.Zero, result.StartedAtUtc.Value.Offset);
        Assert.Equal(TimeSpan.Zero, result.EndedAtUtc.Value.Offset);
        Assert.True(result.EndedAtUtc.Value >= result.StartedAtUtc.Value);
    }

    private sealed class LifecycleProbe
    {
        public Exception? EnableError { get; init; }
        public Exception? DisableError { get; init; }
        public Exception? ReleaseAllError { get; init; }
        public int EnableCount { get; private set; }
        public int DisableCount { get; private set; }
        public int ReleaseAllCount { get; private set; }

        public void Enable()
        {
            EnableCount++;
            if (EnableError is not null) throw EnableError;
        }

        public void Disable()
        {
            DisableCount++;
            if (DisableError is not null) throw DisableError;
        }

        public void ReleaseAll()
        {
            ReleaseAllCount++;
            if (ReleaseAllError is not null) throw ReleaseAllError;
        }

        public void AssertCalledOnce()
        {
            Assert.Equal(1, EnableCount);
            Assert.Equal(1, DisableCount);
            Assert.Equal(1, ReleaseAllCount);
        }
    }
}
