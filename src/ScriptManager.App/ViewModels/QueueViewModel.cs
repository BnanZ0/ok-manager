using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.App.ViewModels;

public sealed record QueueAutoRunOption(QueueAutoRunMode Mode, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The run queue bar on the project page. Which projects run, and what, is chosen in each
/// project card's queue dropdown; the queue runs them in card order.
/// </summary>
public partial class QueueViewModel : ViewModelBase
{
    private bool _suppressOptionEvents;

    public QueueViewModel()
    {
        _queueStatusText = Loc.Get("Queue_Idle");
        _autoRunOptions = BuildAutoRunOptions();
        _selectedAutoRunOption = _autoRunOptions[0];
    }

    private static IReadOnlyList<QueueAutoRunOption> BuildAutoRunOptions() => new[]
    {
        new QueueAutoRunOption(QueueAutoRunMode.Never, Loc.Get("Queue_AutoRun_Never")),
        new QueueAutoRunOption(QueueAutoRunMode.ImmediateOnStart, Loc.Get("Queue_AutoRun_Immediate")),
        new QueueAutoRunOption(QueueAutoRunMode.After15MinutesOnStart, Loc.Get("Queue_AutoRun_After15Min")),
        new QueueAutoRunOption(QueueAutoRunMode.After1HourOnStart, Loc.Get("Queue_AutoRun_After1Hour")),
        new QueueAutoRunOption(QueueAutoRunMode.After15MinutesIdle, Loc.Get("Queue_AutoRun_After15MinIdle"))
    };

    private static QueueAutoRunOption FindAutoRunOption(IReadOnlyList<QueueAutoRunOption> options, QueueAutoRunMode mode)
        => options.FirstOrDefault(o => o.Mode == mode) ?? options[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartQueue))]
    private bool _isQueueRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartQueue))]
    [NotifyPropertyChangedFor(nameof(QueuedCountText))]
    private int _queuedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartQueue))]
    [NotifyPropertyChangedFor(nameof(QueuedCountText))]
    private int _pendingCount;

    [ObservableProperty]
    private string _queueStatusText;

    [ObservableProperty]
    private IReadOnlyList<QueueAutoRunOption> _autoRunOptions;

    [ObservableProperty]
    private QueueAutoRunOption _selectedAutoRunOption;

    [ObservableProperty]
    private bool _shutdownAfterQueue;

    public QueueAutoRunMode AutoRunMode => SelectedAutoRunOption?.Mode ?? QueueAutoRunMode.Never;

    public bool CanStartQueue => !IsQueueRunning && PendingCount > 0;

    public string QueuedCountText => QueuedCount == 0
        ? Loc.Get("Queue_EmptyHint")
        : PendingCount == 0
            ? Loc.Format("Queue_AllCompleted", QueuedCount)
            : PendingCount < QueuedCount
                ? Loc.Format("Queue_PendingAndSkipped", QueuedCount, PendingCount, QueuedCount - PendingCount)
                : Loc.Format("Queue_QueuedOrder", QueuedCount);

    public event Action<QueueAutoRunMode>? AutoRunModeChanged;
    public event Action<bool>? ShutdownAfterQueueChanged;

    partial void OnSelectedAutoRunOptionChanged(QueueAutoRunOption value)
    {
        if (value is null || _suppressOptionEvents) return;
        AutoRunModeChanged?.Invoke(value.Mode);
    }

    partial void OnShutdownAfterQueueChanged(bool value)
    {
        if (_suppressOptionEvents) return;
        ShutdownAfterQueueChanged?.Invoke(value);
    }

    public void ApplyLoadedState(QueueAutoRunMode mode, bool shutdownAfterQueue)
    {
        _suppressOptionEvents = true;
        try
        {
            SelectedAutoRunOption = FindAutoRunOption(AutoRunOptions, mode);
            ShutdownAfterQueue = shutdownAfterQueue;
        }
        finally
        {
            _suppressOptionEvents = false;
        }
    }

    public void RefreshLocalization()
    {
        _suppressOptionEvents = true;
        try
        {
            var currentMode = AutoRunMode;
            AutoRunOptions = BuildAutoRunOptions();
            SelectedAutoRunOption = FindAutoRunOption(AutoRunOptions, currentMode);
        }
        finally
        {
            _suppressOptionEvents = false;
        }

        OnPropertyChanged(nameof(QueuedCountText));
        if (!IsQueueRunning)
        {
            QueueStatusText = Loc.Get("Queue_Idle");
        }
    }

    public Func<Task>? RunQueueHandler { get; set; }
    public Func<Task>? StopQueueHandler { get; set; }

    [RelayCommand]
    private async Task StartQueueAsync()
    {
        if (RunQueueHandler is not null)
        {
            await RunQueueHandler();
        }
    }

    [RelayCommand]
    private async Task StopQueueAsync()
    {
        if (StopQueueHandler is not null)
        {
            await StopQueueHandler();
        }
    }
}
