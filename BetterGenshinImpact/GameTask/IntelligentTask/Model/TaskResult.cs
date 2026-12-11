using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.IntelligentTask.Model;

/// <summary>
/// 一次任务运行的汇总结果，保留失败、取消和人工接管原因。
/// </summary>
public sealed class TaskResult
{
    private static readonly HashSet<string> AllowedStatuses = new(StringComparer.Ordinal)
    {
        "succeeded", "failed", "cancelled", "timeout", "handover"
    };

    private string _status = string.Empty;

    public string TaskId { get; init; } = string.Empty;

    public string Status
    {
        get => _status;
        init
        {
            if (!AllowedStatuses.Contains(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "未知任务结果状态");
            }

            _status = value;
        }
    }

    public string? ReasonCode { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset? StartedAtUtc { get; init; }
    public DateTimeOffset? EndedAtUtc { get; init; }
    public IReadOnlyList<string>? SkillResultIds { get; init; }
    public string? FinalObservationId { get; init; }
}
