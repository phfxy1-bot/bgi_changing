using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.GameTask.AutoSkip;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.IntelligentTask.Model;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service.Interface;

namespace BetterGenshinImpact.GameTask.IntelligentTask.Skills;

/// <summary>
/// 复用现有自动剧情触发器推进当前对话，不为非对话帧补充黑屏识别或输入。
/// </summary>
public sealed class AutoDialogueSkill
{
    private static readonly TimeSpan CaptureInterval = TimeSpan.FromMilliseconds(200);

    private readonly IConfigService _configService;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _executionLock = new(1, 1);

    public AutoDialogueSkill(IConfigService configService, TimeProvider timeProvider)
    {
        _configService = configService;
        _timeProvider = timeProvider;
    }

    public Task<SkillResult> ExecuteAsync(GameRuntime runtime, TimeSpan timeout,
        IntelligentTaskLease lease, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(lease);
        AutoSkipTrigger? trigger = null;
        return ExecuteAsync(
            token => Task.Run(() => CaptureAndAdvance(runtime, trigger!, token), token),
            timeout,
            lease,
            cancellationToken,
            enable: () =>
            {
                trigger = new AutoSkipTrigger(runtime, _configService.Get());
                trigger.OnEnabled(null);
            },
            disable: () => trigger?.OnDisabled(),
            releaseAll: InputHub.ReleaseAll);
    }

    /// <summary>
    /// 虚拟帧入口供单元测试替换截图和触发器，返回值为当前帧是否仍处于对话中。
    /// 清理委托同样可替换，测试无需构造 GameRuntime 或访问真实输入后端。
    /// </summary>
    internal async Task<SkillResult> ExecuteAsync(Func<CancellationToken, Task<bool>> processFrame,
        TimeSpan timeout, IntelligentTaskLease lease, CancellationToken cancellationToken = default,
        Action? enable = null, Action? disable = null, Action? releaseAll = null)
    {
        ArgumentNullException.ThrowIfNull(processFrame);
        ArgumentNullException.ThrowIfNull(lease);
        var startedAtUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        if (!_executionLock.Wait(0))
        {
            return CreateResult("failed", "skill-already-running", "skill already running", startedAtUtc);
        }

        try
        {
            using var timeoutSource = new CancellationTokenSource(timeout, _timeProvider);
            using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,
                lease.CancellationToken, timeoutSource.Token);
            var status = "failed";
            var reasonCode = "exception";
            string? reason = "skill did not produce a result";
            var cleanupErrors = new List<string>();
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
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return CreateResult("cancelled", "cancelled", "external cancellation", startedAtUtc);
            }
            catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
            {
                return CreateResult("timeout", "timeout", "dialogue timeout", startedAtUtc);
            }
            catch (OperationCanceledException) when (lease.CancellationToken.IsCancellationRequested)
            {
                return CreateResult("cancelled", "lease-cancelled", "lease cancellation", startedAtUtc);
            }

            using (execution)
            {
                try
                {
                    enable?.Invoke();
                    var dialogueStarted = false;
                    while (true)
                    {
                        linkedSource.Token.ThrowIfCancellationRequested();
                        if (!await processFrame(linkedSource.Token).ConfigureAwait(false))
                        {
                            status = "succeeded";
                            reasonCode = dialogueStarted ? "dialogue-ended" : "dialogue-not-active";
                            reason = dialogueStarted ? "dialogue ended" : "dialogue is not active";
                            break;
                        }

                        dialogueStarted = true;
                        await Task.Delay(CaptureInterval, _timeProvider, linkedSource.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    status = "cancelled";
                    reasonCode = "cancelled";
                    reason = "external cancellation";
                }
                catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
                {
                    status = "timeout";
                    reasonCode = "timeout";
                    reason = "dialogue timeout";
                }
                catch (OperationCanceledException) when (lease.CancellationToken.IsCancellationRequested)
                {
                    status = "cancelled";
                    reasonCode = "lease-cancelled";
                    reason = "lease cancellation";
                }
                catch (Exception exception)
                {
                    status = "failed";
                    reasonCode = "exception";
                    reason = exception.GetType().Name;
                }
                finally
                {
                    try
                    {
                        disable?.Invoke();
                    }
                    catch (Exception exception)
                    {
                        cleanupErrors.Add($"OnDisabled={exception.GetType().Name}: {exception.Message}");
                    }

                    try
                    {
                        releaseAll?.Invoke();
                    }
                    catch (Exception exception)
                    {
                        cleanupErrors.Add($"ReleaseAll={exception.GetType().Name}: {exception.Message}");
                    }
                }
            }

            if (cleanupErrors.Count > 0)
            {
                if (status == "succeeded")
                {
                    status = "failed";
                    reasonCode = "cleanup-failed";
                }

                var cleanupReason = "cleanup: " + string.Join(", ", cleanupErrors);
                reason = string.IsNullOrWhiteSpace(reason) ? cleanupReason : reason + "; " + cleanupReason;
            }

            return CreateResult(status, reasonCode, reason, startedAtUtc);
        }
        finally
        {
            _executionLock.Release();
        }
    }

    private static bool CaptureAndAdvance(GameRuntime runtime, AutoSkipTrigger trigger,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var content = new CaptureContent(runtime.CaptureToRectArea());
        cancellationToken.ThrowIfCancellationRequested();
        var isInDialogue = content.CurrentGameUiCategory == GameUiCategory.Talk
                           || Bv.IsInTalkUi(content.CaptureRectArea);
        if (!isInDialogue)
        {
            return false;
        }

        // 避免 AutoSkipTrigger 对已确认的对话帧再次走非对话/黑屏分支。
        content.CurrentGameUiCategory = GameUiCategory.Talk;
        trigger.OnCapture(content);
        return true;
    }

    private SkillResult CreateResult(string status, string reasonCode, string? reason,
        DateTimeOffset startedAtUtc)
    {
        return new SkillResult
        {
            SkillName = "auto_dialogue",
            Status = status,
            ReasonCode = reasonCode,
            Reason = reason,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = _timeProvider.GetUtcNow().ToUniversalTime()
        };
    }
}
