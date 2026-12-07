using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.IntelligentTask.Model;

public sealed class SkillResult
{
    private static readonly HashSet<string> AllowedStatuses = new(StringComparer.Ordinal)
    {
        "succeeded", "failed", "cancelled", "timeout"
    };

    private string _status = string.Empty;

    public string Status
    {
        get => _status;
        init
        {
            if (!AllowedStatuses.Contains(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "未知技能结果状态");
            }

            _status = value;
        }
    }

    public string? Reason { get; init; }
}
