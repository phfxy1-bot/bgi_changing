using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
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
    private bool _isObserving;

    [ObservableProperty]
    private string _statusText = "只读观察不会执行技能或发送额外键鼠输入";

    [ObservableProperty]
    private string _questText = "尚未观测";

    [ObservableProperty]
    private string _dialogueText = "未知";

    [ObservableProperty]
    private string _episodePath = "尚未创建 Episode";

    [ObservableProperty]
    private ImageSource? _previewImage;

    public IntelligentTaskPageViewModel(IntelligentTaskService service)
    {
        _service = service;
        _dispatcher = Application.Current.Dispatcher;
        _service.ObservationReady += OnObservationReady;
        _service.StatusChanged += OnStatusChanged;
        IsObserving = service.IsRunning;
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        try
        {
            await _service.StartAsync();
            IsObserving = true;
            EpisodePath = _service.CurrentEpisodeFile;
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

    private bool CanStart() => !IsObserving;
    private bool CanStop() => IsObserving;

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
