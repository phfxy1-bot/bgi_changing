using System;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.GameTask.IntelligentTask.Model;

public sealed class Observation
{
    public string SchemaVersion { get; init; } = "1";
    public string ObservationId { get; init; } = Guid.NewGuid().ToString("N");
    public string EpisodeId { get; init; } = string.Empty;
    public int Generation { get; init; }
    public long Sequence { get; set; }
    public DateTimeOffset ObservedAtUtc { get; init; }
    public string Status { get; init; } = "error";
    public string Reason { get; init; } = string.Empty;
    public QuestObservation? Quest { get; init; }
    public DialogueObservation Dialogue { get; init; } = new();
    public bool InMainUi { get; init; }
    public string? Error { get; init; }
    public string? FramePath { get; init; }

    [JsonIgnore]
    public byte[]? PreviewPng { get; init; }
}

public sealed class QuestObservation
{
    public string Raw { get; init; } = string.Empty;
    public string Core { get; init; } = string.Empty;
    public string Normalized { get; init; } = string.Empty;
    public string FullNormalized { get; init; } = string.Empty;
    public string Type { get; init; } = "unknown";
    public string Target { get; init; } = string.Empty;
    public double? DistanceM { get; init; }
    public string? VerticalRelation { get; init; }

    /// <summary>
    /// 本帧任务栏被隐藏（如剧情中），内容沿用上一次成功观测
    /// </summary>
    public bool Stale { get; init; }
}

public sealed class DialogueObservation
{
    public bool? Active { get; init; }
    public string Reason { get; init; } = "insufficient-ui-evidence";
}
