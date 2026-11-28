using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public partial class ScriptsViewModel : ViewModelBase
{
    private readonly AppPaths _paths;
    private readonly ManifestService _manifestService;
    private readonly StateStoreService _stateStore;
    private readonly AppState _appState;

    public ScriptsViewModel(AppPaths paths, ManifestService manifestService, StateStoreService stateStore, AppState appState)
    {
        _paths = paths;
        _manifestService = manifestService;
        _stateStore = stateStore;
        _appState = appState;

        ReloadManifests();
    }

    public ObservableCollection<ScriptItemViewModel> Scripts { get; } = new();
    public ObservableCollection<string> LoadWarnings { get; } = new();

    [ObservableProperty]
    private bool _isBusyAll;

    [ObservableProperty]
    private string _bannerMessage = string.Empty;

    public Func<ScriptItemViewModel, Task>? CheckUpdateHandler { get; set; }
    public Func<ScriptItemViewModel, Task>? InstallOrUpdateHandler { get; set; }
    public Func<ScriptItemViewModel, Task>? StartScriptHandler { get; set; }
    public Func<ScriptItemViewModel, Task>? StopScriptHandler { get; set; }
    public Action<ScriptItemViewModel>? EnqueueScriptHandler { get; set; }
    public Action<ScriptItemViewModel>? OpenLogsHandler { get; set; }

    [RelayCommand]
    public void ReloadManifests()
    {
        Scripts.Clear();
        LoadWarnings.Clear();

        var result = _manifestService.LoadAll();
        foreach (var err in result.Errors)
        {
            LoadWarnings.Add(err);
        }

        foreach (var manifest in result.Manifests)
        {
            _appState.Scripts.TryGetValue(manifest.Id, out var savedState);
            var item = new ScriptItemViewModel(manifest, savedState, _paths);
            item.PropertyChanged += async (_, e) =>
            {
                if (e.PropertyName == nameof(ScriptItemViewModel.SelectedSessionModeOption))
                {
                    await SaveScriptStateAsync(item);
                }
            };
            Scripts.Add(item);
        }

        BannerMessage = result.Errors.Count > 0
            ? $"已加载 {Scripts.Count} 个脚本配置，发现 {result.Errors.Count} 条警告。"
            : $"已从 {_paths.ScriptsDirectory} 加载 {Scripts.Count} 个脚本配置";
    }

    [RelayCommand]
    private async Task CheckAllUpdatesAsync()
    {
        if (CheckUpdateHandler is null) return;
        IsBusyAll = true;
        try
        {
            foreach (var script in Scripts)
            {
                await CheckUpdateHandler(script);
            }
        }
        finally
        {
            IsBusyAll = false;
        }
    }

    [RelayCommand]
    private async Task CheckUpdateAsync(ScriptItemViewModel? item)
    {
        if (item is not null && CheckUpdateHandler is not null)
        {
            await CheckUpdateHandler(item);
        }
    }

    [RelayCommand]
    private async Task InstallOrUpdateAsync(ScriptItemViewModel? item)
    {
        if (item is not null && InstallOrUpdateHandler is not null)
        {
            await InstallOrUpdateHandler(item);
        }
    }

    [RelayCommand]
    private async Task StartScriptAsync(ScriptItemViewModel? item)
    {
        if (item is not null && StartScriptHandler is not null)
        {
            await StartScriptHandler(item);
        }
    }

    [RelayCommand]
    private async Task StopScriptAsync(ScriptItemViewModel? item)
    {
        if (item is not null && StopScriptHandler is not null)
        {
            await StopScriptHandler(item);
        }
    }

    [RelayCommand]
    private void EnqueueScript(ScriptItemViewModel? item)
    {
        if (item is not null)
        {
            EnqueueScriptHandler?.Invoke(item);
        }
    }

    [RelayCommand]
    private void ViewLogs(ScriptItemViewModel? item)
    {
        if (item is not null)
        {
            OpenLogsHandler?.Invoke(item);
        }
    }

    [RelayCommand]
    private void OpenInstallFolder(ScriptItemViewModel? item)
    {
        if (item is null) return;
        var dir = item.InstallDirectory;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{dir}\"",
            UseShellExecute = true
        });
    }

    [RelayCommand]
    private void OpenManifestsFolder()
    {
        Directory.CreateDirectory(_paths.ScriptsDirectory);
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{_paths.ScriptsDirectory}\"",
            UseShellExecute = true
        });
    }

    public async Task SaveScriptStateAsync(ScriptItemViewModel item)
    {
        _appState.Scripts[item.Id] = new InstalledScriptState
        {
            ScriptId = item.Id,
            InstalledVersion = item.InstalledVersion,
            InstalledAtUtc = DateTimeOffset.UtcNow,
            InstalledAssetName = item.LatestRelease?.AssetName,
            PreferredSessionMode = item.SelectedSessionMode
        };

        await _stateStore.SaveAsync(_appState);
    }
}
