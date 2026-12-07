using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.IntelligentTask.Model;

namespace BetterGenshinImpact.GameTask.IntelligentTask;

public sealed class EpisodeRecorder : IAsyncDisposable
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly object _disposeSync = new();
    private readonly TimeProvider _timeProvider;
    private readonly StreamWriter _writer;
    private Task? _disposeTask;
    private long _sequence;
    private bool _disposed;

    public EpisodeRecorder(string rootDirectory, string episodeId, TimeProvider timeProvider)
    {
        if (string.IsNullOrWhiteSpace(episodeId) || Path.GetFileName(episodeId) != episodeId)
        {
            throw new ArgumentException("Episode ID 必须是单个目录名", nameof(episodeId));
        }

        EpisodeId = episodeId;
        _timeProvider = timeProvider;
        EpisodeDirectory = Path.Combine(rootDirectory, episodeId);
        Directory.CreateDirectory(EpisodeDirectory);
        FilePath = Path.Combine(EpisodeDirectory, "events.jsonl");
        var stream = new FileStream(FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.Asynchronous);
        _writer = new StreamWriter(stream, new UTF8Encoding(false));
    }

    public string EpisodeId { get; }
    public string EpisodeDirectory { get; }
    public string FilePath { get; }

    public async Task<Episode> AppendObservationAsync(Observation observation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ValidateFramePath(observation.FramePath);
        ThrowIfDisposed();
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            var sequence = ++_sequence;
            observation.Sequence = sequence;
            var episode = new Episode
            {
                EpisodeId = EpisodeId,
                Sequence = sequence,
                OccurredAtUtc = _timeProvider.GetUtcNow().ToUniversalTime(),
                EventType = "observation",
                Observation = observation
            };
            var json = JsonSerializer.Serialize(episode, JsonOptions);
            // 写入和 Flush 开始后不可取消，保证每行都是完整 JSON。
            await _writer.WriteLineAsync(json).ConfigureAwait(false);
            await _writer.FlushAsync().ConfigureAwait(false);
            return episode;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static void ValidateFramePath(string? framePath)
    {
        if (framePath is null)
        {
            return;
        }

        if (Path.IsPathRooted(framePath) || framePath.Split('/', '\\').Contains("..", StringComparer.Ordinal))
        {
            throw new ArgumentException("帧路径必须是 Episode 内的相对路径", nameof(framePath));
        }
    }

    private void ThrowIfDisposed()
    {
        lock (_disposeSync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(EpisodeRecorder));
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeSync)
        {
            _disposed = true;
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _writer.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }
}
