using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.IntelligentTask.Model;
using BetterGenshinImpact.GameTask.IntelligentTask.Skills;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.SoloTask.Execution;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.GameTask.IntelligentTask;

public sealed class IntelligentTaskService : IDisposable
{
    private static readonly TimeSpan ObservationInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ObservationTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DialogueTimeout = TimeSpan.FromSeconds(60);

    // 会话租约只约束新技能执行；到期不会主动打断已经取得执行权的在途操作。
    private static readonly TimeSpan SessionLeaseLifetime = TimeSpan.FromHours(24);

    private readonly object _sync = new();
    private readonly GameRuntimeService _runtimeService;
    private readonly WaitObserveSkill _waitObserveSkill;
    private readonly AutoDialogueSkill _autoDialogueSkill;
    private readonly TaskRunner _taskRunner;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<IntelligentTaskService> _logger;
    private CancellationTokenSource? _lifetime;
    private EpisodeRecorder? _recorder;
    private IntelligentTaskLease? _lease;
    private Task? _loop;
    private CancellationTokenSource? _dialogueLifetime;
    private IntelligentTaskLease? _dialogueLease;
    private Task? _dialogueLoop;
    private int _generation;

    public IntelligentTaskService(GameRuntimeService runtimeService, WaitObserveSkill waitObserveSkill,
        AutoDialogueSkill autoDialogueSkill, TaskRunner taskRunner,
        TimeProvider timeProvider, ILogger<IntelligentTaskService> logger)
    {
        _runtimeService = runtimeService;
        _waitObserveSkill = waitObserveSkill;
        _autoDialogueSkill = autoDialogueSkill;
        _taskRunner = taskRunner;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public event Action<Observation>? ObservationReady;
    public event Action<string>? StatusChanged;

    public string CurrentEpisodeFile
    {
        get
        {
            lock (_sync)
            {
                return _recorder?.FilePath ?? string.Empty;
            }
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _loop is not null;
            }
        }
    }

    public bool IsDialogueRunning
    {
        get
        {
            lock (_sync)
            {
                return _dialogueLoop is not null;
            }
        }
    }

    public Task StartAsync()
    {
        lock (_sync)
        {
            if (_loop is not null)
            {
                throw new InvalidOperationException("智能任务观察已在运行");
            }

            if (_dialogueLoop is not null)
            {
                throw new InvalidOperationException("自动对话正在运行，请先停止自动对话");
            }

            if (_runtimeService.Current is null)
            {
                throw new InvalidOperationException("请先在“启动”页启动游戏截图，再开始观察");
            }

            var generation = ++_generation;
            var utcNow = _timeProvider.GetUtcNow().ToUniversalTime();
            var episodeId = $"{utcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
            var recorder = new EpisodeRecorder(Global.Absolute(@"User\IntelligentTask\Episodes"), episodeId, _timeProvider);
            var lifetime = new CancellationTokenSource();
            var lease = new IntelligentTaskLease(episodeId, generation, utcNow.Add(SessionLeaseLifetime));
            var startGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _recorder = recorder;
            _lifetime = lifetime;
            _lease = lease;
            _loop = RunTaskAsync(recorder, episodeId, generation, lifetime, lease, startGate.Task);

            // 先发布 _loop，再允许 RunTaskAsync 进入 finally，避免极快完成时清掉新字段值。
            startGate.SetResult(true);
            StatusChanged?.Invoke($"正在观察 · Episode {episodeId}");
            return Task.CompletedTask;
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? lifetime;
        IntelligentTaskLease? lease;
        Task? loop;
        lock (_sync)
        {
            lifetime = _lifetime;
            lease = _lease;
            loop = _loop;
        }

        if (loop is null)
        {
            return;
        }

        // 先取消租约及其在途技能，再请求 TaskRunner 停止并等待完整收尾。
        try
        {
            lease?.CancelInFlight();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "智能任务租约取消回调异常，继续停止观察");
        }

        try
        {
            lifetime?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 本轮已完成收尾，无需重复取消。
        }

        await loop.ConfigureAwait(false);
    }

