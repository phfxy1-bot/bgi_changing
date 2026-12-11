using System.Text.Json;
using BetterGenshinImpact.GameTask.IntelligentTask;
using BetterGenshinImpact.GameTask.IntelligentTask.Model;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.IntelligentTaskTests;

public sealed class IntelligentTaskProtocolTests
{
    [Fact]
    public void ObservationEpisodeAndSkillResultRoundTripWithSnakeCaseAndUtc()
    {
        var observedAt = new DateTimeOffset(2026, 12, 7, 8, 9, 10, TimeSpan.Zero);
        var observation = new Observation
        {
            EpisodeId = "episode-test",
            Generation = 2,
            Sequence = 3,
            ObservedAtUtc = observedAt,
            Status = "ok",
            Reason = "ok",
            Quest = new QuestObservation
            {
                Raw = "与凯瑟琳对话|85m",
                Core = "与凯瑟琳对话",
                Normalized = "与凯瑟琳对话",
                FullNormalized = "与凯瑟琳对话#m",
                Type = "talk",
                Target = "凯瑟琳",
                DistanceM = 85,
                VerticalRelation = "higher"
            },
            Dialogue = new DialogueObservation { Active = null, Reason = "insufficient-ui-evidence" },
            FramePath = "frames/0001.png",
            PreviewPng = [1, 2, 3]
        };
        var episode = new Episode
        {
            EpisodeId = observation.EpisodeId,
            Sequence = 3,
            OccurredAtUtc = observedAt.AddSeconds(1),
            EventType = "observation",
            Observation = observation
        };

        var json = JsonSerializer.Serialize(episode, EpisodeRecorder.JsonOptions);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal("episode-test", root.GetProperty("episode_id").GetString());
        Assert.Equal("observation", root.GetProperty("event_type").GetString());
        Assert.Equal("frames/0001.png", root.GetProperty("observation").GetProperty("frame_path").GetString());
        Assert.Equal("insufficient-ui-evidence", root.GetProperty("observation").GetProperty("dialogue").GetProperty("reason").GetString());
        Assert.False(root.GetProperty("observation").TryGetProperty("preview_png", out _));
        Assert.False(root.GetProperty("observation").TryGetProperty("error", out _));

        var restored = JsonSerializer.Deserialize<Episode>(json, EpisodeRecorder.JsonOptions)!;
        Assert.Equal(observedAt, restored.Observation!.ObservedAtUtc);
        Assert.Equal(TimeSpan.Zero, restored.Observation.ObservedAtUtc.Offset);
        Assert.Equal("凯瑟琳", restored.Observation.Quest!.Target);
        Assert.Null(restored.Observation.Dialogue.Active);
        Assert.Null(restored.Observation.PreviewPng);

        var skillJson = JsonSerializer.Serialize(new Episode
        {
            EpisodeId = "episode-test",
            EventType = "skill_result",
            SkillResult = new SkillResult { Status = "timeout", Reason = "deadline" }
        }, EpisodeRecorder.JsonOptions);
        var restoredSkill = JsonSerializer.Deserialize<Episode>(skillJson, EpisodeRecorder.JsonOptions)!;
        Assert.Equal("timeout", restoredSkill.SkillResult!.Status);
        Assert.Equal("deadline", restoredSkill.SkillResult.Reason);
    }

