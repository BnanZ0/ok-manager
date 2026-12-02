using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public sealed partial class RunHistoryItemViewModel : ViewModelBase
{
    private readonly RunHistoryItem _item;

    public RunHistoryItemViewModel(RunHistoryItem item)
    {
        _item = item;
    }

    public string ScriptId => _item.ScriptId;
    public string ScriptName => string.IsNullOrWhiteSpace(_item.ScriptName) ? _item.ScriptId : _item.ScriptName;
    public string TargetName => _item.TargetName;
    public string? TaskName => _item.TaskName;
    public bool HasTaskName => !string.IsNullOrWhiteSpace(_item.TaskName);
    public string TimeRangeText => $"{_item.StartedAt.ToLocalTime():HH:mm:ss} – {_item.EndedAt.ToLocalTime():HH:mm:ss}";
    public string DurationText => FormatDuration(_item.EndedAt - _item.StartedAt);
    public int IssueCount => _item.IssueCount;
    public bool HasIssues => _item.IssueCount > 0;
    public string IssueBadgeText => _item.IssueCount > 0 ? $"发现 {_item.IssueCount} 个问题" : "无问题";
    public string? ErrorMessage => _item.ErrorMessage;
    public bool HasErrorMessage => !string.IsNullOrWhiteSpace(_item.ErrorMessage);
    public string? ReportPath => _item.ReportPath;
    public bool HasReport => !string.IsNullOrWhiteSpace(_item.ReportPath) && File.Exists(_item.ReportPath);

    public bool IsSucceeded => _item.Status == RunHistoryItemStatus.Succeeded;
    public bool IsFailed => _item.Status == RunHistoryItemStatus.Failed;
    public bool IsCancelled => _item.Status == RunHistoryItemStatus.Cancelled;

    public string StatusText => _item.Status switch
    {
        RunHistoryItemStatus.Succeeded => "成功",
        RunHistoryItemStatus.Failed => "失败",
        RunHistoryItemStatus.Cancelled => "已取消",
        _ => "未知"
    };

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        if (duration.TotalHours >= 1)
            return $"{(int)duration.TotalHours} 小时 {duration.Minutes} 分 {duration.Seconds} 秒";
        if (duration.TotalMinutes >= 1)
            return $"{duration.Minutes} 分 {duration.Seconds} 秒";
        return $"{Math.Max(0, (int)Math.Round(duration.TotalSeconds))} 秒";
    }
}

public sealed partial class RunHistoryEntryViewModel : ViewModelBase
{
    public RunHistoryEntry Entry { get; }

    public RunHistoryEntryViewModel(RunHistoryEntry entry)
    {
        Entry = entry;
        Items = new ObservableCollection<RunHistoryItemViewModel>(
            entry.Items.Select(i => new RunHistoryItemViewModel(i)));
    }

    public ObservableCollection<RunHistoryItemViewModel> Items { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandChevron))]
    [NotifyPropertyChangedFor(nameof(ExpandButtonText))]
    private bool _isExpanded;

    public string ExpandChevron => IsExpanded ? "▾" : "▸";
    public string ExpandButtonText => IsExpanded ? "收起" : "展开详情";

    public string RunTypeText => Entry.IsQueueRun ? "队列运行" : "单项运行";

    public string TitleText => Entry.IsQueueRun
        ? $"队列运行 · {Entry.Items.Count} 个项目"
        : Entry.Items.Count == 1
            ? Entry.Items[0].ScriptName
            : "单项运行";

    public string AppsPreviewText => Entry.Items.Count == 0
        ? string.Empty
        : string.Join(" → ", Entry.Items.Select(i => i.ScriptName).Distinct());

    public bool ShowAppsPreview => Entry.IsQueueRun && Entry.Items.Count > 0;

    public string StartedAtText => Entry.StartedAt.ToLocalTime().ToString("HH:mm:ss");
    public string DurationText => RunHistoryItemViewModel.FormatDuration(Entry.EndedAt - Entry.StartedAt);
    public string SummaryText => Entry.Summary;

    public bool IsSucceeded => Entry.Outcome == RunHistoryOutcome.Succeeded;
    public bool IsFailed => Entry.Outcome is RunHistoryOutcome.Failed or RunHistoryOutcome.PartialFailed;
    public bool IsCancelled => Entry.Outcome == RunHistoryOutcome.Cancelled;

    public string OutcomeBadgeText => Entry.Outcome switch
    {
        RunHistoryOutcome.Succeeded => "已完成",
        RunHistoryOutcome.PartialFailed => "部分失败",
        RunHistoryOutcome.Failed => "失败",
        RunHistoryOutcome.Cancelled => "已停止",
        _ => "未知"
    };

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}

public sealed class ReportDayGroupViewModel : ViewModelBase
{
    public DateOnly LogicalDate { get; }
    public string HeaderText { get; }
    public string SummaryText { get; }
    public ObservableCollection<RunHistoryEntryViewModel> Runs { get; }

