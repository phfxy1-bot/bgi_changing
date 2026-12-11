using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.IntelligentTask.Model;

/// <summary>
/// 人工操作记录，仅保存结构化数据，不保存截图、用户名或本机路径。
/// </summary>
public sealed class HumanEvent
{
    private static readonly HashSet<string> AllowedKinds = new(StringComparer.Ordinal)
    {
        "correction", "takeover", "resume", "stop"
    };

    private string _kind = string.Empty;

    public string Kind
    {
        get => _kind;
        init
        {
            if (!AllowedKinds.Contains(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "未知人工事件类型");
            }

            _kind = value;
        }
    }

    public DateTimeOffset? OccurredAtUtc { get; init; }
    public string? ObservationId { get; init; }
    public string? SkillResultId { get; init; }
    public string? CorrectedValue { get; init; }
    public string? Reason { get; init; }
}