    /// <summary>
    /// 人工显式执行一次自动对话，不接模型、不自动触发。返回本轮结构化技能结果。
    /// </summary>
    public Task<SkillResult?> RunAutoDialogueAsync()
    {
        lock (_sync)
        {
            if (_loop is not null)
            {
                throw new InvalidOperationException("智能任务观察正在运行，请先停止观察");
            }

            if (_dialogueLoop is not null)
            {
                throw new InvalidOperationException("自动对话已在运行");
            }

            if (_runtimeService.Current is null)
            {
                throw new InvalidOperationException("请先在“启动”页启动游戏截图，再执行自动对话");
            }

            var generation = ++_generation;
            var utcNow = _timeProvider.GetUtcNow().ToUniversalTime();
            var episodeId = $"{utcNow:yyyyMMdd-HHmmss}-dialogue-{Guid.NewGuid():N}";
            var recorder = new EpisodeRecorder(Global.Absolute(@"User\IntelligentTask\Episodes"), episodeId, _timeProvider);
            var lifetime = new CancellationTokenSource();
            var lease = new IntelligentTaskLease(episodeId, generation, utcNow.Add(SessionLeaseLifetime));
            var startGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var loop = RunAutoDialogueCoreAsync(recorder, episodeId, lifetime, lease, startGate.Task);
            _dialogueLifetime = lifetime;
            _dialogueLease = lease;
            _dialogueLoop = loop;

            // 先发布 _dialogueLoop，再允许内部任务进入 finally，避免极快完成时清掉新字段值。
            startGate.SetResult(true);
            return loop;
        }
    }

    /// <summary>
    /// 停止自动对话：先吊销租约并取消在途技能，再取消本轮令牌并等待内部任务收尾。
    /// </summary>
    public async Task StopAutoDialogueAsync()
    {
        CancellationTokenSource? lifetime;
        IntelligentTaskLease? lease;
        Task? loop;
        lock (_sync)
        {
            lifetime = _dialogueLifetime;
            lease = _dialogueLease;
            loop = _dialogueLoop;
        }

        if (loop is null)
        {
            return;
        }

        try
        {
            lease?.CancelInFlight();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "自动对话租约取消回调异常，继续停止自动对话");
        }

        try
        {
            lifetime?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 本轮已完成收尾，无需重复取消。
        }

