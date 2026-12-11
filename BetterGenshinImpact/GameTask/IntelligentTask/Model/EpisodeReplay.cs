using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace BetterGenshinImpact.GameTask.IntelligentTask.Model;

/// <summary>
/// 只读读取 Episode 的 <c>events.jsonl</c>。不修改文件、不回放输入、不请求模型。
/// 损坏行会被跳过，未知事件类型保留为原始 <see cref="Episode.EventType"/>。
/// </summary>
public static class EpisodeReplay
{
    public static EpisodeReplayResult Read(string filePath)
    {
        var events = new List<Episode>();
        var skipped = 0;
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var episode = JsonSerializer.Deserialize<Episode>(line, EpisodeRecorder.JsonOptions);
                if (episode is null)
                {
                    skipped++;
                    continue;
                }

                events.Add(episode);
            }
            catch (JsonException)
            {
                skipped++;
            }
        }

        return new EpisodeReplayResult(events, skipped);
    }
}

public sealed record EpisodeReplayResult(IReadOnlyList<Episode> Events, int SkippedLines);
