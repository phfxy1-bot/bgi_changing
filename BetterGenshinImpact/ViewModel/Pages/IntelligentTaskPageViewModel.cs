using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.IntelligentTask;
using BetterGenshinImpact.GameTask.IntelligentTask.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages;

public partial class IntelligentTaskPageViewModel : ViewModel
{
    private readonly IntelligentTaskService _service;
    private readonly Dispatcher _dispatcher;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunAutoDialogueCommand))]
    private bool _isObserving;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunAutoDialogueCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopAutoDialogueCommand))]
    private bool _isDialogueRunning;

    [ObservableProperty]
    private string _statusText = "观察只读，不发送键鼠输入；自动对话需人工点击";

    [ObservableProperty]
    private string _dialogueStatusText = "未执行自动对话";

    [ObservableProperty]
    private string _questText = "尚未观测";

    [ObservableProperty]
    private string _dialogueText = "未知";

    [ObservableProperty]
    private string _episodePath = "尚未创建 Episode";

    [ObservableProperty]
    private ImageSource? _previewImage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadReplayCommand))]
    private string? _selectedEpisode;

    [ObservableProperty]
    private string _replayStatus = "选择 Episode 查看只读回放";

    public ObservableCollection<string> Episodes { get; } = [];

    public ObservableCollection<string> ReplayLines { get; } = [];

    public IntelligentTaskPageViewModel(IntelligentTaskService service)
    {
        _service = service;
        _dispatcher = Application.Current.Dispatcher;
        _service.ObservationReady += OnObservationReady;
        _service.StatusChanged += OnStatusChanged;
        IsObserving = service.IsRunning;
        RefreshEpisodes();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        try
        {
            await _service.StartAsync();
            IsObserving = true;
            EpisodePath = _service.CurrentEpisodeFile;
            RefreshEpisodes();
        }
        catch (Exception exception)
        {
            StatusText = exception.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        await _service.StopAsync();
        IsObserving = false;
    }

    private bool CanStart() => !IsObserving && !IsDialogueRunning;
    private bool CanStop() => IsObserving;

    [RelayCommand(CanExecute = nameof(CanRunAutoDialogue))]
    private async Task RunAutoDialogueAsync()
    {
        IsDialogueRunning = true;
        try
        {
            var result = await _service.RunAutoDialogueAsync();
            DialogueStatusText = result is null
                ? "自动对话未返回结果"
                : $"自动对话：{result.Status} / {result.ReasonCode}";
        }
        catch (Exception exception)
        {
            DialogueStatusText = exception.Message;
        }
        finally
        {
            IsDialogueRunning = false;
            RefreshEpisodes();
        }
    }

    private bool CanRunAutoDialogue() => !IsObserving && !IsDialogueRunning;

    [RelayCommand(CanExecute = nameof(CanStopAutoDialogue))]
    private async Task StopAutoDialogueAsync()
    {
        try
        {
            await _service.StopAutoDialogueAsync();
            DialogueStatusText = "已请求停止自动对话";
        }
        catch (Exception exception)
        {
            DialogueStatusText = exception.Message;
        }
    }

    private bool CanStopAutoDialogue() => IsDialogueRunning;

    private static string EpisodesRoot => Global.Absolute(@"User\IntelligentTask\Episodes");

    [RelayCommand]
    private void RefreshEpisodes()
    {
        Episodes.Clear();
        try
        {
            var root = EpisodesRoot;
            if (Directory.Exists(root))
            {
                var names = Directory.EnumerateDirectories(root)
                    .Select(Path.GetFileName)
                    .Where(name => !string.IsNullOrEmpty(name))
                    .OrderByDescending(name => name, StringComparer.Ordinal)
                    .ToArray();
                foreach (var name in names)
                {
                    Episodes.Add(name!);
                }
            }

            ReplayStatus = Episodes.Count == 0 ? "尚未发现 Episode" : $"共 {Episodes.Count} 个 Episode";
        }
        catch (Exception exception)
        {
            ReplayStatus = "读取 Episode 列表失败：" + exception.Message;
        }
    }

    private bool CanLoadReplay() => !string.IsNullOrWhiteSpace(SelectedEpisode);

    [RelayCommand(CanExecute = nameof(CanLoadReplay))]
    private void LoadReplay()
    {
        ReplayLines.Clear();
        if (SelectedEpisode is not { Length: > 0 } episode || Path.GetFileName(episode) != episode)
        {
            ReplayStatus = "请选择有效的 Episode";
            return;
        }

        try
        {
            var result = EpisodeReplay.Read(Path.Combine(EpisodesRoot, episode, "events.jsonl"));
            foreach (var item in result.Events)
            {
                ReplayLines.Add(FormatEpisodeEvent(item));
            }

            var skipped = result.SkippedLines > 0 ? $"，跳过 {result.SkippedLines} 行损坏记录" : string.Empty;
            ReplayStatus = $"共 {result.Events.Count} 条事件{skipped} · 只读回放，不执行历史建议";
        }
        catch (Exception exception)
        {
            ReplayStatus = "读取回放失败：" + exception.Message;
        }
    }

    private static string FormatEpisodeEvent(Episode episode)
    {
        var time = episode.OccurredAtUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var header = $"#{episode.Sequence} · {time} UTC · {episode.EventType}";
        return episode.EventType switch
        {
            "observation" when episode.Observation is { } observation =>
                $"{header}\n  {observation.Status} / {observation.Reason} · 任务：{FormatReplayQuest(observation)}",
            "skill_result" when episode.SkillResult is { } skill =>
                $"{header}\n  技能结果：{skill.Status}{FormatDetail(skill.Reason)}",
            "task_result" when episode.TaskResult is { } task =>
                $"{header}\n  任务结果：{task.Status}{FormatDetail(task.Reason)}",
            "human_event" when episode.HumanEvent is { } human =>
                $"{header}\n  人工事件：{human.Kind}{FormatDetail(human.Reason)}",
            _ => $"{header}\n  （未知事件类型，仅保留原始字段）"
        };
    }

    private static string FormatReplayQuest(Observation observation)
    {
        if (observation.Quest is not { } quest)
        {
            return observation.Error ?? "无";
        }

        return quest.Stale ? $"{quest.Raw}（沿用）" : quest.Raw;
    }

    private static string FormatDetail(string? value) => string.IsNullOrWhiteSpace(value) ? string.Empty : $" · {value}";

    private void OnObservationReady(Observation observation)
    {
        _dispatcher.InvokeAsync(() =>
        {
            IsObserving = true;
            StatusText = $"正在观察 · {observation.Status} / {observation.Reason}";
            QuestText = FormatQuest(observation);
            DialogueText = observation.Dialogue.Active switch
            {
                true => "剧情中（检测到对话界面）",
                false => "非剧情（主界面证据）",
                null => "未知（界面证据不足）"
            };
            if (observation.PreviewPng is { Length: > 0 } png)
            {
                PreviewImage = DecodePng(png);
            }
        });
    }

    private void OnStatusChanged(string status)
    {
        _dispatcher.InvokeAsync(() =>
        {
            StatusText = status;
            IsObserving = _service.IsRunning;
        });
    }

    private static string FormatQuest(Observation observation)
    {
        if (observation.Quest is not { } quest)
        {
            return observation.Error is { } error ? $"识别异常：{error}" : "未识别到任务目标";
        }

        var distance = quest.DistanceM is { } value ? $" · {value:0.##} m" : string.Empty;
        var vertical = quest.VerticalRelation switch { "higher" => " · 高处", "lower" => " · 低处", _ => string.Empty };
        var stale = quest.Stale ? "（任务栏已隐藏，沿用上次观测）" : string.Empty;
        return $"{quest.Raw}{stale}\n类型：{quest.Type}{distance}{vertical}";
    }

    private static BitmapImage DecodePng(byte[] png)
    {
        using var stream = new MemoryStream(png, writable: false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