    public ReportDayGroupViewModel(
        DateOnly logicalDate,
        DateOnly currentLogicalDate,
        IReadOnlyList<RunHistoryEntryViewModel> runs)
    {
        LogicalDate = logicalDate;
        HeaderText = DailyResetSchedule.FormatDayHeader(logicalDate, currentLogicalDate);
        Runs = new ObservableCollection<RunHistoryEntryViewModel>(runs);

        var ok = runs.Count(r => r.IsSucceeded);
        var fail = runs.Count(r => r.IsFailed);
        var stop = runs.Count(r => r.IsCancelled);
        var parts = new List<string> { $"{runs.Count} 次运行" };
        if (ok > 0) parts.Add($"{ok} 成功");
        if (fail > 0) parts.Add($"{fail} 失败");
        if (stop > 0) parts.Add($"{stop} 已停止");
        SummaryText = string.Join(" · ", parts);
    }
}

public sealed partial class ReportsViewModel : ViewModelBase
{
    private readonly AppPaths _paths;
    private readonly RunHistoryStoreService _store;
    private readonly Func<int> _resetHourProvider;
    private List<RunHistoryEntry> _cachedEntries = new();

    public ReportsViewModel(AppPaths paths, RunHistoryStoreService store, Func<int> resetHourProvider)
    {
        _paths = paths;
        _store = store;
        _resetHourProvider = resetHourProvider;
        DayGroups.CollectionChanged += (_, _) => NotifySummaryChanged();
    }

    public ObservableCollection<ReportDayGroupViewModel> DayGroups { get; } = new();

    public int TotalRunCount => DayGroups.Sum(g => g.Runs.Count);
    public bool HasRuns => DayGroups.Count > 0;
    public bool HasNoRuns => DayGroups.Count == 0;

    public string HeaderSubtitle
    {
        get
        {
            var resetText = DailyResetSchedule.FormatResetHour(_resetHourProvider());
            return TotalRunCount == 0
                ? $"每天 {resetText} 刷新日期，保留最近 7 天的运行记录，运行后可在此查看每次运行的汇总与各项目报告。"
                : $"最近 7 天共 {TotalRunCount} 次运行（每天 {resetText} 刷新日期），点击任意一次运行可展开查看各项目报告。";
        }
    }

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    /// <summary>Raised on the UI thread whenever run history is loaded or updated.</summary>
    public event Action<IReadOnlyList<RunHistoryEntry>>? HistoryUpdated;

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var entries = await Task.Run(() => _store.Load()).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _cachedEntries = entries.ToList();
            RebuildGroups();
            StatusMessage = string.Empty;
            HistoryUpdated?.Invoke(_cachedEntries);
        });
    }

    public void PrependRun(RunHistoryEntry entry)
    {
        void Apply()
        {
            _cachedEntries.RemoveAll(e => string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            _cachedEntries.Insert(0, entry);
            RebuildGroups();
            HistoryUpdated?.Invoke(_cachedEntries);
        }

        if (Dispatcher.UIThread.CheckAccess())
            Apply();
        else
            Dispatcher.UIThread.Post(Apply);
    }

    /// <summary>Re-groups cached runs (e.g. when the daily reset hour changes or the day rolls over).</summary>
    public void Regroup()
    {
        void Apply()
        {
            RebuildGroups();
            HistoryUpdated?.Invoke(_cachedEntries);
        }

        if (Dispatcher.UIThread.CheckAccess())
            Apply();
        else
            Dispatcher.UIThread.Post(Apply);
    }

    private void RebuildGroups()
    {
        var resetHour = _resetHourProvider();
        var today = DailyResetSchedule.GetLogicalDate(DateTimeOffset.Now, resetHour);
        var expandedIds = DayGroups
            .SelectMany(g => g.Runs)
            .Where(r => r.IsExpanded)
            .Select(r => r.Entry.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        DayGroups.Clear();

        var grouped = _cachedEntries
            .OrderByDescending(e => e.StartedAt)
            .GroupBy(e => DailyResetSchedule.GetLogicalDate(e.StartedAt, resetHour))
            .OrderByDescending(g => g.Key);

        foreach (var group in grouped)
        {
            var runVms = group
                .Select(e => new RunHistoryEntryViewModel(e)
                {
                    IsExpanded = expandedIds.Contains(e.Id)
                })
                .ToList();
            DayGroups.Add(new ReportDayGroupViewModel(group.Key, today, runVms));
        }

        NotifySummaryChanged();
    }

    private void NotifySummaryChanged()
    {
        OnPropertyChanged(nameof(TotalRunCount));
        OnPropertyChanged(nameof(HasRuns));
        OnPropertyChanged(nameof(HasNoRuns));
        OnPropertyChanged(nameof(HeaderSubtitle));
    }

    [RelayCommand]
    private void OpenItemReport(RunHistoryItemViewModel? item)
    {
        if (item?.ReportPath is not { } path || !File.Exists(path))
        {
            StatusMessage = "未找到该项目的运行报告文件（可能已被清理或未开启报告）。";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            StatusMessage = $"无法打开运行报告: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenReportsFolder()
    {
        var dir = RunMonitor.ReportsRoot(_paths);
        Directory.CreateDirectory(dir);
        try
        {
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"无法打开报告目录: {ex.Message}";
        }
    }
}
