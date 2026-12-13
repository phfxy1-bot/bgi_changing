using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.IntelligentTask.Model;
using BetterGenshinImpact.GameTask.Runtime;

namespace BetterGenshinImpact.GameTask.IntelligentTask.Skills;

/// <summary>
/// 执行一次只读观测，不持有或调用任何输入能力。
/// </summary>
public sealed class WaitObserveSkill
{
    private readonly ObservationBuilder _builder;
    private readonly TimeProvider _timeProvider;

    public WaitObserveSkill(ObservationBuilder builder, TimeProvider timeProvider)
    {
        _builder = builder;
        _timeProvider = timeProvider;
    }

    public Task<WaitObserveResult> ExecuteAsync(GameRuntime runtime, string episodeId, int generation,
        TimeSpan timeout, IntelligentTaskLease lease, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(lease);
        return ExecuteAsync(
            token => _builder.Build(runtime.Capture, episodeId, generation, 0, token),
            timeout,
            lease,
            cancellationToken);
    }

    /// <summary>
    /// 纯委托入口供单元测试替换观测，避免构造真实运行环境或调用 OCR。
    /// </summary>
    internal async Task<WaitObserveResult> ExecuteAsync(Func<CancellationToken, Observation> observe,
        TimeSpan timeout, IntelligentTaskLease lease, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observe);
        ArgumentNullException.ThrowIfNull(lease);
        var startedAtUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        using var timeoutSource = new CancellationTokenSource(timeout, _timeProvider);
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,
            lease.CancellationToken, timeoutSource.Token);

        try
        {
            IDisposable execution;
            try
            {
                execution = await lease.AcquireExecutionAsync(() => _timeProvider.GetUtcNow(), linkedSource.Token)
                    .ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                return CreateResult("failed", "lease-unavailable", "lease is not active or expired", startedAtUtc);
            }

            using (execution)
            {
                // 每轮只构建一次，截图、编码和 OCR 均不占用调用线程。
                var observation = await Task.Run(() => observe(linkedSource.Token), linkedSource.Token)
                    .ConfigureAwait(false);
                var succeeded = observation.Status is "ok" or "empty" or "fallback" or "insufficient_evidence";
                var reasonCode = succeeded
                    ? observation.Status
                    : observation.Status == "error" ? "observation-error" : "unexpected-observation-status";
                var reason = observation.Status == "error" && !string.IsNullOrWhiteSpace(observation.Error)
                    ? observation.Error
                    : observation.Reason;
                return CreateResult(succeeded ? "succeeded" : "failed", reasonCode, reason, startedAtUtc, observation);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return CreateResult("cancelled", "cancelled", "external cancellation", startedAtUtc);
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
        {
            return CreateResult("timeout", "timeout", "observation timeout", startedAtUtc);
        }
        catch (OperationCanceledException) when (lease.CancellationToken.IsCancellationRequested)
        {
            return CreateResult("cancelled", "lease-cancelled", "lease cancellation", startedAtUtc);
        }
        catch (Exception exception)
        {
            return CreateResult("failed", "observation-exception", exception.GetType().Name, startedAtUtc);
        }
    }

    private WaitObserveResult CreateResult(string status, string reasonCode, string? reason,
        DateTimeOffset startedAtUtc, Observation? observation = null)
    {
        return new WaitObserveResult(new SkillResult
        {
            SkillName = "wait_observe",
            Status = status,
            ReasonCode = reasonCode,
            Reason = reason,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = _timeProvider.GetUtcNow().ToUniversalTime(),
            NextObservationId = observation?.ObservationId
        }, observation);
    }
}

public sealed record WaitObserveResult(SkillResult SkillResult, Observation? Observation);
