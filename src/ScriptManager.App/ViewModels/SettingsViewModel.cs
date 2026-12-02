using System.Diagnostics;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.App.Services;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public sealed record ThemeOption(string Key, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Global settings page: theme, the MirrorChyan CDK shared by all projects, and OK-Manager updates.</summary>
public partial class SettingsViewModel : ViewModelBase
{
    public static readonly IReadOnlyList<ThemeOption> ThemeOptions = new[]
    {
        new ThemeOption("Default", "跟随系统"),
        new ThemeOption("Dark", "深色"),
        new ThemeOption("Light", "浅色")
    };

    private readonly StateStoreService _stateStore;
    private readonly AppState _appState;
    private readonly AppUpdateService _updateService;

    public SettingsViewModel(StateStoreService stateStore, AppState appState, AppUpdateService updateService)
    {
        _stateStore = stateStore;
        _appState = appState;
        _updateService = updateService;
        _autoCheckAppUpdate = appState.AutoCheckAppUpdate;
        _runReportEnabled = appState.RunReportEnabled;
        _selectedReportInterval = Closest(ReportIntervals, appState.RunReportIntervalSeconds);
        _selectedStuckMinutes = Closest(StuckMinuteOptions, appState.RunReportStuckMinutes);
        _selectedDailyResetHour = Closest(DailyResetHourOptions, DailyResetSchedule.NormalizeResetHour(appState.DailyResetHour));
        _selectedTheme = ThemeOptions.FirstOrDefault(t => t.Key == appState.ThemePreference) ?? ThemeOptions[0];
        ApplyTheme(_selectedTheme.Key);
        Reload();
    }

    public IReadOnlyList<ThemeOption> Themes => ThemeOptions;

    [ObservableProperty]
    private ThemeOption _selectedTheme;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCdkCommand))]
    private string _cdkInput = string.Empty;

    [ObservableProperty]
    private string _cdkStatus = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearCdkCommand))]
    private bool _hasCdk;

    /// <summary>Re-reads saved values (the CDK can also be entered while adding a project).</summary>
    public void Reload()
    {
        CdkInput = _appState.MirrorChyanCdk ?? string.Empty;
        HasCdk = !string.IsNullOrWhiteSpace(_appState.MirrorChyanCdk);
        CdkStatus = HasCdk ? "已设置 CDK。" : "尚未设置 CDK。";
    }

    /// <summary>Syncs all settings from <see cref="AppState"/> after async startup load.</summary>
    public void ApplyLoadedState()
    {
        AutoCheckAppUpdate = _appState.AutoCheckAppUpdate;
        RunReportEnabled = _appState.RunReportEnabled;
        SelectedReportInterval = Closest(ReportIntervals, _appState.RunReportIntervalSeconds);
        SelectedStuckMinutes = Closest(StuckMinuteOptions, _appState.RunReportStuckMinutes);
        SelectedDailyResetHour = Closest(DailyResetHourOptions, DailyResetSchedule.NormalizeResetHour(_appState.DailyResetHour));
        SelectedTheme = ThemeOptions.FirstOrDefault(t => t.Key == _appState.ThemePreference) ?? ThemeOptions[0];
        ApplyTheme(SelectedTheme.Key);
        Reload();
    }

    async partial void OnSelectedThemeChanged(ThemeOption value)
    {
        if (value is null) return;
        ApplyTheme(value.Key);
        if (_appState.ThemePreference == value.Key) return;
        _appState.ThemePreference = value.Key;
        await _stateStore.SaveAsync(_appState);
    }

    private bool CanSaveCdk() => !string.IsNullOrWhiteSpace(CdkInput);

    [RelayCommand(CanExecute = nameof(CanSaveCdk))]
    private async Task SaveCdkAsync()
    {
        _appState.MirrorChyanCdk = CdkInput.Trim();
        await _stateStore.SaveAsync(_appState);
        HasCdk = true;
        CdkStatus = "CDK 已保存。";
    }

    [RelayCommand(CanExecute = nameof(HasCdk))]
    private async Task ClearCdkAsync()
    {
        _appState.MirrorChyanCdk = null;
        await _stateStore.SaveAsync(_appState);
        CdkInput = string.Empty;
        HasCdk = false;
        CdkStatus = "CDK 已清除。";
    }

    [RelayCommand]
    private void OpenMirrorChyanSite()
    {
        Process.Start(new ProcessStartInfo("https://mirrorchyan.com") { UseShellExecute = true });
    }

    // ---------------------------------------------------------------- OK-Manager updates

    /// <summary>Asks the user to confirm (title, message, confirm button). Set by the view.</summary>
    public Func<string, string, string, Task<bool>>? ConfirmHandler { get; set; }

    /// <summary>True while a project is installing or running, or the queue runs. Set by the main view model.</summary>
    public Func<bool>? IsWorkInProgress { get; set; }

    /// <summary>Raised when a newer version is found (also by the startup check).</summary>
    public event Action<AppUpdateInfo>? UpdateFound;

    public string CurrentVersionText => $"当前版本 v{AppUpdateService.CurrentVersion}";

    [ObservableProperty]
    private bool _autoCheckAppUpdate;

    [ObservableProperty]
    private string _updateStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(UpdateTitle))]
    [NotifyPropertyChangedFor(nameof(UpdateNotes))]
    [NotifyCanExecuteChangedFor(nameof(InstallAppUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenReleasePageCommand))]
    private AppUpdateInfo? _availableUpdate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckAppUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallAppUpdateCommand))]
    private bool _isCheckingUpdate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckAppUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallAppUpdateCommand))]
    private bool _isUpdating;

    [ObservableProperty]
    private double _updateProgress;

    public bool HasUpdate => AvailableUpdate is not null;

    public string UpdateTitle => AvailableUpdate is { } u
        ? $"新版本 {u.TagName}" + (u.PublishedAt is { } d ? $"（{d.ToLocalTime():yyyy-MM-dd}）" : string.Empty)
        : string.Empty;

    /// <summary>The changelog sections of the new versions, as plain text.</summary>
    public string UpdateNotes => AvailableUpdate is { } u ? FormatNotes(u.Notes) : string.Empty;

    // ---- 运行报告 ----

    public sealed record NumberOption(int Value, string Label)
    {
        public override string ToString() => Label;
    }

    public IReadOnlyList<NumberOption> ReportIntervals { get; } = new[] { 5, 10, 15, 30, 60 }
        .Select(s => new NumberOption(s, $"每 {s} 秒")).ToArray();

    public IReadOnlyList<NumberOption> StuckMinuteOptions { get; } = new[] { 2, 3, 5, 10, 15, 30 }
        .Select(m => new NumberOption(m, $"{m} 分钟")).ToArray();

    public IReadOnlyList<NumberOption> DailyResetHourOptions { get; } = Enumerable.Range(0, 24)
        .Select(h => new NumberOption(h, $"{h:D2}:00")).ToArray();

    /// <summary>Raised when the user changes the daily refresh hour.</summary>
    public event Action<int>? DailyResetHourChanged;

    private static NumberOption Closest(IReadOnlyList<NumberOption> options, int value)
        => options.OrderBy(o => Math.Abs(o.Value - value)).First();

    [ObservableProperty]
    private bool _runReportEnabled;

    [ObservableProperty]
    private NumberOption _selectedReportInterval;

    [ObservableProperty]
    private NumberOption _selectedStuckMinutes;

    [ObservableProperty]
    private NumberOption _selectedDailyResetHour;

    async partial void OnRunReportEnabledChanged(bool value)
    {
        if (_appState.RunReportEnabled == value) return;
        _appState.RunReportEnabled = value;
        await _stateStore.SaveAsync(_appState);
    }

    async partial void OnSelectedReportIntervalChanged(NumberOption value)
    {
        if (value is null || _appState.RunReportIntervalSeconds == value.Value) return;
        _appState.RunReportIntervalSeconds = value.Value;
        await _stateStore.SaveAsync(_appState);
    }

    async partial void OnSelectedStuckMinutesChanged(NumberOption value)
    {
        if (value is null || _appState.RunReportStuckMinutes == value.Value) return;
        _appState.RunReportStuckMinutes = value.Value;
        await _stateStore.SaveAsync(_appState);
    }

    async partial void OnSelectedDailyResetHourChanged(NumberOption value)
    {
        if (value is null || _appState.DailyResetHour == value.Value) return;
        _appState.DailyResetHour = value.Value;
        await _stateStore.SaveAsync(_appState);
        DailyResetHourChanged?.Invoke(value.Value);
    }

    async partial void OnAutoCheckAppUpdateChanged(bool value)
    {
        if (_appState.AutoCheckAppUpdate == value) return;
        _appState.AutoCheckAppUpdate = value;
        await _stateStore.SaveAsync(_appState);
    }

    /// <summary>Startup check: silent on errors and when up to date.</summary>
    public async Task CheckOnStartupAsync()
    {
        if (!_appState.AutoCheckAppUpdate) return;
        await CheckAsync(silent: true);
    }

    private bool CanCheckAppUpdate() => !IsCheckingUpdate && !IsUpdating;

    [RelayCommand(CanExecute = nameof(CanCheckAppUpdate))]
    private Task CheckAppUpdateAsync() => CheckAsync(silent: false);

    private async Task CheckAsync(bool silent)
    {
        IsCheckingUpdate = true;
        if (!silent) UpdateStatus = "正在检查更新...";
        try
        {
            var update = await _updateService.CheckForUpdateAsync();
            AvailableUpdate = update;
            if (update is null)
            {
                if (!silent) UpdateStatus = "已是最新版本。";
            }
            else
            {
                var sourcePart = string.IsNullOrWhiteSpace(update.SourceLabel) ? string.Empty : $"{update.SourceLabel}，";
                UpdateStatus = !update.CanApply
                    ? "该版本没有更新包，请前往发布页下载完整安装包。"
                    : $"发现新版本 {update.TagName}（{sourcePart}更新包 {FormatSize(update.DownloadSize)}）。";
                UpdateFound?.Invoke(update);
            }
        }
        catch (Exception ex)
        {
            if (!silent) UpdateStatus = $"检查更新失败: {ex.Message}";
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    private bool CanInstallAppUpdate() => AvailableUpdate?.CanApply == true && !IsCheckingUpdate && !IsUpdating;

    private static string FormatSize(long bytes)
        => bytes >= 1024 * 1024 ? $"{bytes / 1048576.0:F1} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    [RelayCommand(CanExecute = nameof(CanInstallAppUpdate))]
    private async Task InstallAppUpdateAsync()
    {
        if (AvailableUpdate is not { } update) return;

        var message = IsWorkInProgress?.Invoke() == true
            ? $"更新到 {update.TagName} 后 OK-Manager 会自动重启，正在运行的项目和队列将被停止。是否继续？"
            : $"更新到 {update.TagName} 后 OK-Manager 会自动重启。是否继续？";
        if (ConfirmHandler is not null && !await ConfirmHandler("更新 OK-Manager", message, "更新并重启"))
            return;

        IsUpdating = true;
        UpdateProgress = 0;
        try
        {
            var progress = new Progress<InstallProgressReport>(r =>
            {
                UpdateProgress = r.Percentage;
                UpdateStatus = r.TotalBytes > 0
                    ? $"{r.Stage} {FormatSize(r.BytesTransferred)} / {FormatSize(r.TotalBytes)}"
                    : r.Detail ?? r.Stage;
            });
            var payload = await _updateService.DownloadAsync(update, AppContext.BaseDirectory, progress);

            UpdateStatus = "正在替换文件...";
            UpdateProgress = 96;
            await Task.Run(() => AppUpdateService.ApplyUpdate(payload, AppContext.BaseDirectory));

            UpdateProgress = 100;
            UpdateStatus = "更新完成，正在重启...";
            await Dispatcher.UIThread.InvokeAsync(AppRestart.RestartApp);
        }
        catch (Exception ex)
        {
            UpdateStatus = $"更新失败: {ex.Message}";
            IsUpdating = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasUpdate))]
    private void OpenReleasePage()
    {
        var url = AvailableUpdate?.ReleaseUrl ?? $"https://github.com/{AppUpdateService.DefaultRepo}/releases/latest";
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    /// <summary>Changelog markdown to plain text: "## v1.2.3 (date)" headings and "- " bullets.</summary>
    public static string FormatNotes(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "（此版本没有更新说明）";
        var lines = markdown.Replace("\r\n", "\n").Split('\n').Select(line =>
        {
            var t = line.TrimEnd();
            if (t.StartsWith("### ")) return t[4..];
            if (t.StartsWith("## ")) return t[3..];
            if (t.StartsWith("- ") || t.StartsWith("* ")) return "• " + t[2..];
            return t;
        });
        return string.Join("\n", lines).Replace("**", string.Empty).Replace("`", string.Empty).Trim();
    }

    public static void ApplyTheme(string preference)
    {
        if (Application.Current is null) return;
        Application.Current.RequestedThemeVariant = preference switch
        {
            "Dark" => ThemeVariant.Dark,
            "Light" => ThemeVariant.Light,
            _ => ThemeVariant.Default
        };
    }
}
