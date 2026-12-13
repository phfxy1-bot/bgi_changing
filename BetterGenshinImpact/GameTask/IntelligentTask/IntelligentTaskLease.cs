using System;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.IntelligentTask;

/// <summary>
/// 控制一代智能任务的决策与在途取消；停止时依次吊销新决策、取消在途操作并完成释放。
/// </summary>
public sealed class IntelligentTaskLease : IDisposable
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime;
    private readonly SemaphoreSlim _executionGate = new(1, 1);
    private IntelligentTaskLeaseState _state = IntelligentTaskLeaseState.Active;
    private bool _cancelRequested;
    private bool _cancelExecuting;

    public IntelligentTaskLease(string owner, int generation, DateTimeOffset expiresAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentOutOfRangeException.ThrowIfNegative(generation);

        Owner = owner;
        Generation = generation;
        ExpiresAtUtc = expiresAtUtc.ToUniversalTime();
        _lifetime = new CancellationTokenSource();
        CancellationToken = _lifetime.Token;
    }

    public string Owner { get; }

    public int Generation { get; }

    public DateTimeOffset ExpiresAtUtc { get; }

    public CancellationToken CancellationToken { get; }

    public IntelligentTaskLeaseState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    /// <summary>
    /// 只有同 owner、同 generation、未过期且处于 Active 的租约才允许产生新决策。
    /// </summary>
    public bool IsUsable(string owner, int generation, DateTimeOffset utcNow)
    {
        lock (_sync)
        {
            return _state == IntelligentTaskLeaseState.Active
                && generation == Generation
                && string.Equals(owner, Owner, StringComparison.Ordinal)
                && utcNow.ToUniversalTime() < ExpiresAtUtc;
        }
    }

    /// <summary>
    /// 串行获取同一租约下的技能执行权。等待或获取后校验失败时不会遗留信号量占用。
    /// </summary>
    public async Task<IDisposable> AcquireExecutionAsync(Func<DateTimeOffset> utcNowProvider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utcNowProvider);
        cancellationToken.ThrowIfCancellationRequested();
        CancellationToken.ThrowIfCancellationRequested();
        ThrowIfExecutionUnavailable(utcNowProvider().ToUniversalTime());

        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, CancellationToken);
        var acquired = false;
        try
        {
            await _executionGate.WaitAsync(linkedSource.Token).ConfigureAwait(false);
            acquired = true;

            // 等待期间可能发生停止或过期，取得执行权后必须使用最新时间再次校验。
            cancellationToken.ThrowIfCancellationRequested();
            CancellationToken.ThrowIfCancellationRequested();
            ThrowIfExecutionUnavailable(utcNowProvider().ToUniversalTime());
            return new ExecutionScope(_executionGate);
        }
        catch
        {
            if (acquired)
            {
                _executionGate.Release();
            }

            throw;
        }
    }

    private void ThrowIfExecutionUnavailable(DateTimeOffset utcNow)
    {
        lock (_sync)
        {
            if (_state != IntelligentTaskLeaseState.Active || utcNow.ToUniversalTime() >= ExpiresAtUtc)
            {
                throw new InvalidOperationException("智能任务租约未激活或已过期");
            }
        }
    }

    /// <summary>
    /// 永久阻止该租约产生新决策；重复调用不恢复或改变既有终止状态。
    /// </summary>
    public void RevokeNewDecisions()
    {
        lock (_sync)
        {
            if (_state == IntelligentTaskLeaseState.Active)
            {
                _state = IntelligentTaskLeaseState.Revoking;
            }
        }
    }

    /// <summary>
    /// 先吊销新决策，再取消在途操作使用的租约令牌。
    /// </summary>
    public void CancelInFlight()
    {
        lock (_sync)
        {
            if (_state == IntelligentTaskLeaseState.Completed || _cancelRequested)
            {
                return;
            }

            _state = IntelligentTaskLeaseState.Revoking;
            _cancelRequested = true;
            _cancelExecuting = true;
        }

        try
        {
            _lifetime.Cancel();
        }
        finally
        {
            bool disposeLifetime;
            lock (_sync)
            {
                _cancelExecuting = false;
                disposeLifetime = _state == IntelligentTaskLeaseState.Completed;
            }

            if (disposeLifetime)
            {
                _lifetime.Dispose();
            }
        }
    }

    /// <summary>
    /// 将租约标记为完成并释放取消源；在途取消应由 CancelInFlight 先行发起。
    /// </summary>
    public void Complete()
    {
        bool disposeLifetime;
        lock (_sync)
        {
            if (_state == IntelligentTaskLeaseState.Completed)
            {
                return;
            }

            _state = IntelligentTaskLeaseState.Completed;
            disposeLifetime = !_cancelExecuting;
        }

        if (disposeLifetime)
        {
            _lifetime.Dispose();
        }
    }

    public void Dispose()
    {
        Complete();
        GC.SuppressFinalize(this);
    }

    private sealed class ExecutionScope : IDisposable
    {
        private SemaphoreSlim? _executionGate;

        public ExecutionScope(SemaphoreSlim executionGate)
        {
            _executionGate = executionGate;
        }

        public void Dispose()
        {
            // SemaphoreSlim 不随租约提前 Dispose，保证迟到的收尾释放始终安全且幂等。
            Interlocked.Exchange(ref _executionGate, null)?.Release();
        }
    }
}

public enum IntelligentTaskLeaseState
{
    Active,
    Revoking,
    Completed
}
