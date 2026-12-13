using BetterGenshinImpact.GameTask.IntelligentTask;
using Microsoft.Extensions.Time.Testing;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.IntelligentTaskTests;

public sealed class IntelligentTaskLeaseTests
{
    private static readonly TimeSpan WaitGuard = TimeSpan.FromSeconds(5);
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IsUsableRequiresMatchingOwnerGenerationAndUnexpiredActiveLease()
    {
        var expiresAt = Now.AddMinutes(1).ToOffset(TimeSpan.FromHours(8));
        using var lease = new IntelligentTaskLease("owner-a", 3, expiresAt);

        Assert.Equal("owner-a", lease.Owner);
        Assert.Equal(3, lease.Generation);
        Assert.Equal(expiresAt.ToUniversalTime(), lease.ExpiresAtUtc);
        Assert.Equal(IntelligentTaskLeaseState.Active, lease.State);
        Assert.True(lease.IsUsable("owner-a", 3, expiresAt.ToUniversalTime().AddTicks(-1)));
        Assert.False(lease.IsUsable("owner-b", 3, Now));
        Assert.False(lease.IsUsable("OWNER-A", 3, Now));
        Assert.False(lease.IsUsable("owner-a", 2, Now));
        Assert.False(lease.IsUsable("owner-a", 4, Now));
        Assert.False(lease.IsUsable("owner-a", 3, lease.ExpiresAtUtc));
        Assert.False(lease.IsUsable("owner-a", 3, lease.ExpiresAtUtc.AddTicks(1)));
    }

    [Fact]
    public void RevokeNewDecisionsBlocksUseWithoutCancellingToken()
    {
        using var lease = new IntelligentTaskLease("owner-a", 1, Now.AddMinutes(1));

        lease.RevokeNewDecisions();
        lease.RevokeNewDecisions();

        Assert.Equal(IntelligentTaskLeaseState.Revoking, lease.State);
        Assert.False(lease.IsUsable("owner-a", 1, Now));
        Assert.False(lease.CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public void CancelInFlightRevokesBeforeCancellingAndCanBeRepeated()
    {
        using var lease = new IntelligentTaskLease("owner-a", 1, Now.AddMinutes(1));
        var callbackState = IntelligentTaskLeaseState.Active;
        using var registration = lease.CancellationToken.Register(() => callbackState = lease.State);

        lease.CancelInFlight();
        lease.CancelInFlight();

        Assert.Equal(IntelligentTaskLeaseState.Revoking, callbackState);
        Assert.Equal(IntelligentTaskLeaseState.Revoking, lease.State);
        Assert.True(lease.CancellationToken.IsCancellationRequested);
        Assert.False(lease.IsUsable("owner-a", 1, Now));

        lease.Complete();
        lease.Complete();
        lease.Dispose();
        Assert.Equal(IntelligentTaskLeaseState.Completed, lease.State);
    }

    [Fact]
    public void CompleteAndDisposeAreIdempotentAndPreventFurtherUseOrCancellation()
    {
        var lease = new IntelligentTaskLease("owner-a", 1, Now.AddMinutes(1));

        lease.Complete();
        lease.Complete();
        lease.Dispose();
        lease.Dispose();
        lease.CancelInFlight();
        lease.RevokeNewDecisions();

        Assert.Equal(IntelligentTaskLeaseState.Completed, lease.State);
        Assert.False(lease.IsUsable("owner-a", 1, Now));
        Assert.False(lease.CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task AcquireExecutionAsyncSerializesTwoExecutionsUnderSameLease()
    {
        using var lease = new IntelligentTaskLease("owner-a", 1, Now.AddMinutes(1));
        var sync = new object();
        var active = 0;
        var maxActive = 0;
        var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task ExecuteAsync(TaskCompletionSource<bool> started, Task release)
        {
            using var execution = await lease.AcquireExecutionAsync(() => Now);
            lock (sync)
            {
                active++;
                maxActive = Math.Max(maxActive, active);
            }

            started.SetResult(true);
            await release;
            lock (sync)
            {
                active--;
            }
        }

        var first = ExecuteAsync(firstStarted, releaseFirst.Task);
        await firstStarted.Task.WaitAsync(WaitGuard);
        var second = ExecuteAsync(secondStarted, Task.CompletedTask);
        releaseFirst.SetResult(true);
        await Task.WhenAll(first, second).WaitAsync(WaitGuard);

        Assert.Equal(1, maxActive);
        Assert.Equal(0, active);
        Assert.True(secondStarted.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task AcquireExecutionAsyncRejectsQueuedExecutionWhenLeaseExpiresWhileWaiting()
    {
        var time = new FakeTimeProvider(Now);
        using var lease = new IntelligentTaskLease("owner-a", 1, time.GetUtcNow().AddMinutes(1));
        using var firstExecution = await lease.AcquireExecutionAsync(() => time.GetUtcNow());
        var secondExecuted = false;

        async Task SecondExecutionAsync()
        {
            using var execution = await lease.AcquireExecutionAsync(() => time.GetUtcNow());
            secondExecuted = true;
        }

        var second = SecondExecutionAsync();
        Assert.False(second.IsCompleted);
        time.Advance(TimeSpan.FromMinutes(2));
        firstExecution.Dispose();

        await Assert.ThrowsAsync<InvalidOperationException>(() => second.WaitAsync(WaitGuard));
        Assert.False(secondExecuted);
    }

    [Fact]
    public async Task ConcurrentCancelInFlightAndCompleteDoNotThrowObjectDisposedException()
    {
        for (var iteration = 0; iteration < 32; iteration++)
        {
            using var lease = new IntelligentTaskLease("owner-a", iteration, Now.AddMinutes(1));
            using var start = new ManualResetEventSlim(false);
            var cancel = Task.Run(() =>
            {
                start.Wait();
                lease.CancelInFlight();
            });
            var complete = Task.Run(() =>
            {
                start.Wait();
                lease.Complete();
            });

            start.Set();
            await Task.WhenAll(cancel, complete).WaitAsync(WaitGuard);

            Assert.Equal(IntelligentTaskLeaseState.Completed, lease.State);
            lease.Complete();
            lease.CancelInFlight();
        }
    }
}
