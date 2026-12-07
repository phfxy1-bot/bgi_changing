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
}
