using CommunityToolkit.Mvvm.ComponentModel;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public sealed record SessionModeOption(ExecutionSessionMode Mode, string Label)
{
    public override string ToString() => Label;
}

public partial class ScriptItemViewModel : ViewModelBase
{
    public static readonly SessionModeOption MainDesktopOption = new(ExecutionSessionMode.MainDesktop, "主桌面");
    public static readonly SessionModeOption ChildSessionOption = new(ExecutionSessionMode.ChildSession, "子会话");

    public ScriptManifest Manifest { get; }
    private readonly AppPaths _paths;

    public ScriptItemViewModel(ScriptManifest manifest, InstalledScriptState? state, AppPaths paths)
    {
        Manifest = manifest;
        _paths = paths;

        InstalledVersion = state?.InstalledVersion;
        var initialMode = state?.PreferredSessionMode is { } preferred &&
                          (preferred == ExecutionSessionMode.MainDesktop || manifest.SupportsChildSession)
            ? preferred
            : manifest.DefaultSessionMode;

        AvailableSessionModes = manifest.SupportsChildSession
            ? new[] { MainDesktopOption, ChildSessionOption }
            : new[] { MainDesktopOption };

        _selectedSessionModeOption = initialMode == ExecutionSessionMode.ChildSession && manifest.SupportsChildSession
            ? ChildSessionOption
            : MainDesktopOption;

        RefreshInstallStatus();
    }

    public string Id => Manifest.Id;
    public string Name => Manifest.Name;
    public string Description => Manifest.Description;
    public string Category => Manifest.Category;
    public string SourceSummary => IsLocal
        ? $"本地: {InstallDirectory}"
        : UsesGit
            ? $"Git Clone: {InstallDirectory}"
            : DescribeSource(Manifest.Source);

    public static string DescribeSource(DownloadSource source) => source.Type switch
    {
        DownloadSourceType.MirrorChyan => $"Mirror酱: {source.ResourceId}",
        DownloadSourceType.Local => "本地已有安装",
        DownloadSourceType.GitCheckout => "本地 Git Clone",
        DownloadSourceType.GitHubRelease => $"GitHub 仓库: {source.Repo}",
        _ => $"直链下载: {source.DirectUrl}"
    };
    public bool RequiresAdmin => Manifest.RequiresAdmin;
    public bool UsesMirrorChyan => Manifest.Source.Type == DownloadSourceType.MirrorChyan;
    public bool IsLocal => Manifest.Source.Type == DownloadSourceType.Local;
    public bool UsesGit => Manifest.Source.Type == DownloadSourceType.GitCheckout;
    public bool CanDownload => !IsLocal;
    public bool SupportsChildSession => Manifest.SupportsChildSession;
    public string InstallDirectory => _paths.ResolveInstallDirectory(Manifest);
    public string ExecutablePath => _paths.ResolveExecutablePath(Manifest);

    public IReadOnlyList<SessionModeOption> AvailableSessionModes { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSessionMode))]
    private SessionModeOption _selectedSessionModeOption;

    public ExecutionSessionMode SelectedSessionMode => SelectedSessionModeOption.Mode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionDisplay))]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    private string? _installedVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionDisplay))]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    private ReleaseInfo? _latestRelease;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(VersionDisplay))]
    private bool _isInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    private ScriptRunState _runState = ScriptRunState.Idle;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string _statusMessage = "就绪";

    public bool IsBusy => RunState is ScriptRunState.CheckingUpdate or ScriptRunState.Installing
        or ScriptRunState.Stopping or ScriptRunState.Uninstalling;
    public bool IsRunning => RunState == ScriptRunState.Running;
    public bool CanStart => IsInstalled && RunState is ScriptRunState.Idle or ScriptRunState.Error;
    public bool CanStop => RunState == ScriptRunState.Running;
    public bool CanRemove => !IsBusy && !IsRunning;

    public bool HasUpdate =>
        LatestRelease is not null &&
        (!IsInstalled || !string.Equals(NormalizeVersion(InstalledVersion), NormalizeVersion(LatestRelease.Version), StringComparison.OrdinalIgnoreCase));

    public string VersionDisplay
    {
        get
        {
            var local = IsInstalled ? (InstalledVersion ?? "已安装（本地）") : "未安装";
            return LatestRelease is null
                ? local
                : $"{local}  ->  最新版本: {LatestRelease.TagName}";
        }
    }

    public string InstallButtonText => UsesGit
        ? (IsInstalled && HasUpdate ? "更新" : "同步依赖")
        : !IsInstalled
            ? "安装"
            : HasUpdate ? "更新" : "重新安装";

    public string StatusBadgeText => RunState switch
    {
        ScriptRunState.Running => "运行中",
        ScriptRunState.Installing => "安装中...",
        ScriptRunState.CheckingUpdate => "检查中...",
        ScriptRunState.Stopping => "正在停止...",
        ScriptRunState.Uninstalling => "卸载中...",
        ScriptRunState.Error => "出错",
        _ => IsInstalled ? "已安装" : "未安装"
    };

    public void RefreshInstallStatus()
    {
        IsInstalled = File.Exists(ExecutablePath);
        RefreshOneTimeTasks();
    }

    /// <summary>One-time tasks from the ok-script project's config.py; empty for other projects.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOneTimeTasks))]
    private IReadOnlyList<OkScriptTask> _oneTimeTasks = Array.Empty<OkScriptTask>();

    /// <summary>Task the queue runs with <c>-t</c>; defaults to the first one.</summary>
    [ObservableProperty]
    private OkScriptTask? _selectedOneTimeTask;

    public bool HasOneTimeTasks => OneTimeTasks.Count > 0;

    public void RefreshOneTimeTasks()
    {
        var tasks = IsInstalled ? OkScriptTaskService.LoadTasks(InstallDirectory) : Array.Empty<OkScriptTask>();
        var previous = SelectedOneTimeTask;
        OneTimeTasks = tasks;
        SelectedOneTimeTask = tasks.FirstOrDefault(t => previous is not null && t.ClassName == previous.ClassName && t.Module == previous.Module)
                              ?? tasks.FirstOrDefault();
    }

    public static string NormalizeVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return string.Empty;
        return version.Trim().TrimStart('v', 'V');
    }

    public static string FormatSessionMode(ExecutionSessionMode mode) => mode switch
    {
        ExecutionSessionMode.ChildSession => "子会话",
        _ => "主桌面"
    };
}
