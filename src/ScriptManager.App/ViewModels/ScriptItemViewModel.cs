using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ScriptManager.App.Services;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

/// <summary>
/// An entry of a project's queue dropdown: not in the queue, start the project normally (Task null),
/// or run one ok-script one-time task.
/// </summary>
public sealed record QueueTaskOption(bool InQueue, OkScriptTask? Task, string Label)
{
    public static readonly QueueTaskOption NotQueued = new(false, null, "不执行");
    public static readonly QueueTaskOption RunProject = new(true, null, "执行");

    /// <summary>Value saved in <see cref="InstalledScriptState.QueueTask"/>.</summary>
    public string? StateValue => !InQueue ? null : Task?.ClassName ?? string.Empty;

    public override string ToString() => Label;
}

/// <summary>An entry of the queue resolution dropdown; Resolution null = do not resize.</summary>
public sealed record ResolutionOption(GameResolution? Resolution, string Label)
{
    public static readonly ResolutionOption NoResize = new(null, "不调整分辨率");

    public static ResolutionOption For(GameResolution resolution) => new(resolution, resolution.ToString());

    public override string ToString() => Label;
}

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

        _savedQueueTask = state?.QueueTask;
        _lastReportPath = state?.LastReportPath is { } report && File.Exists(report) ? report : null;
        var options = new List<ResolutionOption> { ResolutionOption.NoResize };
        options.AddRange(GameResolution.Presets.Select(ResolutionOption.For));
        GameResolution? savedResize = null;
        if (GameResolution.TryParse(state?.QueueResize, out var parsed) && parsed is not null)
        {
            savedResize = parsed;
            if (!GameResolution.Presets.Contains(parsed)) options.Add(ResolutionOption.For(parsed));
        }
        ResolutionOptions = options;
        _selectedResolutionOption = options.First(o => o.Resolution == savedResize);

        RefreshInstallStatus();
    }

    public string Id => Manifest.Id;
    public string Name => Manifest.Name;
    public Bitmap? Icon => ProjectIcons.Load(Manifest.IconPath);
    public bool HasIcon => Icon is not null;

    /// <summary>Version shown after the title: the installed one, with the newer release when there is one.</summary>
    public string TitleVersion => !IsInstalled
        ? string.Empty
        : HasUpdate && LatestRelease is not null
            ? $"{InstalledVersion ?? "本地"} → {LatestRelease.TagName}"
            : InstalledVersion ?? string.Empty;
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
    [NotifyPropertyChangedFor(nameof(ShowInstallButton))]
    [NotifyPropertyChangedFor(nameof(TitleVersion))]
    private string? _installedVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionDisplay))]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    [NotifyPropertyChangedFor(nameof(ShowInstallButton))]
    [NotifyPropertyChangedFor(nameof(TitleVersion))]
    private ReleaseInfo? _latestRelease;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(VersionDisplay))]
    [NotifyPropertyChangedFor(nameof(ShowInstallButton))]
    [NotifyPropertyChangedFor(nameof(ShowStatusBadge))]
    [NotifyPropertyChangedFor(nameof(TitleVersion))]
    private bool _isInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(IsQueueWaiting))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(ShowStatusBadge))]
    private ScriptRunState _runState = ScriptRunState.Idle;

    [ObservableProperty]
    private double _progressPercent;

    /// <summary>report.html of the latest run; null until a run wrote one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    private string? _lastReportPath;

    public bool HasReport => LastReportPath is not null;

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

    /// <summary>
    /// 安装 sets up a missing install (for a git clone: its virtual environment and dependencies); 更新 updates it.
    /// A git update also syncs the dependencies, so there is no separate button for that.
    /// </summary>
    public string InstallButtonText => !IsInstalled
        ? "安装"
        : HasUpdate ? "更新" : "重新安装";

    /// <summary>The install button only when there is something to do: install or update (not reinstall).</summary>
    public bool ShowInstallButton => CanDownload && (!IsInstalled || HasUpdate);

    /// <summary>The status badge is hidden in the plain installed-and-idle state.</summary>
    public bool ShowStatusBadge => !(IsInstalled && RunState == ScriptRunState.Idle);

    /// <summary>True while the card is being dragged to a new position.</summary>
    [ObservableProperty]
    private bool _isDragging;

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
    public IReadOnlyList<OkScriptTask> OneTimeTasks { get; private set; } = Array.Empty<OkScriptTask>();

    public bool HasOneTimeTasks => OneTimeTasks.Count > 0;

    // ---- Queue: what the queue runs for this project, chosen in the card's dropdowns ----

    /// <summary>Saved choice (see <see cref="InstalledScriptState.QueueTask"/>), kept while its task is not listed yet.</summary>
    private string? _savedQueueTask;

    /// <summary>True while the dropdown options are rebuilt, so the rebuild is not saved as a user choice.</summary>
    public bool IsRefreshingQueueOptions { get; private set; }

    [ObservableProperty]
    private IReadOnlyList<QueueTaskOption> _queueTaskOptions = new[] { QueueTaskOption.NotQueued };

    private QueueTaskOption _selectedQueueTaskOption = QueueTaskOption.NotQueued;

    /// <summary>The queue dropdown's choice. Null writes (the ComboBox clearing while its list changes) are ignored.</summary>
    public QueueTaskOption? SelectedQueueTaskOption
    {
        get => _selectedQueueTaskOption;
        set
        {
            if (value is null || Equals(value, _selectedQueueTaskOption)) return;
            // Record the choice before PropertyChanged fires: its handler saves the state.
            if (!IsRefreshingQueueOptions)
            {
                _savedQueueTask = value.StateValue;
                QueueStatus = null;
            }
            SetProperty(ref _selectedQueueTaskOption, value);
            OnPropertyChanged(nameof(IsInQueue));
            OnPropertyChanged(nameof(IsNotInQueue));
            OnPropertyChanged(nameof(ShowResolution));
            OnPropertyChanged(nameof(IsQueueWaiting));
            OnPropertyChanged(nameof(QueueBadgeText));
        }
    }

    public IReadOnlyList<ResolutionOption> ResolutionOptions { get; }

    private ResolutionOption _selectedResolutionOption;

    public ResolutionOption? SelectedResolutionOption
    {
        get => _selectedResolutionOption;
        set
        {
            if (value is not null) SetProperty(ref _selectedResolutionOption, value);
        }
    }

    public bool IsInQueue => _selectedQueueTaskOption.InQueue;
    public bool IsNotInQueue => !IsInQueue;
    public OkScriptTask? QueueTask => _selectedQueueTaskOption.Task;
    public GameResolution? QueueResize => QueueTask is null ? null : _selectedResolutionOption.Resolution;
    public bool ShowResolution => QueueTask is not null;

    /// <summary>Value saved in <see cref="InstalledScriptState.QueueTask"/>.</summary>
    public string? QueueTaskStateValue => _savedQueueTask;
    public string? QueueResizeStateValue => _selectedResolutionOption.Resolution?.ToString();

    /// <summary>Result of this project in the current/last queue run; null = not run yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueBadgeText))]
    [NotifyPropertyChangedFor(nameof(IsQueueWaiting))]
    private QueueItemStatus? _queueStatus;

    /// <summary>In the queue and not running: drawn with the "queued" card style.</summary>
    public bool IsQueueWaiting => IsInQueue && !IsRunning;

    public string QueueBadgeText => QueueStatus switch
    {
        QueueItemStatus.Running => "队列执行中",
        QueueItemStatus.Succeeded => "队列已完成",
        QueueItemStatus.Failed => "队列执行失败",
        QueueItemStatus.Cancelled => "队列已取消",
        _ => "已加入队列"
    };

    public void RefreshOneTimeTasks()
    {
        OneTimeTasks = IsInstalled ? OkScriptTaskService.LoadTasks(InstallDirectory) : Array.Empty<OkScriptTask>();
        OnPropertyChanged(nameof(OneTimeTasks));
        OnPropertyChanged(nameof(HasOneTimeTasks));

        // ok-script projects list their tasks; other projects can only be started normally.
        var options = new List<QueueTaskOption> { QueueTaskOption.NotQueued };
        if (HasOneTimeTasks)
            options.AddRange(OneTimeTasks.Select(t => new QueueTaskOption(true, t, t.ClassName)));
        else
            options.Add(QueueTaskOption.RunProject);

        IsRefreshingQueueOptions = true;
        try
        {
            QueueTaskOptions = options;
            SelectedQueueTaskOption = options.FirstOrDefault(o => o.StateValue == _savedQueueTask) ?? QueueTaskOption.NotQueued;
        }
        finally
        {
            IsRefreshingQueueOptions = false;
        }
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