        try
        {
            await loop.ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // 内部任务收尾释放了自身资源，停止流程仍视为完成。
        }
    }

    private async Task<SkillResult?> RunAutoDialogueCoreAsync(EpisodeRecorder recorder, string episodeId,
        CancellationTokenSource lifetime, IntelligentTaskLease lease, Task startGate)
    {
        var startedAtUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        SkillResult? skillResult = null;
        try
        {
            await startGate.ConfigureAwait(false);

            SkillResult? executedResult = null;
            var runResult = await Task.Run(() => _taskRunner.RunCurrentWithResultAsync(
                async (runtime, cancellationToken) =>
                {
                    // TaskRunner 的任一取消来源都先吊销租约，保证在途技能收到同一停止信号。
                    using var leaseCancellation = cancellationToken.Register(lease.CancelInFlight);
                    executedResult = await _autoDialogueSkill
                        .ExecuteAsync(runtime, DialogueTimeout, lease, cancellationToken).ConfigureAwait(false);
                },
                waitForMainUi: false,
                requestToken: lifetime.Token,
                taskName: "智能任务自动对话")).ConfigureAwait(false);

            // TaskRunner 未执行时仍要生成结构化结果，不能只在技能内部产生结果。
            skillResult = executedResult ?? CreateRunnerFallbackResult(
                runResult.Outcome, runResult.ErrorMessage, startedAtUtc);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "自动对话 TaskRunner 生命周期异常");
            skillResult = CreateDialogueResult("failed", "exception", exception.GetBaseException().Message, startedAtUtc);
        }
        finally
        {
            skillResult ??= CreateDialogueResult("failed", "exception", "自动对话未返回结果", startedAtUtc);

            // 记录写入失败只记日志，不掩盖技能结果。
            try
            {
                await recorder.AppendSkillResultAsync(skillResult, CancellationToken.None).ConfigureAwait(false);
                await recorder.AppendTaskResultAsync(new TaskResult
                {
                    TaskId = episodeId,
                    Status = skillResult.Status,
                    ReasonCode = skillResult.ReasonCode,
                    Reason = skillResult.Reason,
                    StartedAtUtc = skillResult.StartedAtUtc,
                    EndedAtUtc = skillResult.EndedAtUtc,
                    SkillResultIds = [skillResult.SkillResultId]
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "自动对话 Episode 记录写入失败");
            }

            try
            {
                await recorder.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "自动对话 EpisodeRecorder 释放异常");
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_dialogueLifetime, lifetime))
                    {
                        _dialogueLifetime = null;
                        _dialogueLoop = null;
                    }

                    if (ReferenceEquals(_dialogueLease, lease))
                    {
                        _dialogueLease = null;
                    }
                }

                lease.Dispose();
                lifetime.Dispose();
            }
        }

        return skillResult;
    }

    private SkillResult CreateRunnerFallbackResult(SoloTaskRunOutcome outcome, string? errorMessage,
        DateTimeOffset startedAtUtc)
    {
        var (status, reasonCode) = outcome switch
        {
            SoloTaskRunOutcome.Rejected => ("failed", "runner-rejected"),
            SoloTaskRunOutcome.Faulted => ("failed", "runner-faulted"),
            SoloTaskRunOutcome.Cancelled => ("cancelled", "runner-cancelled"),
            _ => ("failed", "runner-faulted")
        };
        var reason = string.IsNullOrWhiteSpace(errorMessage) ? "TaskRunner 未执行自动对话" : errorMessage;
        return CreateDialogueResult(status, reasonCode, reason, startedAtUtc);
    }

    private SkillResult CreateDialogueResult(string status, string reasonCode, string? reason,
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

    private async Task RunTaskAsync(EpisodeRecorder recorder, string episodeId, int generation,
        CancellationTokenSource lifetime, IntelligentTaskLease lease, Task startGate)
    {
        var finalStatus = "观察已停止，未停止游戏截图";
        try
        {
            await startGate.ConfigureAwait(false);

            // RunCurrentWithResultAsync 保留拒绝/异常结果；Task.Run 保证 UI 调用立即返回。
            var result = await Task.Run(() => _taskRunner.RunCurrentWithResultAsync(
                (runtime, cancellationToken) => RunAsync(recorder, episodeId, generation, runtime, lease, cancellationToken),
                waitForMainUi: false,
                requestToken: lifetime.Token,
                taskName: "智能任务观察")).ConfigureAwait(false);

            finalStatus = result.Outcome switch
            {
                SoloTaskRunOutcome.Rejected => "观察启动被拒绝：" +
                    (string.IsNullOrWhiteSpace(result.ErrorMessage) ? "当前实例存在正在运行中的独立任务" : result.ErrorMessage),
                SoloTaskRunOutcome.Faulted => "观察循环异常：" +
                    (string.IsNullOrWhiteSpace(result.ErrorMessage) ? "TaskRunner 执行失败" : result.ErrorMessage),
                _ => finalStatus
            };
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "智能任务 TaskRunner 生命周期异常");
            finalStatus = "观察任务异常：" + exception.GetBaseException().Message;
        }
        finally
        {
            try
            {
                await recorder.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "智能任务 EpisodeRecorder 释放异常");
                finalStatus = "观察记录器释放异常：" + exception.GetBaseException().Message;
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_recorder, recorder))
                    {
                        _recorder = null;
                        _loop = null;
                    }

                    if (ReferenceEquals(_lifetime, lifetime))
                    {
                        _lifetime = null;
                    }

                    if (ReferenceEquals(_lease, lease))
                    {
                        _lease = null;
                    }
                }

                lease.Dispose();
                lifetime.Dispose();
            }
        }

        StatusChanged?.Invoke(finalStatus);
    }

    private async Task RunAsync(EpisodeRecorder recorder, string episodeId, int generation, GameRuntime runtime,
        IntelligentTaskLease lease, CancellationToken cancellationToken)
    {
        // TaskRunner 的任一取消来源都先吊销租约，保证在途技能收到同一停止信号。
        using var leaseCancellation = cancellationToken.Register(lease.CancelInFlight);
        try
        {
            using var timer = new PeriodicTimer(ObservationInterval, _timeProvider);
            while (true)
            {
                await ObserveOnceAsync(recorder, episodeId, generation, runtime, lease, cancellationToken)
                    .ConfigureAwait(false);
                if (!await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "智能任务观察循环异常");
            throw;
        }
    }

    private async Task ObserveOnceAsync(EpisodeRecorder recorder, string episodeId, int generation, GameRuntime runtime,
        IntelligentTaskLease lease, CancellationToken cancellationToken)
    {
        var result = await _waitObserveSkill.ExecuteAsync(
            runtime, episodeId, generation, ObservationTimeout, lease, cancellationToken).ConfigureAwait(false);

        // 终态结果也必须落盘，不能使用已经取消的外部令牌跳过记录。
        if (result.Observation is not null)
        {
            await recorder.AppendObservationAsync(result.Observation, CancellationToken.None).ConfigureAwait(false);
            ObservationReady?.Invoke(result.Observation);
        }

        await recorder.AppendSkillResultAsync(result.SkillResult, CancellationToken.None).ConfigureAwait(false);
        if (result.SkillResult.Status == "failed")
        {
            StatusChanged?.Invoke("本轮观测失败：" + result.SkillResult.Reason);
        }
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
        StopAutoDialogueAsync().GetAwaiter().GetResult();
        GC.SuppressFinalize(this);
    }
}
