using System;

namespace BetterGenshinImpact.GameTask.IntelligentTask.Model;

public sealed class Episode
{
    public string SchemaVersion { get; init; } = "1";
    public string EventId { get; init; } = Guid.NewGuid().ToString("N");
    public string EpisodeId { get; init; } = string.Empty;
    public long Sequence { get; init; }
    public DateTimeOffset OccurredAtUtc { get; init; }
    public string EventType { get; init; } = string.Empty;
    public Observation? Observation { get; init; }
    public SkillResult? SkillResult { get; init; }
    public TaskResult? TaskResult { get; init; }
    public HumanEvent? HumanEvent { get; init; }
}
