using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.IntelligentTask.Model;
using BetterGenshinImpact.GameTask.Model.Area;
using Fischless.GameCapture;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.IntelligentTask;

public sealed class ObservationBuilder
{
    private const int MaxPlausibleDistance = 5000;
    private const int MaxBareDistance = 2000;

    private static readonly Regex PunctuationRegex = new(@"[^\u4e00-\u9fa5a-zA-Z0-9+#]", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"[\s\u3000]", RegexOptions.Compiled);
    private static readonly Regex DigitsRegex = new(@"\d+", RegexOptions.Compiled);
    private static readonly Regex DistanceRegex = new(@"(\d+)\s*(m|米)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BareDistanceRegex = new(@"^\d{1,4}$", RegexOptions.Compiled);
    private static readonly Regex ObjectiveHintRegex = new(@"前往|到达|移动至|回到|离开|进入|对话|交谈|询问|打听|击败|消灭|清除|讨伐|击退|打倒|收集|采集|拾取|获取|找到|调查|搜寻|查看|开启|触碰|阅读|使用|跟随|陪同|护送|交付|提交|完成", RegexOptions.Compiled);
    private static readonly Regex StatusPartRegex = new(@"^(?:已到达|到达任务区域|位于其它|任务区域|任务完成|任务达成|任务专注模式|\[?[Vv]\]?\s*查看任务线索)", RegexOptions.Compiled);
    private static readonly Regex BannerPartRegex = new(@"^(新任务|新章节|任务专注模式|第.+[幕章])$", RegexOptions.Compiled);
    private static readonly Regex CompletedPartRegex = new(@"^任务(完成|达成)$", RegexOptions.Compiled);
    private static readonly Regex TalkTargetRegex = new(@"(?:与|和|向)(.+?)(?:对话|交谈|询问|打听)", RegexOptions.Compiled);

    private static readonly (string Type, Regex Pattern)[] Rules =
    [
        ("escort", new Regex("护送", RegexOptions.Compiled)),
        ("follow", new Regex("跟随|陪同|跟上", RegexOptions.Compiled)),
        ("combat", new Regex("击败|消灭|清除|讨伐|击退|打倒|敌人|敌袭|对抗", RegexOptions.Compiled)),
        ("collect", new Regex("收集|采集|拾取|获取|找到", RegexOptions.Compiled)),
        ("interact", new Regex("调查|搜寻|查看|开启|触碰|阅读|使用|观察|召唤|补给", RegexOptions.Compiled)),
        ("talk", new Regex("对话|交谈|询问|打听|说明|联络|告知|汇报", RegexOptions.Compiled)),
        ("navigate", new Regex("前往|到达|移动至|回到|离开|进入|寻找|找寻|返回|飞向|赶赴", RegexOptions.Compiled))
    ];

    private readonly IOcrService _ocr;
    private readonly TimeProvider _timeProvider;
    private readonly object _questCacheSync = new();
    private QuestObservation? _lastQuest;
    private int _lastQuestGeneration = -1;

    public ObservationBuilder(OcrFactory ocrFactory, TimeProvider timeProvider)
        : this(ocrFactory.PaddleOcr, timeProvider)
    {
    }

    internal ObservationBuilder(IOcrService ocr, TimeProvider timeProvider)
    {
        _ocr = ocr;
        _timeProvider = timeProvider;
    }

    public Observation Build(IGameCapture? capture, string episodeId, int generation, long sequence,
        CancellationToken cancellationToken = default)
    {
        return Build(() => TaskControl.CaptureGameImage(capture), episodeId, generation, sequence, cancellationToken);
    }

    internal Observation Build(Func<Mat> capture, string episodeId, int generation, long sequence,
        CancellationToken cancellationToken = default, Func<ImageRegion, bool>? detectMainUi = null,
        Func<ImageRegion, bool>? detectDialogue = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using ImageRegion frame = new GameCaptureRegion(capture(), 0, 0).DeriveTo1080P();
        cancellationToken.ThrowIfCancellationRequested();
        var observedAtUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        var previewPng = frame.SrcMat.ImEncode(".png");
        var inMainUi = false;
        var dialogue = new DialogueObservation();

        Observation Create(string status, string reason, QuestObservation? quest = null, string? error = null) => new()
        {
            EpisodeId = episodeId,
            Generation = generation,
            Sequence = sequence,
            ObservedAtUtc = observedAtUtc,
            Status = status,
            Reason = reason,
            Quest = quest,
            Dialogue = dialogue,
            InMainUi = inMainUi,
            Error = error,
            PreviewPng = previewPng
        };

        try
        {
            inMainUi = (detectMainUi ?? DetectMainUi)(frame);
            var inTalkUi = (detectDialogue ?? DetectTalkUi)(frame);
            dialogue = inTalkUi
                ? new DialogueObservation { Active = true, Reason = "talk-ui" }
                : inMainUi
                    ? new DialogueObservation { Active = false, Reason = "main-ui-without-talk-ui" }
                    : new DialogueObservation { Active = null, Reason = "insufficient-ui-evidence" };

            // 任务栏只存在于主世界和对话界面；背包、地图、菜单等界面不读取任务文本，
            // 避免把物品等级、地图标签等界面文字误当成任务目标。
            if (!inMainUi && !inTalkUi)
            {
                return Create("insufficient_evidence", "non-main-ui");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var scale = frame.GetAssetScale();
            using var questRoi = frame.DeriveCrop(0, 190 * scale, 380 * scale, 130 * scale);
            var result = _ocr.OcrResult(questRoi.SrcMat);
            cancellationToken.ThrowIfCancellationRequested();
            var parts = ParseMissionParts(result.Regions
                .OrderBy(region => region.Rect.Center.Y)
                .ThenBy(region => region.Rect.Center.X)
                .Select(region => region.Text));

            if (parts.Text.Length == 0)
            {
                // 剧情中游戏会隐藏任务栏，此时沿用上一次成功观测，并显式标记为沿用。
                if (inTalkUi)
                {
                    var carried = TryGetCachedQuest(generation);
                    return carried is null
                        ? Create("empty", "dialogue-hidden")
                        : Create("fallback", "dialogue-carried-over", carried);
                }

                return Create(inMainUi ? "empty" : "insufficient_evidence",
                    inMainUi ? "ocr-empty" : "menu-missing-ocr-empty");
            }

            if (!inMainUi && !ObjectiveHintRegex.IsMatch(parts.Text) && parts.DistanceM is null)
            {
                return Create("insufficient_evidence", "fallback-rejected");
            }

            var quest = ParseObjective(parts.Text, parts.DistanceM, parts.VerticalRelation);
            CacheQuest(generation, quest);
            return Create(inMainUi ? "ok" : "fallback", inMainUi ? "ok" : "fallback", quest);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Create("error", "exception", error: exception.GetType().Name);
        }
    }

    private static bool DetectMainUi(ImageRegion frame)
    {
        return Bv.IsInMainUi(frame);
    }

    private static bool DetectTalkUi(ImageRegion frame)
    {
        if (Bv.IsInTalkUi(frame))
        {
            return true;
        }

        using var match = frame.Find(RecognitionAssets.Get("AutoSkip", "StopAutoButton", frame));
        return match.IsExist();
    }

    private void CacheQuest(int generation, QuestObservation quest)
    {
        if (quest.Core.Length == 0)
        {
            return;
        }

        lock (_questCacheSync)
        {
            _lastQuest = quest;
            _lastQuestGeneration = generation;
        }
    }

    private QuestObservation? TryGetCachedQuest(int generation)
    {
        lock (_questCacheSync)
        {
            if (_lastQuest is null || _lastQuestGeneration != generation)
            {
                return null;
            }

            var quest = _lastQuest;
            return new QuestObservation
            {
                Raw = quest.Raw,
                Core = quest.Core,
                Normalized = quest.Normalized,
                FullNormalized = quest.FullNormalized,
                Type = quest.Type,
                Target = quest.Target,
                DistanceM = quest.DistanceM,
                VerticalRelation = quest.VerticalRelation,
                Stale = true
            };
        }
    }

    internal static MissionParts ParseMissionParts(IEnumerable<string> values)
    {
        var parts = new List<string>();
        double? distance = null;
        string? verticalRelation = null;
        foreach (var value in values)
        {
            var text = value?.Trim() ?? string.Empty;
            if (text.Length == 0)
            {
                continue;
            }

            verticalRelation ??= ParseVerticalRelation(text);
            if (IsDistanceFragment(text))
            {
                distance = ParseDistance(text);
                continue;
            }

            if (BareDistanceRegex.IsMatch(text))
            {
                var candidate = double.Parse(text);
                if (distance is null && candidate <= MaxBareDistance)
                {
                    distance = candidate;
                }

                continue;
            }

            if (text.Length <= 2 && !ObjectiveHintRegex.IsMatch(text))
            {
                continue;
            }

            parts.Add(text);
        }

        return new MissionParts(string.Join('|', parts), distance, verticalRelation);
    }

    internal static QuestObservation ParseObjective(string rawText, double? distance = null, string? verticalRelation = null)
    {
        var raw = rawText?.Trim() ?? string.Empty;
        var parts = raw.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var core = PickObjectivePart(parts);
        var normalized = NormalizeObjective(core);
        var type = Classify(normalized);
        return new QuestObservation
        {
            Raw = raw,
            Core = core,
            Normalized = normalized,
            FullNormalized = NormalizeObjective(string.Concat(parts)),
            Type = type,
            Target = ExtractTarget(core, type),
            DistanceM = distance ?? ParseDistance(raw),
            VerticalRelation = verticalRelation ?? ParseVerticalRelation(raw)
        };
    }

    private static string PickObjectivePart(IReadOnlyList<string> parts)
    {
        if (parts.Any(part => BannerPartRegex.IsMatch(part) || CompletedPartRegex.IsMatch(part)))
        {
            return string.Empty;
        }

        var index = parts.Count - 1;
        var core = string.Empty;
        for (; index >= 0; index--)
        {
            var part = parts[index].Trim();
            if (part.Length > 0 && !StatusPartRegex.IsMatch(part))
            {
                core = part;
                break;
            }
        }

        if (core.Length == 0 || Classify(NormalizeObjective(core)) != "unknown")
        {
            return core;
        }

        var candidate = core;
        for (var left = index - 1; left >= 0; left--)
        {
            var part = parts[left].Trim();
            if (part.Length == 0 || StatusPartRegex.IsMatch(part))
            {
                break;
            }

            candidate = part + candidate;
            if (Classify(NormalizeObjective(candidate)) != "unknown")
            {
                return candidate;
            }
        }

        return core;
    }

    private static string Classify(string text)
    {
        foreach (var (type, pattern) in Rules)
        {
            if (pattern.IsMatch(text))
            {
                return type;
            }
        }

        return "unknown";
    }

    private static string NormalizeObjective(string text) => DigitsRegex.Replace(StripPunctuation(text), "#");

    private static string StripPunctuation(string text) => PunctuationRegex.Replace(WhitespaceRegex.Replace(text ?? string.Empty, string.Empty), string.Empty).Trim();

    private static double? ParseDistance(string text)
    {
        var match = DistanceRegex.Match((text ?? string.Empty).Replace('o', '0').Replace('O', '0'));
        if (!match.Success || !double.TryParse(match.Groups[1].Value, out var value) || value <= 0 || value > MaxPlausibleDistance)
        {
            return null;
        }

        return value;
    }

    private static string? ParseVerticalRelation(string text)
    {
        if (text.Contains("高处", StringComparison.Ordinal)) return "higher";
        if (text.Contains("低处", StringComparison.Ordinal)) return "lower";
        return null;
    }

    private static bool IsDistanceFragment(string text) => text.Trim().Length < 8 && DistanceRegex.IsMatch(text) && ParseDistance(text) is not null;

    private static string ExtractTarget(string text, string type)
    {
        if (type != "talk") return string.Empty;
        var match = TalkTargetRegex.Match(WhitespaceRegex.Replace(text, string.Empty));
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    internal sealed record MissionParts(string Text, double? DistanceM, string? VerticalRelation);
}
