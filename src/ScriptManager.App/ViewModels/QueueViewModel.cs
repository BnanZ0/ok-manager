using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public partial class QueueItemViewModel : ViewModelBase
{
    public TaskQueueItem Model { get; }

    public QueueItemViewModel(TaskQueueItem model)
    {
        Model = model;
        _status = model.Status;
        _exitCode = model.ExitCode;
        _errorMessage = model.ErrorMessage;
    }

    public Guid Id => Model.Id;
    public string ScriptId => Model.ScriptId;
    public string ScriptName => Model.ScriptName;
    public ExecutionSessionMode SessionMode => Model.SessionMode;
    public string SessionModeDisplay => ScriptItemViewModel.FormatSessionMode(SessionMode);
    public string? TaskName => Model.TaskName;
    public bool HasTaskName => !string.IsNullOrEmpty(Model.TaskName);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private QueueItemStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private int? _exitCode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private string? _errorMessage;

    public string SummaryText => Status switch
    {
        QueueItemStatus.Pending => "排队中",
        QueueItemStatus.Running => "运行中...",
        QueueItemStatus.Succeeded => $"已完成（退出码 {ExitCode ?? 0}）",
        QueueItemStatus.Cancelled => "已取消",
        QueueItemStatus.Failed => string.IsNullOrWhiteSpace(ErrorMessage)
            ? $"执行失败（退出码 {ExitCode?.ToString() ?? "?"}）"
            : $"执行失败: {ErrorMessage}",
        _ => Status.ToString()
    };
}

public partial class QueueViewModel : ViewModelBase
{
    public ObservableCollection<QueueItemViewModel> Items { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartQueue))]
    private bool _isQueueRunning;

    [ObservableProperty]
    private bool _stopOnError = true;

    [ObservableProperty]
    private string _queueStatusText = "队列空闲";

    public bool CanStartQueue => !IsQueueRunning && Items.Any(i => i.Status == QueueItemStatus.Pending);

    public Func<Task>? RunQueueHandler { get; set; }
    public Func<Task>? StopQueueHandler { get; set; }

    public void Enqueue(ScriptItemViewModel script)
    {
        var task = script.HasOneTimeTasks ? script.SelectedOneTimeTask ?? script.OneTimeTasks[0] : null;
        var item = new TaskQueueItem
        {
            ScriptId = script.Id,
            ScriptName = script.Name,
            SessionMode = script.SelectedSessionMode,
            TaskName = task?.ClassName,
            // ok-script: run the chosen task in console mode and exit when it is done.
            ArgumentsOverride = task is null ? null : OkScriptTaskService.AppendTaskArguments(script.Manifest.Arguments, task)
        };
        Items.Add(new QueueItemViewModel(item));
        OnPropertyChanged(nameof(CanStartQueue));
        var taskText = task is null ? string.Empty : $"任务 {task.ClassName}，";
        QueueStatusText = $"已将「{script.Name}」（{taskText}{ScriptItemViewModel.FormatSessionMode(script.SelectedSessionMode)}）加入队列。";
    }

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

    [RelayCommand]
    private void MoveUp(QueueItemViewModel? item)
    {
        if (item is null || IsQueueRunning) return;
        var index = Items.IndexOf(item);
        if (index > 0)
        {
            Items.Move(index, index - 1);
        }
    }

    [RelayCommand]
    private void MoveDown(QueueItemViewModel? item)
    {
        if (item is null || IsQueueRunning) return;
        var index = Items.IndexOf(item);
        if (index >= 0 && index < Items.Count - 1)
        {
            Items.Move(index, index + 1);
        }
    }

    [RelayCommand]
    private void RemoveItem(QueueItemViewModel? item)
    {
        if (item is null || item.Status == QueueItemStatus.Running) return;
        Items.Remove(item);
        OnPropertyChanged(nameof(CanStartQueue));
    }

    [RelayCommand]
    private void ClearCompleted()
    {
        var toRemove = Items.Where(i => i.Status is QueueItemStatus.Succeeded or QueueItemStatus.Failed or QueueItemStatus.Cancelled).ToList();
        foreach (var item in toRemove)
        {
            Items.Remove(item);
        }
        OnPropertyChanged(nameof(CanStartQueue));
    }

    [RelayCommand]
    private void ResetStatuses()
    {
        if (IsQueueRunning) return;
        foreach (var item in Items)
        {
            item.Status = QueueItemStatus.Pending;
            item.Model.Status = QueueItemStatus.Pending;
            item.ExitCode = null;
            item.ErrorMessage = null;
        }
        OnPropertyChanged(nameof(CanStartQueue));
    }
}
