using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public partial class LogsViewModel : ViewModelBase
{
    public const string AllFilterLabel = "全部";

    private readonly AppPaths _paths;
    private readonly List<LogEntry> _allEntries = new();
    private const int MaxBufferedEntries = 4000;

    private static readonly Dictionary<string, LogLevelKind> LevelMap = new()
    {
        ["信息"] = LogLevelKind.Info,
        ["标准输出"] = LogLevelKind.StdOut,
        ["标准错误"] = LogLevelKind.StdErr,
        ["警告"] = LogLevelKind.Warning,
        ["错误"] = LogLevelKind.Error
    };

    public LogsViewModel(AppPaths paths)
    {
        _paths = paths;
        AvailableScriptFilters.Add(AllFilterLabel);
        AvailableLevelFilters.Add(AllFilterLabel);
        AvailableLevelFilters.Add("信息");
        AvailableLevelFilters.Add("标准输出");
        AvailableLevelFilters.Add("标准错误");
        AvailableLevelFilters.Add("警告");
        AvailableLevelFilters.Add("错误");
    }

    public ObservableCollection<string> AvailableScriptFilters { get; } = new();
    public ObservableCollection<string> AvailableLevelFilters { get; } = new();
    public ObservableCollection<LogEntry> FilteredEntries { get; } = new();

    [ObservableProperty]
    private string _selectedScriptFilter = AllFilterLabel;

    [ObservableProperty]
    private string _selectedLevelFilter = AllFilterLabel;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _autoScroll = true;

    partial void OnSelectedScriptFilterChanged(string value) => RebuildFilter();
    partial void OnSelectedLevelFilterChanged(string value) => RebuildFilter();
    partial void OnSearchTextChanged(string value) => RebuildFilter();

    public void EnsureScriptFilter(string scriptId)
    {
        if (!string.IsNullOrWhiteSpace(scriptId) &&
            !AvailableScriptFilters.Contains(scriptId, StringComparer.OrdinalIgnoreCase))
        {
            AvailableScriptFilters.Add(scriptId);
        }
    }

    public void AppendEntry(LogEntry entry)
    {
        EnsureScriptFilter(entry.ScriptId);
        _allEntries.Add(entry);
        if (_allEntries.Count > MaxBufferedEntries)
        {
            _allEntries.RemoveAt(0);
        }

        if (MatchesFilter(entry))
        {
            FilteredEntries.Add(entry);
            if (FilteredEntries.Count > MaxBufferedEntries)
            {
                FilteredEntries.RemoveAt(0);
            }
        }
    }

    private bool MatchesFilter(LogEntry entry)
    {
        if (!string.Equals(SelectedScriptFilter, AllFilterLabel, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(entry.ScriptId, SelectedScriptFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(SelectedLevelFilter, AllFilterLabel, StringComparison.OrdinalIgnoreCase) &&
            LevelMap.TryGetValue(SelectedLevelFilter, out var expectedLevel) &&
            entry.Level != expectedLevel)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(SearchText) &&
            !entry.Message.Contains(SearchText, StringComparison.OrdinalIgnoreCase) &&
            !entry.Source.Contains(SearchText, StringComparison.OrdinalIgnoreCase) &&
            !entry.ScriptId.Contains(SearchText, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private void RebuildFilter()
    {
        FilteredEntries.Clear();
        foreach (var entry in _allEntries)
        {
            if (MatchesFilter(entry))
            {
                FilteredEntries.Add(entry);
            }
        }
    }

    [RelayCommand]
    private void ClearLogs()
    {
        _allEntries.Clear();
        FilteredEntries.Clear();
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        Directory.CreateDirectory(_paths.LogsDirectory);
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{_paths.LogsDirectory}\"",
            UseShellExecute = true
        });
    }
}
