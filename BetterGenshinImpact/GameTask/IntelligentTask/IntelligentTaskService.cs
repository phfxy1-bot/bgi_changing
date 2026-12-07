using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.IntelligentTask.Model;
using BetterGenshinImpact.GameTask.Runtime;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.GameTask.IntelligentTask;

public sealed class IntelligentTaskService : IDisposable
{
    private static readonly TimeSpan ObservationInterval = TimeSpan.FromSeconds(1);

    private readonly object _sync = new();
    private readonly GameRuntimeService _runtimeService;
    private readonly ObservationBuilder _builder;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<IntelligentTaskService> _logger;
    private CancellationTokenSource? _lifetime;
    private EpisodeRecorder? _recorder;
    private Task? _loop;
    private int _generation;

    public IntelligentTaskService(GameRuntimeService runtimeService, ObservationBuilder builder, TimeProvider timeProvider,
        ILogger<IntelligentTaskService> logger)
    {
        _runtimeService = runtimeService;
        _builder = builder;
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

    public Task StartAsync()
    {
        lock (_sync)
        {
            if (_loop is not null)
            {
                throw new InvalidOperationException("智能任务观察已在运行");
            }

            if (_runtimeService.Current is null)
            {
                throw new InvalidOperationException("请先在“启动”页启动游戏截图，再开始观察");
            }

            var generation = ++_generation;
            var episodeId = $"{_timeProvider.GetUtcNow().ToUniversalTime():yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
            var recorder = new EpisodeRecorder(Global.Absolute(@"User\IntelligentTask\Episodes"), episodeId, _timeProvider);
            _recorder = recorder;
            _lifetime = new CancellationTokenSource();
            _loop = RunAsync(recorder, episodeId, generation, _lifetime.Token);
            StatusChanged?.Invoke($"正在观察 · Episode {episodeId}");
            return Task.CompletedTask;
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? lifetime;
        Task? loop;
        lock (_sync)
        {
            lifetime = _lifetime;
            loop = _loop;
        }

        if (loop is null)
        {
            return;
        }

        lifetime?.Cancel();
        await loop.ConfigureAwait(false);
    }

    private async Task RunAsync(EpisodeRecorder recorder, string episodeId, int generation, CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(ObservationInterval, _timeProvider);
            while (true)
            {
                await ObserveOnceAsync(recorder, episodeId, generation, cancellationToken).ConfigureAwait(false);
                if (!await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 正常停止：先退出循环，再在 finally 完整释放记录器。
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "智能任务观察循环异常");
            StatusChanged?.Invoke("观察循环异常：" + exception.Message);
        }
        finally
        {
            await recorder.DisposeAsync().ConfigureAwait(false);
            lock (_sync)
            {
                if (ReferenceEquals(_recorder, recorder))
                {
                    _recorder = null;
                    _lifetime?.Dispose();
                    _lifetime = null;
                    _loop = null;
                }
            }

            StatusChanged?.Invoke("观察已停止，未停止游戏截图");
        }
    }

    private async Task ObserveOnceAsync(EpisodeRecorder recorder, string episodeId, int generation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var runtime = _runtimeService.Current;
        if (runtime is null)
        {
            StatusChanged?.Invoke("游戏截图已停止；请从“启动”页重新启动");
            return;
        }

        Observation observation;
        try
        {
            observation = await Task.Run(
                () => _builder.Build(runtime.Capture, episodeId, generation, 0, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "智能任务单轮截图或观测异常");
            StatusChanged?.Invoke("本轮观测失败：" + exception.Message);
            return;
        }

        await recorder.AppendObservationAsync(observation, cancellationToken).ConfigureAwait(false);
        ObservationReady?.Invoke(observation);
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
        GC.SuppressFinalize(this);
    }
}
