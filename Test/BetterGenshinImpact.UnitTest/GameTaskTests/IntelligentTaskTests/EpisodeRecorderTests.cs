using System.Text.Json;
using BetterGenshinImpact.GameTask.IntelligentTask;
using BetterGenshinImpact.GameTask.IntelligentTask.Model;
using Microsoft.Extensions.Time.Testing;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.IntelligentTaskTests;

public sealed class EpisodeRecorderTests
{
    [Fact]
    public async Task ConcurrentAppendsAreSerializedFlushedAndAssignedContiguousSequences()
    {
        using var directory = new IntelligentTaskTestDirectory();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero));
        await using var recorder = new EpisodeRecorder(directory.Path, "episode-test", time);
        var tasks = Enumerable.Range(0, 24).Select(index => recorder.AppendObservationAsync(new Observation
        {
            EpisodeId = "episode-test",
            ObservedAtUtc = time.GetUtcNow(),
            Status = "ok",
            Reason = $"sample-{index}"
        })).ToArray();

        var events = await Task.WhenAll(tasks);
        var lines = ReadAllLinesShared(recorder.FilePath);
        Assert.Equal(24, lines.Length);
        Assert.Equal(Enumerable.Range(1, 24).Select(value => (long)value), events.Select(value => value.Sequence).Order());
        foreach (var line in lines)
        {
            using var document = JsonDocument.Parse(line);
            Assert.Equal("observation", document.RootElement.GetProperty("event_type").GetString());
            Assert.Equal(document.RootElement.GetProperty("sequence").GetInt64(),
                document.RootElement.GetProperty("observation").GetProperty("sequence").GetInt64());
        }

        await recorder.DisposeAsync();
        await recorder.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => recorder.AppendObservationAsync(new Observation()));
    }

    [Fact]
    public async Task CancellationBeforeWriteDoesNotCreatePartialLine()
    {
        using var directory = new IntelligentTaskTestDirectory();
        await using var recorder = new EpisodeRecorder(directory.Path, "episode-test", new FakeTimeProvider());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            recorder.AppendObservationAsync(new Observation { EpisodeId = "episode-test" }, cancellation.Token));
        await recorder.DisposeAsync();

        Assert.Equal(string.Empty, File.ReadAllText(recorder.FilePath));
    }

    [Fact]
    public async Task AbsoluteOrParentFramePathsAreRejected()
    {
        using var directory = new IntelligentTaskTestDirectory();
        await using var recorder = new EpisodeRecorder(directory.Path, "episode-test", new FakeTimeProvider());
        await Assert.ThrowsAsync<ArgumentException>(() => recorder.AppendObservationAsync(new Observation
        {
            FramePath = Path.GetFullPath("frame.png")
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => recorder.AppendObservationAsync(new Observation
        {
            FramePath = "../frame.png"
        }));
        await recorder.DisposeAsync();
    }
    private static string[] ReadAllLinesShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return lines.ToArray();
    }
}

internal sealed class IntelligentTaskTestDirectory : IDisposable
{
    public IntelligentTaskTestDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bgi-intelligent-task-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
