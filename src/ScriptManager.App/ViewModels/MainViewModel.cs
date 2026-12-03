using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.App.Services;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Core.Services.RunAdapters;
using ScriptManager.Win32;

namespace ScriptManager.App.ViewModels;

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly LogHubService _logHub;
    private readonly GitHubReleaseService _gitHubReleaseService;
    private readonly MirrorChyanService _mirrorChyanService;
    private readonly ReleaseResolverService _releaseService;
    private readonly GitCheckoutService _gitCheckoutService;
    private readonly PyAppifyUpdateService _pyAppifyService;
    private readonly InstallerService _installerService;
    private readonly MainDesktopScriptRunner _mainRunner;
    private readonly ChildSessionPipeHost _pipeHost;
    private readonly ChildSessionEnvironmentService _childEnvService;
    private readonly RdpChildSessionHost _rdpHost;
    private readonly ChildSessionController _childController;
    private readonly ChildSessionScriptRunner _childRunner;
    private readonly ScriptExecutionCoordinator _coordinator;
    private readonly AppUpdateService _appUpdateService;
    private readonly EmulatorDiscoveryService _emulatorDiscovery;
    private readonly EmulatorManagerService _emulatorManager;
    private readonly InstalledAppDiscoveryService _appDiscovery;
    private readonly GameDiscoveryService _gameDiscovery;
    private readonly RunHistoryStoreService _runHistoryStore;
    private readonly ScriptRunAdapterRegistry _runAdapters = new();
    private readonly WindowsStartupService _windowsStartupService = new();
    private readonly ChildSessionSystemSupport _childSystemSupport;
    private readonly DateTimeOffset _appStartedAt = DateTimeOffset.Now;

    private CancellationTokenSource? _queueCts;
    private DispatcherTimer? _dayRolloverTimer;
    private DispatcherTimer? _autoRunTimer;
    private DateOnly _lastLogicalDate;
    private bool _allowOnStartAutoRun = true;
    private bool _isAutoRunCheckActive;
    private bool _shutdownPending;
    private Task? _initializeTask;
    private bool _disposed;

    public AppPaths Paths { get; }
    public ManifestService ManifestService { get; }
    public StateStoreService StateStore { get; }
    public AppState AppState { get; }

    public ScriptsViewModel ScriptsVm { get; }
    public QueueViewModel QueueVm { get; }
    public ReportsViewModel ReportsVm { get; }
    public LogsViewModel LogsVm { get; }
    public ChildSessionViewModel ChildSessionVm { get; }
    public EmulatorViewModel EmulatorVm { get; }
    public SettingsViewModel SettingsVm { get; }

    public MainViewModel()
    {
        Paths = new AppPaths();
        ManifestService = new ManifestService(Paths);
        StateStore = new StateStoreService(Paths);
        AppState = new AppState();
        Loc.SetLanguage(AppState.LanguagePreference);
        _statusBarText = Loc.Get("Common_Ready");

        _logHub = new LogHubService(Paths);
        _gitHubReleaseService = new GitHubReleaseService();
        _mirrorChyanService = new MirrorChyanService(() => AppState.MirrorChyanCdk);
        _gitCheckoutService = new GitCheckoutService(_logHub);
        _pyAppifyService = new PyAppifyUpdateService(_logHub);
        _releaseService = new ReleaseResolverService(
            _gitHubReleaseService, _mirrorChyanService, _gitCheckoutService, _pyAppifyService, Paths);
        _installerService = new InstallerService(Paths, _logHub);
        _mainRunner = new MainDesktopScriptRunner(Paths, _logHub, new Win32ProcessJobFactory(), new WindowCapturer());
        _pipeHost = new ChildSessionPipeHost(_logHub);
        _childEnvService = new ChildSessionEnvironmentService();
        _childSystemSupport = ChildSessionEnvironmentService.CheckSystemSupport();
        _rdpHost = new RdpChildSessionHost();

        QueueVm = new QueueViewModel();
        ScriptsVm = new ScriptsViewModel(Paths, ManifestService, StateStore, AppState, QueueVm, _childSystemSupport.IsSupported);
        _runHistoryStore = new RunHistoryStoreService(Paths);
        ReportsVm = new ReportsViewModel(Paths, _runHistoryStore, () => AppState.DailyResetHour);
        LogsVm = new LogsViewModel(Paths);
        ChildSessionVm = new ChildSessionViewModel(StateStore, AppState, _childSystemSupport);
        _emulatorDiscovery = new EmulatorDiscoveryService();
        _emulatorManager = new EmulatorManagerService(_emulatorDiscovery, _logHub);
        _appDiscovery = new InstalledAppDiscoveryService();
        _gameDiscovery = new GameDiscoveryService();
        EmulatorVm = new EmulatorViewModel(_emulatorManager, msg => StatusBarText = msg);
        _appUpdateService = new AppUpdateService(Paths, _gitHubReleaseService, _mirrorChyanService);
        SettingsVm = new SettingsViewModel(StateStore, AppState, _appUpdateService);

        _childController = new ChildSessionController(
            Paths,
            _logHub,
            _childEnvService,
            _rdpHost,
            _pipeHost,
            () =>
            {
                var preset = ChildSessionVm.SelectedResolution;
                return preset is null
                    ? (1920, 1080, false)
                    : (preset.Width, preset.Height, preset.MatchPrimary);
            },
            () => AppState.ChildSessionBlockedTasks.ToArray());

        _childRunner = new ChildSessionScriptRunner(Paths, _logHub, _pipeHost, _childController);
        _coordinator = new ScriptExecutionCoordinator(
            new IScriptSessionRunner[] { _mainRunner, _childRunner }, _logHub, Paths, () => AppState.GetRunMonitorOptions());

        LogsVm.EnsureScriptFilter("child-session");
        LogsVm.EnsureScriptFilter(EmulatorManagerService.LogScriptId);

        _logHub.EntryLogged += entry =>
        {
            if (Dispatcher.UIThread.CheckAccess())
                LogsVm.AppendEntry(entry);
            else
                Dispatcher.UIThread.Post(() => LogsVm.AppendEntry(entry));
        };

        WireHandlers();
        Loc.LanguageChanged += OnLanguageChanged;

        CurrentPage = ScriptsVm;
        ActiveNavKey = "Scripts";
    }

    private void OnLanguageChanged(AppLanguage _)
    {
        void Refresh()
        {
            if (_disposed) return;
            OnPropertyChanged(nameof(WindowTitle));
            SettingsVm.RefreshLocalization();
            ScriptsVm.RefreshLocalization();
            QueueVm.RefreshLocalization();
            ReportsVm.RefreshLocalization();
            LogsVm.RefreshLocalization();
            ChildSessionVm.RefreshLocalization();
            EmulatorVm.RefreshLocalization();
            StatusBarText = Loc.Get("Common_Ready");
        }

        if (Dispatcher.UIThread.CheckAccess())
            Refresh();
        else
            Dispatcher.UIThread.Post(Refresh);
    }

    /// <summary>
    /// Loads saved state and manifests off the UI thread so the window opens immediately,
    /// then runs shortcut app discovery, game detection, emulator scan, and update checks asynchronously.
    /// </summary>
    public Task InitializeAsync() => _initializeTask ??= InitializeCoreAsync();

    private async Task InitializeCoreAsync()
    {
        var (loadedState, manifestResult) = await Task.Run(() =>
        {
            Paths.EnsureDirectoriesExist();
            var state = StateStore.Load();
            var manifests = ManifestService.LoadAll();
            foreach (var manifest in manifests.Manifests)
            {
                ProjectIcons.Load(manifest.IconPath);
            }
            return (state, manifests);
        }).ConfigureAwait(false);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_disposed) return;

            AppState.CopyFrom(loadedState);
            SettingsVm.ApplyLoadedState();
            ChildSessionVm.ApplyLoadedState();
            QueueVm.ApplyLoadedState(AppState.QueueAutoRunMode, AppState.ShutdownAfterQueue);
            ScriptsVm.ApplyManifests(manifestResult);

            foreach (var script in ScriptsVm.Scripts)
            {
                LogsVm.EnsureScriptFilter(script.Id);
            }

            _logHub.LogInfo("system", Loc.Format("Main_StartedLog", Loc.AppName, ScriptsVm.Scripts.Count), Loc.Get("Common_System"));
            AnnounceVersionChange();
            StartDayRolloverMonitor();
        });

        if (_disposed) return;

        var paths = Paths;
        _ = Task.Run(() =>
        {
            RunMonitor.DeleteExpiredReports(paths);
            _runHistoryStore.PruneExpired();
        }); // also after each run
        _ = SyncWindowsStartupInBackgroundAsync();
        _ = InitializeReportsAndAutoRunAsync();
        _ = RunStartupDiscoveryAsync(manifestResult.Manifests);
        _ = RefreshChildEnvironmentAsync();
        _ = EmulatorVm.RefreshAsync();
        _ = SettingsVm.CheckOnStartupAsync();
    }

    private async Task SyncWindowsStartupInBackgroundAsync()
    {
        if (ChildSessionEnvironmentService.IsCurrentProcessInChildSession())
            return;

        var enabled = AppState.AutoStartWithWindows;
        var (success, error) = await Task.Run(() => _windowsStartupService.Sync(enabled)).ConfigureAwait(false);
        if (!success && !string.IsNullOrWhiteSpace(error))
        {
            _logHub.LogWarning("system", Loc.Format("Settings_AutoStartSyncFailed", error), Loc.Get("Common_System"));
        }
    }

    private async Task InitializeReportsAndAutoRunAsync()
    {
        try
        {
            await ReportsVm.RefreshAsync();
        }
        catch
        {
            // Continue starting auto-run monitor even if history load fails.
        }

        if (_disposed) return;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_disposed) return;
            StartAutoRunMonitor();
            _ = EvaluateAutoRunAsync();
        });
    }

    private async Task RunStartupDiscoveryAsync(IReadOnlyList<ScriptManifest> catalog)
    {
        try
        {
            var (detectedApps, detectedGames) = await Task.Run(() =>
            {
                var shortcuts = _appDiscovery.ScanShortcuts();
                var apps = _appDiscovery.DiscoverApps(catalog, shortcuts);
                var games = _gameDiscovery.DiscoverInstalledGames(catalog, shortcuts);
                return (apps, games);
            }).ConfigureAwait(false);

            if (_disposed) return;

            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (_disposed) return;

                var added = await ScriptsVm.AddDetectedLocalProjectsAsync(detectedApps);
                foreach (var item in added)
                {
                    _logHub.LogInfo(item.Id, $"从系统快捷方式自动检测到已安装项目「{item.Name}」: {item.InstallDirectory}", "系统");
                }

                if (added.Count > 0)
                {
                    StatusBarText = added.Count == 1
                        ? Loc.Format("Main_DetectedAppOne", added[0].Name)
                        : Loc.Format("Main_DetectedAppMany", added.Count);
                }

                ScriptsVm.UpdateDetectedGames(detectedGames);
                if (detectedGames.Count > 0)
                {
                    _logHub.LogInfo("system", $"检测到本机已安装游戏进程: {string.Join("、", detectedGames.OrderBy(g => g, StringComparer.OrdinalIgnoreCase))}", "系统");
                }
            });
        }
        catch (Exception ex)
        {
            _logHub.LogWarning("system", $"启动扫描已安装应用与游戏时出错: {ex.Message}", "系统");
        }
    }

    /// <summary>Tells the user once that OK-Manager was updated (or downgraded) since the last start.</summary>
    private void AnnounceVersionChange()
    {
        var current = AppUpdateService.CurrentVersion;
        var previous = AppState.LastRunVersion;
        if (string.Equals(previous, current, StringComparison.OrdinalIgnoreCase)) return;

        if (previous is not null)
        {
            StatusBarText = Loc.Format("Main_UpdatedFromTo", Loc.AppName, previous, current);
            _logHub.LogInfo("system", StatusBarText, Loc.Get("Common_System"));
        }
        AppState.LastRunVersion = current;
        _ = StateStore.SaveAsync(AppState);
    }

    private void WireHandlers()
    {
        ScriptsVm.CheckUpdateHandler = CheckUpdateAsync;
        ScriptsVm.InstallOrUpdateHandler = InstallOrUpdateAsync;
        ScriptsVm.StartScriptHandler = StartScriptAsync;
        ScriptsVm.StopScriptHandler = StopScriptAsync;
        ScriptsVm.RefreshEmulatorsHandler = () => EmulatorVm.RefreshAsync();
        ScriptsVm.ValidateCdkHandler = async cdk =>
        {
            var update = await _appUpdateService.ValidateMirrorChyanCdkAsync(cdk);
            if (update is not null)
            {
                SettingsVm.ApplyDiscoveredUpdate(update);
            }
        };
        EmulatorVm.InstancesUpdated += instances => ScriptsVm.SyncEmulatorInstances(instances);
        ScriptsVm.ProjectAdded += script =>
        {
            LogsVm.EnsureScriptFilter(script.Id);
            StatusBarText = Loc.Format("Main_ProjectAdded", script.Name);
        };

        SettingsVm.IsWorkInProgress = () =>
            QueueVm.IsQueueRunning || ScriptsVm.Scripts.Any(s => s.IsBusy || s.IsRunning);
        SettingsVm.UpdateFound += update =>
        {
            StatusBarText = Loc.Format("Main_AppUpdateFound", Loc.AppName, update.TagName);
            _logHub.LogInfo("system", StatusBarText, Loc.Get("Common_System"));
        };
        SettingsVm.AutoStartChanged += async enabled =>
        {
            if (ChildSessionEnvironmentService.IsCurrentProcessInChildSession())
                return (true, null);

            var result = await Task.Run(() => _windowsStartupService.Sync(enabled));
            if (!result.Success && !string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                _logHub.LogWarning("system", Loc.Format("Settings_AutoStartSyncFailed", result.ErrorMessage), Loc.Get("Common_System"));
            }
            return result;
        };
        SettingsVm.DailyResetHourChanged += _ =>
        {
            _lastLogicalDate = DailyResetSchedule.GetLogicalDate(DateTimeOffset.Now, AppState.DailyResetHour);
            ReportsVm.Regroup();
        };
        ReportsVm.HistoryUpdated += entries =>
        {
            if (QueueVm.IsQueueRunning) return;
            var today = DailyResetSchedule.GetLogicalDate(DateTimeOffset.Now, AppState.DailyResetHour);
            var latestToday = DailyResetSchedule.GetLatestItemPerScriptForDay(entries, today, AppState.DailyResetHour);
            ScriptsVm.ApplyDailyRunStatus(latestToday);
        };

        QueueVm.RunQueueHandler = RunQueueAsync;
        QueueVm.StopQueueHandler = StopQueueAsync;
        QueueVm.AutoRunModeChanged += async mode =>
        {
            AppState.QueueAutoRunMode = mode;
            var elapsed = DateTimeOffset.Now - _appStartedAt;
            _allowOnStartAutoRun = mode switch
            {
                QueueAutoRunMode.ImmediateOnStart => false,
                QueueAutoRunMode.After15MinutesOnStart => elapsed < QueueAutoRunScheduler.After15MinutesDelay,
                QueueAutoRunMode.After1HourOnStart => elapsed < QueueAutoRunScheduler.After1HourDelay,
                _ => true
            };
            await StateStore.SaveAsync(AppState);
        };
        QueueVm.ShutdownAfterQueueChanged += async enabled =>
        {
            AppState.ShutdownAfterQueue = enabled;
            await StateStore.SaveAsync(AppState);
            if (!enabled && _shutdownPending)
            {
                _shutdownPending = false;
                if (SystemPowerService.CancelShutdown())
                {
                    QueueVm.QueueStatusText = Loc.Get("Queue_ShutdownCancelled");
                    StatusBarText = QueueVm.QueueStatusText;
                    _logHub.LogInfo("system", QueueVm.QueueStatusText, Loc.Get("Common_System"));
                }
            }
        };

        ChildSessionVm.CheckEnvironmentHandler = RefreshChildEnvironmentAsync;
        ChildSessionVm.RepairEnvironmentHandler = RepairChildEnvironmentAsync;
        ChildSessionVm.ConnectHandler = ConnectChildSessionAsync;
        ChildSessionVm.DisconnectHandler = DisconnectChildSessionAsync;
        ChildSessionVm.SetPreviewVisibilityHandler = visible => _childController.SetPreviewVisible(visible);

        _childController.StateChanged += (state, msg) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                ChildSessionVm.ConnectionState = state;
                ChildSessionVm.StatusMessage = msg;
                StatusBarText = msg;
            });
        };

        _childController.PreviewVisibilityChanged += visible =>
        {
            Dispatcher.UIThread.Post(() => ChildSessionVm.IsPreviewVisible = visible);
        };

        _childController.AgentConnectionChanged += connected =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                ChildSessionVm.IsAgentConnected = connected;
                _ = RefreshChildEnvironmentAsync();
            });
        };
    }

    private async Task CheckUpdateAsync(ScriptItemViewModel item)
    {
        item.RunState = ScriptRunState.CheckingUpdate;
        item.StatusMessage = Loc.Get("Main_CheckingLatest");
        StatusBarText = Loc.Format("Main_CheckingProjectUpdate", item.Name);

        try
        {
            if (string.IsNullOrWhiteSpace(item.InstalledVersion) &&
                _releaseService.TryReadLocalInstalledVersion(item.Manifest) is { } localVersion)
            {
                item.InstalledVersion = localVersion;
                await ScriptsVm.SaveScriptStateAsync(item);
            }

            var release = await _releaseService.CheckLatestReleaseAsync(item.Manifest);
            item.LatestRelease = release;
            item.RefreshInstallStatus();
            item.RunState = ScriptRunState.Idle;
            item.StatusMessage = item.HasUpdate
                ? Loc.Format("Main_NewVersionDetail", release.TagName, release.AssetName)
                : Loc.Format("Main_UpToDateVersion", release.TagName);
            _logHub.LogInfo(item.Id, $"检测到最新版本: {release.TagName} -> {release.AssetName}", "更新检查");
            StatusBarText = $"{item.Name}: {item.StatusMessage}";
        }
        catch (Exception ex)
        {
            item.RunState = ScriptRunState.Error;
            item.StatusMessage = Loc.Format("Settings_CheckUpdateFailed", ex.Message);
            _logHub.LogError(item.Id, $"检查更新失败: {ex.Message}", "更新检查");
            StatusBarText = Loc.Format("Main_CheckUpdateFailedStatus", item.Name);
        }
    }

    /// <summary>Set by the main window: shows the modal install window and completes when it closes.</summary>
    public Func<InstallDialogViewModel, Task>? ShowInstallDialogHandler { get; set; }

    /// <summary>Set by the main window: shows a modal single-button alert (title, message).</summary>
    public Func<string, string, Task>? ShowAlertHandler { get; set; }

    private async Task<InstallResult> InstallOrUpdateAsync(ScriptItemViewModel item)
    {
        using var cts = new CancellationTokenSource();
        var ct = cts.Token;
        var dialog = new InstallDialogViewModel(item.Name, cts);
        var dialogClosed = ShowInstallDialogHandler?.Invoke(dialog) ?? Task.CompletedTask;

        item.RunState = ScriptRunState.Installing;
        item.ProgressPercent = 0;
        item.StatusMessage = Loc.Get("Install_FetchingVersion");
        StatusBarText = Loc.Format("Main_InstallingProject", item.Name);

        try
        {
            var progress = new Progress<InstallProgressReport>(report =>
            {
                item.ProgressPercent = report.Percentage;
                item.StatusMessage = string.IsNullOrWhiteSpace(report.Detail)
                    ? $"{report.Stage} ({report.Percentage:F0}%)"
                    : $"{report.Stage}: {report.Detail}";
                dialog.Report(report);
            });

            string installedVersion;
            if (item.UsesGit)
            {
                // Local git clone: an update pulls the code and syncs dependencies; 安装 (no virtual
                // environment yet) creates it and installs the dependencies.
                var checkout = item.InstallDirectory;
                if (item.IsInstalled && item.HasUpdate && item.LatestRelease is { } target)
                {
                    dialog.SetStage(Loc.Format("Main_UpdatingTo", target.TagName));
                    await _gitCheckoutService.UpdateAsync(item.Manifest, target, progress, ct);
                }
                else
                {
                    dialog.SetStage(Loc.Get("Main_InstallingDeps"));
                    await _gitCheckoutService.SyncDependenciesAsync(item.Manifest, progress, ct);
                }
                installedVersion = await _gitCheckoutService.GetCurrentVersionAsync(checkout, ct);
            }
            else if (_releaseService.FindIncrementalApp(item.Manifest) is { } pyApp)
            {
                // Installed from GitHub or Local pyappify: update incrementally with git instead of downloading the package.
                var release = item.LatestRelease is { AssetName: "pyappify" } known
                    ? known
                    : await _pyAppifyService.CheckLatestAsync(item.Manifest, pyApp, ct);
                item.LatestRelease = release;
                dialog.SetStage(Loc.Format("Main_IncrementalUpdatingTo", release.TagName));
                await _pyAppifyService.UpdateAsync(item.Manifest, pyApp, release.TagName, progress, ct);
                installedVersion = release.TagName;
            }
            else
            {
                var release = item.LatestRelease is { AssetDownloadUrl.Length: > 0 } known
                    ? known
                    : await _releaseService.CheckLatestReleaseAsync(item.Manifest, ct);
                item.LatestRelease = release;
                var installManifest = _releaseService.CreateInstallManifest(item.Manifest, release);
                dialog.SetStage(Loc.Format("Main_PreparingDownload", release.TagName));
                await _installerService.InstallAsync(installManifest, release, progress, ct);
                installedVersion = release.TagName;
            }

            item.InstalledVersion = installedVersion;
            item.RefreshInstallStatus();
            await ScriptsVm.SaveScriptStateAsync(item);

            item.ProgressPercent = 100;
            item.RunState = ScriptRunState.Idle;
            item.StatusMessage = Loc.Format("Main_InstalledVersion", installedVersion);
            StatusBarText = Loc.Format("Main_ProjectReady", item.Name, installedVersion);

            dialog.RequestClose();
            await dialogClosed;
            return InstallResult.Success;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            item.RefreshInstallStatus();
            item.ProgressPercent = 0;
            item.RunState = ScriptRunState.Idle;
            item.StatusMessage = Loc.Get("Main_InstallCancelled");
            _logHub.LogInfo(item.Id, "用户取消了下载安装。", "安装器");
            StatusBarText = Loc.Format("Main_InstallCancelledStatus", item.Name);

            dialog.RequestClose();
            await dialogClosed;
            return InstallResult.WasCancelled;
        }
        catch (Exception ex)
        {
            item.RunState = ScriptRunState.Error;
            item.StatusMessage = Loc.Format("Main_InstallFailedFmt", ex.Message);
            _logHub.LogError(item.Id, $"安装失败: {ex.Message}", "安装器");
            StatusBarText = Loc.Format("Main_InstallFailedStatus", item.Name);

            // Keep the window open showing the error until the user closes it.
            dialog.Fail(ex.Message);
            await dialogClosed;
            return InstallResult.Failed(ex.Message);
        }
    }

    private async Task StartScriptAsync(ScriptItemViewModel item)
    {
        if (!item.CanStart) return;

        var mode = item.SupportsDesktop && item.DesktopTargetEnabled
            ? item.SelectedSessionMode
            : ExecutionSessionMode.MainDesktop;
        var modeText = ScriptItemViewModel.FormatSessionMode(mode);
        item.RunState = ScriptRunState.Running;
        item.StatusMessage = Loc.Format("Main_RunningInMode", modeText);
        StatusBarText = Loc.Format("Main_StartedInMode", item.Name, modeText);

        var startedAt = DateTimeOffset.Now;
        ScriptRunResult result;
        try
        {
            result = await _coordinator.RunAsync(item.Manifest, mode);
            await ScriptsVm.RecordReportAsync(item, result.ReportPath);
        }
        finally
        {
            if (mode == ExecutionSessionMode.ChildSession && !QueueVm.IsQueueRunning && !_pipeHost.HasRunningScripts)
            {
                await DisconnectChildSessionAsync();
            }
        }

        var endedAt = DateTimeOffset.Now;
        item.RunState = result.ErrorMessage is not null ? ScriptRunState.Error : ScriptRunState.Idle;
        item.StatusMessage = result.WasCancelled
            ? Loc.Get("Main_ManuallyStopped")
            : result.ErrorMessage is not null
                ? Loc.Format("Main_ErrorFmt", result.ErrorMessage)
                : Loc.Format("Main_ExitedWithCode", result.ExitCode);
        StatusBarText = $"{item.Name}: {item.StatusMessage}";

        var itemStatus = result.WasCancelled
            ? RunHistoryItemStatus.Cancelled
            : result.ExitCode == 0 && result.ErrorMessage is null
                ? RunHistoryItemStatus.Succeeded
                : RunHistoryItemStatus.Failed;
        var historyItem = new RunHistoryItem
        {
            ScriptId = item.Id,
            ScriptName = item.Name,
            TargetName = modeText,
            StartedAt = startedAt,
            EndedAt = endedAt,
            Status = itemStatus,
            ExitCode = result.ExitCode,
            IssueCount = result.IssueCount,
            ErrorMessage = result.ErrorMessage,
            ReportPath = result.ReportPath
        };
        await RecordRunHistoryAsync(isQueueRun: false, startedAt, endedAt, result.WasCancelled, new[] { historyItem });
    }

    private async Task StopScriptAsync(ScriptItemViewModel item)
    {
        item.RunState = ScriptRunState.Stopping;
        item.StatusMessage = Loc.Get("Main_StoppingProcessTree");
        await _coordinator.StopAsync(item.Id);
    }

    private async Task RunQueueAsync()
    {
        if (QueueVm.IsQueueRunning) return;

        // Snapshot: projects whose queue dropdown is set to run and have not completed yet, in card order,
        // grouping child-session projects together once a child session is active so it is started at most once.
        var allQueued = ScriptsVm.QueuedScripts;
        if (allQueued.Count == 0) return;

        var rawQueued = allQueued.Where(s => !s.IsQueueCompleted).ToList();
        if (rawQueued.Count == 0)
        {
            QueueVm.QueueStatusText = Loc.Get("Main_QueueAllAlreadyDone");
            StatusBarText = QueueVm.QueueStatusText;
            return;
        }

        var childSessionAlreadyActive = _childController.IsAgentConnected
            || _childController.ConnectionState == ChildSessionConnectionState.Connected;
        var queued = QueueExecutionOrder.Order(
            rawQueued,
            s => s.CanStart && HasChildSessionTarget(s),
            childSessionAlreadyActive);

        if (!queued.SequenceEqual(rawQueued))
        {
            var orderText = string.Join(" → ", queued.Select(s => s.Name));
            _logHub.LogInfo("system", $"已优先合并子会话项目以复用同一子会话，执行顺序：{orderText}", "队列");
        }

        QueueVm.IsQueueRunning = true;
        _queueCts = new CancellationTokenSource();
        var ct = _queueCts.Token;
        var failed = false;
        var usedChildSession = false;
        var queueStartedAt = DateTimeOffset.Now;
        var runItems = new List<RunHistoryItem>();

        foreach (var script in ScriptsVm.Scripts)
        {
            if (!script.IsQueueCompleted)
                script.QueueStatus = null;
        }
        foreach (var script in queued)
        {
            script.QueueStatus = QueueItemStatus.Pending;
            if (script.RunState == ScriptRunState.Error)
                script.RunState = ScriptRunState.Idle;
        }

        try
        {
            QueueVm.QueueStatusText = Loc.Format("Main_QueueRunningCount", queued.Count);

            for (var i = 0; i < queued.Count; i++)
            {
                var script = queued[i];
                if (ct.IsCancellationRequested)
                {
                    script.QueueStatus = QueueItemStatus.Cancelled;
                    var now = DateTimeOffset.Now;
                    runItems.Add(new RunHistoryItem
                    {
                        ScriptId = script.Id,
                        ScriptName = script.Name,
                        TargetName = script.TargetSummaryText,
                        TaskName = script.QueueTask?.ClassName,
                        StartedAt = now,
                        EndedAt = now,
                        Status = RunHistoryItemStatus.Cancelled,
                        ExitCode = -1
                    });
                    continue;
                }

                if (!script.CanStart)
                {
                    script.QueueStatus = QueueItemStatus.Failed;
                    script.StatusMessage = script.IsInstalled ? Loc.Get("Main_QueueSkipBusy") : Loc.Get("Main_QueueSkipNotInstalled");
                    failed = true;
                    var now = DateTimeOffset.Now;
                    runItems.Add(new RunHistoryItem
                    {
                        ScriptId = script.Id,
                        ScriptName = script.Name,
                        TargetName = script.TargetSummaryText,
                        TaskName = script.QueueTask?.ClassName,
                        StartedAt = now,
                        EndedAt = now,
                        Status = RunHistoryItemStatus.Failed,
                        ExitCode = -1,
                        ErrorMessage = script.StatusMessage
                    });
                    continue;
                }

                var targets = script.ResolveExecutionTargets();
                if (targets.Count == 0)
                {
                    script.QueueStatus = QueueItemStatus.Failed;
                    script.RunState = ScriptRunState.Error;
                    script.StatusMessage = Loc.Get("Main_QueueSkipNoTarget");
                    failed = true;
                    var now = DateTimeOffset.Now;
                    runItems.Add(new RunHistoryItem
                    {
                        ScriptId = script.Id,
                        ScriptName = script.Name,
                        TargetName = Loc.Get("Main_TargetUnselected"),
                        TaskName = script.QueueTask?.ClassName,
                        StartedAt = now,
                        EndedAt = now,
                        Status = RunHistoryItemStatus.Failed,
                        ExitCode = -1,
                        ErrorMessage = script.StatusMessage
                    });
                    continue;
                }

                var task = script.QueueTask;
                var resize = script.QueueResize;
                var taskText = task is null ? string.Empty
                    : resize is null ? Loc.Format("Main_QueueTaskPart", task.ClassName) : Loc.Format("Main_QueueTaskResizePart", task.ClassName, resize);
                // ok-script: run the chosen task in console mode and exit when it is done.
                var arguments = task is null ? null : OkScriptTaskService.AppendTaskArguments(script.Manifest.Arguments, task, resize);
                // Other projects may name a separate unattended command line for the queue (三月七: main).
                var runManifest = task is null ? ManifestService.CreateQueueRunManifest(script.Manifest) : script.Manifest;

                script.QueueStatus = QueueItemStatus.Running;
                script.RunState = ScriptRunState.Running;

                var scriptFailed = false;
                var scriptCancelled = false;
                string? lastError = null;

                for (var tIndex = 0; tIndex < targets.Count; tIndex++)
                {
                    if (ct.IsCancellationRequested)
                    {
                        scriptCancelled = true;
                        break;
                    }

                    var target = targets[tIndex];
                    var stepPrefix = targets.Count > 1 ? $"[{tIndex + 1}/{targets.Count}] " : string.Empty;
                    var nextEmulatorKey = ResolveNextEmulatorKey(queued, i, targets, tIndex);
                    var targetStartedAt = DateTimeOffset.Now;

                    ScriptRunResult result;
                    if (target.Kind == ExecutionTargetKind.Desktop)
                    {
                        var mode = target.SessionMode;
                        if (mode == ExecutionSessionMode.ChildSession)
                        {
                            usedChildSession = true;
                        }

                        var targetText = target.ShortDisplayName;
                        script.StatusMessage = Loc.Format("Main_QueueExecutingItem", stepPrefix, taskText, targetText);
                        QueueVm.QueueStatusText = Loc.Format("Main_QueueStatusExecuting", script.Name, stepPrefix, taskText, targetText);

                        PreparedScriptRun? prepared = null;
                        try
                        {
                            prepared = await _runAdapters.PrepareAsync(
                                runManifest, script.InstallDirectory, target, arguments, isQueueRun: true, _logHub, ct);
                            result = await _coordinator.RunAsync(prepared.Manifest, mode, prepared.ArgumentsOverride, ct);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            result = new ScriptRunResult(script.Id, -1, WasCancelled: true);
                        }
                        catch (Exception ex)
                        {
                            _logHub.LogError(script.Id, $"准备或运行失败（{target.DisplayName}）: {ex.Message}", "队列");
                            result = new ScriptRunResult(script.Id, -1, WasCancelled: false, ErrorMessage: ex.Message);
                        }
                        finally
                        {
                            prepared?.Dispose();
                        }
                    }
                    else
                    {
                        result = await RunEmulatorTargetAsync(
                            script, runManifest, target.EmulatorInstance!, arguments, stepPrefix, taskText, nextEmulatorKey, ct);
                    }

                    var targetEndedAt = DateTimeOffset.Now;
                    await ScriptsVm.RecordReportAsync(script, result.ReportPath);

                    var itemStatus = result.WasCancelled
                        ? RunHistoryItemStatus.Cancelled
                        : result.ExitCode == 0 && result.ErrorMessage is null
                            ? RunHistoryItemStatus.Succeeded
                            : RunHistoryItemStatus.Failed;
                    runItems.Add(new RunHistoryItem
                    {
                        ScriptId = script.Id,
                        ScriptName = script.Name,
                        TargetName = target.ShortDisplayName,
                        TaskName = task?.ClassName,
                        StartedAt = targetStartedAt,
                        EndedAt = targetEndedAt,
                        Status = itemStatus,
                        ExitCode = result.ExitCode,
                        IssueCount = result.IssueCount,
                        ErrorMessage = result.ErrorMessage ?? (itemStatus == RunHistoryItemStatus.Failed ? Loc.Format("Main_ExitCodeFmt", result.ExitCode) : null),
                        ReportPath = result.ReportPath
                    });

                    if (result.WasCancelled)
                    {
                        scriptCancelled = true;
                        break;
                    }

                    if (result.ExitCode != 0 || result.ErrorMessage is not null)
                    {
                        scriptFailed = true;
                        lastError = result.ErrorMessage ?? Loc.Format("Main_ExecFailedFmt", target.ShortDisplayName, result.ExitCode);
                    }
                }

                if (scriptCancelled)
                {
                    script.QueueStatus = QueueItemStatus.Cancelled;
                    script.RunState = ScriptRunState.Idle;
                    script.StatusMessage = Loc.Get("Main_Stopped");
                    continue;
                }

                if (!scriptFailed)
                {
                    script.QueueStatus = QueueItemStatus.Succeeded;
                    script.RunState = ScriptRunState.Idle;
                    script.StatusMessage = targets.Count > 1
                        ? Loc.Format("Main_CompletedAllTargets", targets.Count)
                        : Loc.Get("Main_CompletedExit0");
                }
                else
                {
                    failed = true;
                    script.QueueStatus = QueueItemStatus.Failed;
                    script.RunState = ScriptRunState.Error;
                    script.StatusMessage = lastError ?? Loc.Get("Main_ExecFailed");
                }

                if (usedChildSession &&
                    !HasRemainingChildSessionTarget(queued, i + 1) &&
                    !_pipeHost.HasRunningScripts)
                {
                    await DisconnectChildSessionAsync();
                    usedChildSession = false;
                }
            }

            // Projects not reached after a stop.
            foreach (var script in queued.Where(s => s.QueueStatus == QueueItemStatus.Pending))
            {
                script.QueueStatus = QueueItemStatus.Cancelled;
            }

            if (ct.IsCancellationRequested)
                QueueVm.QueueStatusText = Loc.Get("Main_QueueStopped");
            else if (!failed)
                QueueVm.QueueStatusText = Loc.Get("Main_QueueAllDone");
            else
                QueueVm.QueueStatusText = Loc.Get("Main_QueuePartialFailed");
            StatusBarText = QueueVm.QueueStatusText;
        }
        finally
        {
            var wasCancelled = ct.IsCancellationRequested;
            if (usedChildSession && !_pipeHost.HasRunningScripts)
            {
                await DisconnectChildSessionAsync();
            }

            QueueVm.IsQueueRunning = false;
            _queueCts?.Dispose();
            _queueCts = null;

            if (runItems.Count > 0)
            {
                await RecordRunHistoryAsync(
                    isQueueRun: true,
                    queueStartedAt,
                    DateTimeOffset.Now,
                    wasCancelled,
                    runItems);
            }

            if (!wasCancelled && runItems.Count > 0 && QueueVm.ShutdownAfterQueue)
            {
                const int delaySeconds = 30;
                var (ok, err) = SystemPowerService.ScheduleShutdown(delaySeconds, Loc.Get("Queue_ShutdownComment"));
                if (ok)
                {
                    _shutdownPending = true;
                    QueueVm.QueueStatusText = Loc.Format("Queue_ShutdownScheduled", delaySeconds);
                    StatusBarText = QueueVm.QueueStatusText;
                    _logHub.LogInfo("system", QueueVm.QueueStatusText, Loc.Get("Common_System"));
                }
                else
                {
                    var msg = Loc.Format("Queue_ShutdownFailed", err ?? string.Empty);
                    QueueVm.QueueStatusText = msg;
                    StatusBarText = msg;
                    _logHub.LogError("system", msg, Loc.Get("Common_System"));
                }
            }
        }
    }

    private async Task<ScriptRunResult> RunEmulatorTargetAsync(
        ScriptItemViewModel script,
        ScriptManifest runManifest,
        EmulatorInstanceInfo instance,
        string? arguments,
        string stepPrefix,
        string taskText,
        string? nextEmulatorKey,
        CancellationToken ct)
    {
        var label = $"{instance.BrandName} #{instance.Index}";
        var startedByUs = false;
        PreparedScriptRun? prepared = null;

        try
        {
            var current = await _emulatorManager.GetInstanceStatusAsync(instance, ct) ?? instance;
            if (current.Status != EmulatorInstanceStatus.Online)
            {
                script.StatusMessage = Loc.Format("Main_QueueStartingEmulator", stepPrefix, label);
                QueueVm.QueueStatusText = Loc.Format("Main_QueueStatusStartingEmulator", label, script.Name);

                current = await _emulatorManager.StartInstanceAsync(
                    current,
                    status => Dispatcher.UIThread.Post(() =>
                        EmulatorVm.UpdateInstanceInfo(current with { Status = status })),
                    ct);
                startedByUs = true;
                Dispatcher.UIThread.Post(() => EmulatorVm.UpdateInstanceInfo(current));
            }

            script.StatusMessage = Loc.Format("Main_QueueExecutingItem", stepPrefix, taskText, label);
            QueueVm.QueueStatusText = Loc.Format("Main_QueueStatusExecuting", script.Name, stepPrefix, taskText, label);

            var liveTarget = ExecutionTarget.Emulator(current);
            prepared = await _runAdapters.PrepareAsync(
                runManifest, script.InstallDirectory, liveTarget, arguments, isQueueRun: true, _logHub, ct);

            return await _coordinator.RunAsync(
                prepared.Manifest, ExecutionSessionMode.MainDesktop, prepared.ArgumentsOverride, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new ScriptRunResult(script.Id, -1, WasCancelled: true);
        }
        catch (Exception ex)
        {
            _logHub.LogError(script.Id, $"模拟器「{label}」执行失败: {ex.Message}", "队列");
            return new ScriptRunResult(script.Id, -1, WasCancelled: false, ErrorMessage: ex.Message);
        }
        finally
        {
            prepared?.Dispose();

            if (startedByUs &&
                !ct.IsCancellationRequested &&
                !string.Equals(nextEmulatorKey, instance.InstanceKey, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    script.StatusMessage = Loc.Format("Main_QueueStoppingEmulator", stepPrefix, label);
                    var stopped = await _emulatorManager.StopInstanceAsync(
                        instance,
                        status => Dispatcher.UIThread.Post(() =>
                            EmulatorVm.UpdateInstanceInfo(instance with { Status = status })),
                        CancellationToken.None);
                    Dispatcher.UIThread.Post(() => EmulatorVm.UpdateInstanceInfo(stopped));
                }
                catch (Exception ex)
                {
                    _logHub.LogWarning(script.Id, $"关闭模拟器「{label}」时出现异常: {ex.Message}", "模拟器");
                }
            }
        }
    }

    private static string? ResolveNextEmulatorKey(
        IReadOnlyList<ScriptItemViewModel> queued,
        int scriptIndex,
        IReadOnlyList<ExecutionTarget> currentTargets,
        int targetIndex)
    {
        if (targetIndex + 1 < currentTargets.Count)
        {
            var next = currentTargets[targetIndex + 1];
            return next.Kind == ExecutionTargetKind.Emulator ? next.EmulatorInstance?.InstanceKey : null;
        }

        if (scriptIndex + 1 < queued.Count)
        {
            var nextTargets = queued[scriptIndex + 1].ResolveExecutionTargets();
            if (nextTargets.Count > 0 && nextTargets[0].Kind == ExecutionTargetKind.Emulator)
                return nextTargets[0].EmulatorInstance?.InstanceKey;
        }

        return null;
    }

    private static bool HasChildSessionTarget(ScriptItemViewModel script)
        => script.ResolveExecutionTargets().Any(t =>
            t.Kind == ExecutionTargetKind.Desktop && t.SessionMode == ExecutionSessionMode.ChildSession);

    private static bool HasRemainingChildSessionTarget(IReadOnlyList<ScriptItemViewModel> queued, int startIndex)
    {
        for (var i = startIndex; i < queued.Count; i++)
        {
            if (queued[i].CanStart && HasChildSessionTarget(queued[i]))
            {
                return true;
            }
        }

        return false;
    }

    private async Task StopQueueAsync()
    {
        QueueVm.QueueStatusText = Loc.Get("Main_QueueStopping");
        _queueCts?.Cancel();
        await _coordinator.StopAllAsync();
    }

    private async Task RefreshChildEnvironmentAsync()
    {
        var status = await Task.Run(() => _childController.CheckEnvironment());
        await Dispatcher.UIThread.InvokeAsync(() => ChildSessionVm.ApplyEnvironmentStatus(status));
    }

    private async Task RepairChildEnvironmentAsync()
    {
        ChildSessionVm.StatusMessage = Loc.Get("Main_ChildRepairing");
        var (success, message) = await _childController.RepairEnvironmentAsync();
        await RefreshChildEnvironmentAsync();
        ChildSessionVm.StatusMessage = message;
        StatusBarText = success ? Loc.Get("Main_ChildRepairDone") : message;
    }

    private async Task ConnectChildSessionAsync()
    {
        ChildSessionVm.ConnectionState = ChildSessionConnectionState.Connecting;
        ChildSessionVm.StatusMessage = Loc.Get("Main_ChildConnecting");
        try
        {
            await _childController.ConnectAsync(showPreview: false);
            await RefreshChildEnvironmentAsync();
            ChildSessionVm.ConnectionState = ChildSessionConnectionState.Connected;
            ChildSessionVm.StatusMessage = Loc.Get("Main_ChildConnected");
        }
        catch (Exception ex)
        {
            ChildSessionVm.ConnectionState = ChildSessionConnectionState.Error;
            ChildSessionVm.StatusMessage = ex.Message;
            _logHub.LogError("child-session", $"子会话连接失败: {ex.Message}", "子会话");
        }
    }

    private async Task DisconnectChildSessionAsync()
    {
        await _childController.DisconnectAsync();
        await RefreshChildEnvironmentAsync();
        ChildSessionVm.ConnectionState = ChildSessionConnectionState.Disconnected;
        ChildSessionVm.IsPreviewVisible = false;
        ChildSessionVm.StatusMessage = Loc.Get("Main_ChildDisconnected");
    }

    private async Task RecordRunHistoryAsync(
        bool isQueueRun,
        DateTimeOffset startedAt,
        DateTimeOffset endedAt,
        bool wasCancelled,
        IReadOnlyList<RunHistoryItem> items)
    {
        try
        {
            var (outcome, summary) = RunHistoryStoreService.Summarize(isQueueRun, wasCancelled, items);
            var entry = new RunHistoryEntry
            {
                IsQueueRun = isQueueRun,
                StartedAt = startedAt,
                EndedAt = endedAt,
                Outcome = outcome,
                Summary = summary,
                Items = items.ToList()
            };
            await _runHistoryStore.AddAsync(entry);
            ReportsVm.PrependRun(entry);
        }
        catch (Exception ex)
        {
            _logHub.LogWarning("system", $"保存运行历史失败: {ex.Message}", "运行报告");
        }
    }

    [ObservableProperty]
    private ViewModelBase _currentPage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScriptsSelected))]
    [NotifyPropertyChangedFor(nameof(IsReportsSelected))]
    [NotifyPropertyChangedFor(nameof(IsLogsSelected))]
    [NotifyPropertyChangedFor(nameof(IsChildSessionSelected))]
    [NotifyPropertyChangedFor(nameof(IsEmulatorSelected))]
    [NotifyPropertyChangedFor(nameof(IsSettingsSelected))]
    private string _activeNavKey = "Scripts";

    [ObservableProperty]
    private string _statusBarText;

    public string WindowTitle => Loc.Format("App_WindowTitle", AppUpdateService.CurrentVersion);

    public bool IsScriptsSelected => ActiveNavKey == "Scripts";
    public bool IsReportsSelected => ActiveNavKey == "Reports";
    public bool IsLogsSelected => ActiveNavKey == "Logs";
    public bool IsChildSessionSelected => ActiveNavKey == "ChildSession";
    public bool IsEmulatorSelected => ActiveNavKey == "Emulator";
    public bool IsSettingsSelected => ActiveNavKey == "Settings";

    [RelayCommand]
    private void SelectScripts()
    {
        ActiveNavKey = "Scripts";
        CurrentPage = ScriptsVm;
    }

    [RelayCommand]
    private void SelectReports()
    {
        ActiveNavKey = "Reports";
        CurrentPage = ReportsVm;
        _ = ReportsVm.RefreshAsync();
    }

    [RelayCommand]
    private void SelectLogs()
    {
        ActiveNavKey = "Logs";
        CurrentPage = LogsVm;
    }

    [RelayCommand]
    private async Task SelectChildSessionAsync()
    {
        if (!_childSystemSupport.IsSupported)
        {
            var title = Loc.Get("Child_UnsupportedAlertTitle");
            var message = Loc.Format("Child_UnsupportedAlertMessage", _childSystemSupport.OsDisplayName);
            StatusBarText = message;
            if (ShowAlertHandler is not null)
            {
                await ShowAlertHandler(title, message);
            }
            return;
        }

        ActiveNavKey = "ChildSession";
        CurrentPage = ChildSessionVm;
        _ = RefreshChildEnvironmentAsync();
    }

    [RelayCommand]
    private void SelectEmulator()
    {
        ActiveNavKey = "Emulator";
        CurrentPage = EmulatorVm;
        _ = EmulatorVm.RefreshAsync();
    }

    [RelayCommand]
    private void SelectSettings()
    {
        SettingsVm.Reload();
        _ = SettingsVm.LoadLogonTasksAsync();
        ActiveNavKey = "Settings";
        CurrentPage = SettingsVm;
    }

    private void StartDayRolloverMonitor()
    {
        _lastLogicalDate = DailyResetSchedule.GetLogicalDate(DateTimeOffset.Now, AppState.DailyResetHour);
        _dayRolloverTimer?.Stop();
        _dayRolloverTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _dayRolloverTimer.Tick += (_, _) =>
        {
            var currentDay = DailyResetSchedule.GetLogicalDate(DateTimeOffset.Now, AppState.DailyResetHour);
            if (currentDay != _lastLogicalDate)
            {
                _lastLogicalDate = currentDay;
                _allowOnStartAutoRun = true;
                ReportsVm.Regroup();
            }
        };
        _dayRolloverTimer.Start();
    }

    private void StartAutoRunMonitor()
    {
        _autoRunTimer?.Stop();
        _autoRunTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _autoRunTimer.Tick += (_, _) => _ = EvaluateAutoRunAsync();
        _autoRunTimer.Start();
    }

    private async Task EvaluateAutoRunAsync()
    {
        if (_disposed || _isAutoRunCheckActive) return;
        _isAutoRunCheckActive = true;
        try
        {
            var mode = QueueVm.AutoRunMode;
            if (mode == QueueAutoRunMode.Never) return;

            var now = DateTimeOffset.Now;
            var idle = mode == QueueAutoRunMode.After15MinutesIdle
                ? SystemIdleService.GetIdleTime()
                : TimeSpan.Zero;

            var isAnyScriptBusy = ScriptsVm.Scripts.Any(s => s.IsBusy || s.IsRunning);
            var shouldRun = QueueAutoRunScheduler.ShouldTrigger(
                mode,
                _appStartedAt,
                now,
                idle,
                AppState.DailyResetHour,
                AppState.LastAutoQueueRunLogicalDate,
                hasPendingQueuedTasks: QueueVm.PendingCount > 0,
                isQueueRunning: QueueVm.IsQueueRunning,
                isAnyScriptBusy: isAnyScriptBusy,
                allowOnStartModes: _allowOnStartAutoRun);

            if (!shouldRun) return;

            var today = DailyResetSchedule.GetLogicalDate(now, AppState.DailyResetHour);
            AppState.LastAutoQueueRunLogicalDate = QueueAutoRunScheduler.FormatLogicalDate(today);
            await StateStore.SaveAsync(AppState);

            var modeLabel = QueueVm.SelectedAutoRunOption?.Label ?? mode.ToString();
            _logHub.LogInfo("system", Loc.Format("Queue_AutoRunTriggeredLog", modeLabel), Loc.Get("Common_System"));
            await RunQueueAsync();
        }
        catch (Exception ex)
        {
            _logHub.LogWarning("system", $"自动队列调度检查异常: {ex.Message}", Loc.Get("Common_System"));
        }
        finally
        {
            _isAutoRunCheckActive = false;
        }
    }

    public bool HasRunningTasks => QueueVm.IsQueueRunning || ScriptsVm.Scripts.Any(s => s.IsRunning);

    public async Task ShutdownAsync()
    {
        _queueCts?.Cancel();
        await _coordinator.StopAllAsync();
        await _childController.DisconnectAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loc.LanguageChanged -= OnLanguageChanged;
        _dayRolloverTimer?.Stop();
        _dayRolloverTimer = null;
        _autoRunTimer?.Stop();
        _autoRunTimer = null;
        _queueCts?.Dispose();
        _mainRunner.Dispose();
        _childController.Dispose();
        _installerService.Dispose();
        _appUpdateService.Dispose();
        _mirrorChyanService.Dispose();
        _gitHubReleaseService.Dispose();
        _logHub.Dispose();
    }
}
