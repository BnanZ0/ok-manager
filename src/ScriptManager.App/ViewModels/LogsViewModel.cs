using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public sealed record LogFilterOption(string Key, string Label, LogLevelKind? Level = null)
{
    public override string ToString() => Label;
}

public partial class LogsViewModel : ViewModelBase
{
    public const string AllFilterKey = "__all__";

    private readonly AppPaths _paths;
    private readonly List<LogEntry> _allEntries = new();
    private const int MaxBufferedEntries = 4000;
    private bool _isRefreshingLocale;

    public LogsViewModel(AppPaths paths)
    {
        _paths = paths;
        AvailableScriptFilters.Add(new LogFilterOption(AllFilterKey, Loc.Get("Logs_FilterAll")));
        _selectedScriptFilter = AvailableScriptFilters[0];

        BuildLevelFilters();
        _selectedLevelFilter = AvailableLevelFilters[0];
    }

    public ObservableCollection<LogFilterOption> AvailableScriptFilters { get; } = new();
    public ObservableCollection<LogFilterOption> AvailableLevelFilters { get; } = new();
    public ObservableCollection<LogEntry> FilteredEntries { get; } = new();

    [ObservableProperty]
    private LogFilterOption _selectedScriptFilter;

    [ObservableProperty]
    private LogFilterOption _selectedLevelFilter;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _autoScroll = true;

    partial void OnSelectedScriptFilterChanged(LogFilterOption value)
    {
        if (!_isRefreshingLocale) RebuildFilter();
    }

    partial void OnSelectedLevelFilterChanged(LogFilterOption value)
    {
        if (!_isRefreshingLocale) RebuildFilter();
    }

    partial void OnSearchTextChanged(string value) => RebuildFilter();

    private void BuildLevelFilters()
    {
        AvailableLevelFilters.Clear();
        AvailableLevelFilters.Add(new LogFilterOption(AllFilterKey, Loc.Get("Logs_FilterAll")));
        AvailableLevelFilters.Add(new LogFilterOption("Info", Loc.Get("Logs_LevelInfo"), LogLevelKind.Info));
        AvailableLevelFilters.Add(new LogFilterOption("StdOut", Loc.Get("Logs_LevelStdOut"), LogLevelKind.StdOut));
        AvailableLevelFilters.Add(new LogFilterOption("StdErr", Loc.Get("Logs_LevelStdErr"), LogLevelKind.StdErr));
        AvailableLevelFilters.Add(new LogFilterOption("Warning", Loc.Get("Logs_LevelWarning"), LogLevelKind.Warning));
        AvailableLevelFilters.Add(new LogFilterOption("Error", Loc.Get("Logs_LevelError"), LogLevelKind.Error));
    }

    public void RefreshLocalization()
    {
        _isRefreshingLocale = true;
        try
        {
            var scriptKey = SelectedScriptFilter?.Key ?? AllFilterKey;
            var levelKey = SelectedLevelFilter?.Key ?? AllFilterKey;

            if (AvailableScriptFilters.Count > 0 && AvailableScriptFilters[0].Key == AllFilterKey)
            {
                AvailableScriptFilters[0] = new LogFilterOption(AllFilterKey, Loc.Get("Logs_FilterAll"));
            }
            SelectedScriptFilter = AvailableScriptFilters.FirstOrDefault(x => string.Equals(x.Key, scriptKey, StringComparison.OrdinalIgnoreCase))
                ?? AvailableScriptFilters[0];

            BuildLevelFilters();
            SelectedLevelFilter = AvailableLevelFilters.FirstOrDefault(x => string.Equals(x.Key, levelKey, StringComparison.OrdinalIgnoreCase))
                ?? AvailableLevelFilters[0];
        }
        finally
        {
            _isRefreshingLocale = false;
        }
    }

    public void EnsureScriptFilter(string scriptId)
    {
        if (!string.IsNullOrWhiteSpace(scriptId) &&
            !AvailableScriptFilters.Any(x => string.Equals(x.Key, scriptId, StringComparison.OrdinalIgnoreCase)))
        {
            AvailableScriptFilters.Add(new LogFilterOption(scriptId, scriptId));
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
        if (SelectedScriptFilter is not null &&
            !string.Equals(SelectedScriptFilter.Key, AllFilterKey, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(entry.ScriptId, SelectedScriptFilter.Key, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (SelectedLevelFilter?.Level is { } expectedLevel &&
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
