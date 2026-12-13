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

    public string SkillResultId { get; init; } = Guid.NewGuid().ToString("N");

    public string SkillName { get; init; } = string.Empty;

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

    /// <summary>
    /// 结构化原因代码，与自由文本 <see cref="Reason"/> 并存，供后续决策与统计使用。
    /// </summary>
    public string? ReasonCode { get; init; }

    public DateTimeOffset? StartedAtUtc { get; init; }

    public DateTimeOffset? EndedAtUtc { get; init; }

    public string? PreviousObservationId { get; init; }

    public string? NextObservationId { get; init; }

    /// <summary>
    /// Episode 内相对路径，例如 <c>evidence/skill-0001.json</c>；不写绝对路径或 Base64。
    /// </summary>
    public string? EvidencePath { get; init; }

    public HumanCorrection? HumanCorrection { get; init; }
}

public sealed class HumanCorrection
{
    public string? CorrectedStatus { get; init; }
    public DateTimeOffset? CorrectedAtUtc { get; init; }
    public string? Note { get; init; }
}
