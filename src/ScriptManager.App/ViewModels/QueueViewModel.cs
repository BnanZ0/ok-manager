using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ScriptManager.App.ViewModels;

/// <summary>
/// The run queue bar on the project page. Which projects run, and what, is chosen in each
/// project card's queue dropdown; the queue runs them in card order.
/// </summary>
public partial class QueueViewModel : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartQueue))]
    private bool _isQueueRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartQueue))]
    [NotifyPropertyChangedFor(nameof(QueuedCountText))]
    private int _queuedCount;

    [ObservableProperty]
    private bool _stopOnError = true;

    [ObservableProperty]
    private string _queueStatusText = "队列空闲";

    public bool CanStartQueue => !IsQueueRunning && QueuedCount > 0;

    public string QueuedCountText => QueuedCount == 0
        ? "在项目卡片上选择要执行的任务即可加入队列"
        : $"已加入 {QueuedCount} 个项目，按列表顺序执行";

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
