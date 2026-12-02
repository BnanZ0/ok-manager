using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Localization;

namespace ScriptManager.App.ViewModels;

/// <summary>
/// The run queue bar on the project page. Which projects run, and what, is chosen in each
/// project card's queue dropdown; the queue runs them in card order.
/// </summary>
public partial class QueueViewModel : ViewModelBase
{
    public QueueViewModel()
    {
        _queueStatusText = Loc.Get("Queue_Idle");
    }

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

    public bool CanStartQueue => !IsQueueRunning && PendingCount > 0;

    public string QueuedCountText => QueuedCount == 0
        ? Loc.Get("Queue_EmptyHint")
        : PendingCount == 0
            ? Loc.Format("Queue_AllCompleted", QueuedCount)
            : PendingCount < QueuedCount
                ? Loc.Format("Queue_PendingAndSkipped", QueuedCount, PendingCount, QueuedCount - PendingCount)
                : Loc.Format("Queue_QueuedOrder", QueuedCount);

    public void RefreshLocalization()
    {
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
