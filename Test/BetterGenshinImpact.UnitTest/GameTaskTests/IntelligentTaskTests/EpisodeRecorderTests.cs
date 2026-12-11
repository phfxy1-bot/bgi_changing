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
    [Fact]
    public async Task StructuredSkillTaskAndHumanEventsAreAppendedWithContiguousSequences()
    {
        using var directory = new IntelligentTaskTestDirectory();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero));
        await using var recorder = new EpisodeRecorder(directory.Path, "episode-test", time);

        await recorder.AppendSkillResultAsync(new SkillResult
        {
            Status = "succeeded",
            ReasonCode = "objective-reached",
            Reason = "到达任务区域",
            StartedAtUtc = time.GetUtcNow(),
            EndedAtUtc = time.GetUtcNow().AddSeconds(2),
            PreviousObservationId = "obs-1",
            NextObservationId = "obs-2",
            EvidencePath = "evidence/skill-0001.json",
            HumanCorrection = new HumanCorrection
            {
                CorrectedStatus = "failed",
                CorrectedAtUtc = time.GetUtcNow().AddSeconds(3),
                Note = "人工复核"
            }
        });
        await recorder.AppendTaskResultAsync(new TaskResult
        {
            TaskId = "task-1",
            Status = "handover",
            Reason = "人工接管",
            SkillResultIds = ["skill-1"]
        });
        await recorder.AppendHumanEventAsync(new HumanEvent
        {
            Kind = "takeover",
            OccurredAtUtc = time.GetUtcNow(),
            Reason = "手动停止"
        });
        await recorder.DisposeAsync();

        var lines = ReadAllLinesShared(recorder.FilePath);
        Assert.Equal(3, lines.Length);
        var eventTypes = new List<string>();
        var sequences = new List<long>();
        foreach (var line in lines)
        {
            using var document = JsonDocument.Parse(line);
            eventTypes.Add(document.RootElement.GetProperty("event_type").GetString()!);
            sequences.Add(document.RootElement.GetProperty("sequence").GetInt64());
        }

        Assert.Equal(new[] { "skill_result", "task_result", "human_event" }, eventTypes);
        Assert.Equal(new long[] { 1, 2, 3 }, sequences);

        using var skillDocument = JsonDocument.Parse(lines[0]);
        var skill = skillDocument.RootElement.GetProperty("skill_result");
        Assert.Equal("succeeded", skill.GetProperty("status").GetString());
        Assert.Equal("evidence/skill-0001.json", skill.GetProperty("evidence_path").GetString());
        Assert.Equal("failed", skill.GetProperty("human_correction").GetProperty("corrected_status").GetString());

        using var taskDocument = JsonDocument.Parse(lines[1]);
        Assert.Equal("task-1", taskDocument.RootElement.GetProperty("task_result").GetProperty("task_id").GetString());

        using var humanDocument = JsonDocument.Parse(lines[2]);
        Assert.Equal("takeover", humanDocument.RootElement.GetProperty("human_event").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task AbsoluteOrParentEvidencePathsAreRejected()
    {
        using var directory = new IntelligentTaskTestDirectory();
        await using var recorder = new EpisodeRecorder(directory.Path, "episode-test", new FakeTimeProvider());
        await Assert.ThrowsAsync<ArgumentException>(() => recorder.AppendSkillResultAsync(new SkillResult
        {
            Status = "failed",
            EvidencePath = Path.GetFullPath("evidence.json")
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => recorder.AppendSkillResultAsync(new SkillResult
        {
            Status = "failed",
            EvidencePath = "../evidence.json"
        }));
        await recorder.DisposeAsync();
    }

    [Fact]
    public void ReplayReadsOldAndUnknownEventsAndSkipsBrokenLines()
    {
        using var directory = new IntelligentTaskTestDirectory();
        var path = Path.Combine(directory.Path, "events.jsonl");
        File.WriteAllLines(path,
        [
            """{"schema_version":"1","event_id":"a","episode_id":"episode-test","sequence":1,"occurred_at_utc":"2026-12-07T00:00:00+00:00","event_type":"observation","observation":{"schema_version":"1","observation_id":"obs-1","episode_id":"episode-test","generation":1,"sequence":1,"observed_at_utc":"2026-12-07T00:00:00+00:00","status":"ok","reason":"ok","in_main_ui":true}}""",
            """{"schema_version":"1","event_id":"b","episode_id":"episode-test","sequence":2,"occurred_at_utc":"2026-12-07T00:00:01+00:00","event_type":"future_event","future_payload":{"value":1}}""",
            "{ not valid json"
        ]);

        var result = EpisodeReplay.Read(path);

        Assert.Equal(2, result.Events.Count);
        Assert.Equal(1, result.SkippedLines);
        Assert.Equal("observation", result.Events[0].EventType);
        Assert.NotNull(result.Events[0].Observation);
        Assert.Null(result.Events[0].SkillResult);
        Assert.Null(result.Events[0].TaskResult);
        Assert.Null(result.Events[0].HumanEvent);
        Assert.Equal("future_event", result.Events[1].EventType);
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