    [Theory]
    [InlineData("succeeded")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("timeout")]
    public void SkillResultAcceptsOnlyClosedStatusSet(string status)
    {
        var result = new SkillResult { Status = status };
        Assert.Equal(status, result.Status);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SkillResult { Status = "running" });
    }

    [Fact]
    public void StructuredSkillTaskAndHumanEventRoundTripWithSnakeCase()
    {
        var startedAt = new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
        var episode = new Episode
        {
            EpisodeId = "episode-test",
            Sequence = 4,
            OccurredAtUtc = startedAt,
            EventType = "skill_result",
            SkillResult = new SkillResult
            {
                Status = "cancelled",
                ReasonCode = "cancelled-by-user",
                Reason = "用户停止",
                StartedAtUtc = startedAt,
                EndedAtUtc = startedAt.AddSeconds(1),
                PreviousObservationId = "obs-1",
                NextObservationId = "obs-2",
                EvidencePath = "evidence/skill-0001.json",
                HumanCorrection = new HumanCorrection { CorrectedStatus = "failed", Note = "复核" }
            }
        };

        var json = JsonSerializer.Serialize(episode, EpisodeRecorder.JsonOptions);
        using var document = JsonDocument.Parse(json);
        var skill = document.RootElement.GetProperty("skill_result");
        Assert.Equal("cancelled-by-user", skill.GetProperty("reason_code").GetString());
        Assert.Equal("obs-1", skill.GetProperty("previous_observation_id").GetString());
        Assert.Equal("evidence/skill-0001.json", skill.GetProperty("evidence_path").GetString());
        Assert.Equal("failed", skill.GetProperty("human_correction").GetProperty("corrected_status").GetString());

        var restored = JsonSerializer.Deserialize<Episode>(json, EpisodeRecorder.JsonOptions)!;
        Assert.Equal(startedAt, restored.SkillResult!.StartedAtUtc);
        Assert.Equal("复核", restored.SkillResult.HumanCorrection!.Note);

        var taskJson = JsonSerializer.Serialize(new Episode
        {
            EpisodeId = "episode-test",
            EventType = "task_result",
            TaskResult = new TaskResult { TaskId = "task-1", Status = "handover", Reason = "手动接管" }
        }, EpisodeRecorder.JsonOptions);
        using var taskDocument = JsonDocument.Parse(taskJson);
        Assert.Equal("task-1", taskDocument.RootElement.GetProperty("task_result").GetProperty("task_id").GetString());
        Assert.Equal("handover", taskDocument.RootElement.GetProperty("task_result").GetProperty("status").GetString());

        var humanJson = JsonSerializer.Serialize(new Episode
        {
            EpisodeId = "episode-test",
            EventType = "human_event",
            HumanEvent = new HumanEvent { Kind = "correction", Reason = "人工修正" }
        }, EpisodeRecorder.JsonOptions);
        using var humanDocument = JsonDocument.Parse(humanJson);
        Assert.Equal("correction", humanDocument.RootElement.GetProperty("human_event").GetProperty("kind").GetString());
    }

    [Theory]
    [InlineData("succeeded")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("timeout")]
    [InlineData("handover")]
    public void TaskResultAcceptsOnlyClosedStatusSet(string status)
    {
        Assert.Equal(status, new TaskResult { Status = status }.Status);
        Assert.Throws<ArgumentOutOfRangeException>(() => new TaskResult { Status = "running" });
    }

    [Theory]
    [InlineData("correction")]
    [InlineData("takeover")]
    [InlineData("resume")]
    [InlineData("stop")]
    public void HumanEventAcceptsOnlyClosedKindSet(string kind)
    {
        Assert.Equal(kind, new HumanEvent { Kind = kind }.Kind);
        Assert.Throws<ArgumentOutOfRangeException>(() => new HumanEvent { Kind = "click" });
    }

    [Fact]
    public void OldObservationRecordWithoutNewFieldsStillDeserializes()
    {
        const string line = """{"schema_version":"1","event_id":"a","episode_id":"episode-test","sequence":1,"occurred_at_utc":"2026-12-07T00:00:00+00:00","event_type":"observation","observation":{"schema_version":"1","observation_id":"obs-1","episode_id":"episode-test","generation":1,"sequence":1,"observed_at_utc":"2026-12-07T00:00:00+00:00","status":"ok","reason":"ok","in_main_ui":true,"dialogue":{"active":false,"reason":"main-ui-without-talk-ui"},"quest":{"raw":"前往蒙德城","core":"前往蒙德城","normalized":"前往蒙德城","full_normalized":"前往蒙德城","type":"navigate","target":"","stale":false}}}""";

        var episode = JsonSerializer.Deserialize<Episode>(line, EpisodeRecorder.JsonOptions)!;

        Assert.Equal("observation", episode.EventType);
        Assert.NotNull(episode.Observation);
        Assert.Null(episode.Observation.Quest!.MapId);
        Assert.Null(episode.Observation.Quest.AvailableSkills);
        Assert.Null(episode.Observation.Quest.LastSkillResultId);
        Assert.False(episode.Observation.Quest.Stale);
        Assert.Null(episode.SkillResult);
        Assert.Null(episode.TaskResult);
        Assert.Null(episode.HumanEvent);
    }
}
