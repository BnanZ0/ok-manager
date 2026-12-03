using System.Diagnostics;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.App.Services;

public sealed class ChildSessionController : IChildSessionController, IDisposable
{
    private readonly AppPaths _paths;
    private readonly LogHubService _logs;
    private readonly ChildSessionEnvironmentService _envService;
    private readonly RdpChildSessionHost _rdpHost;
    private readonly ChildSessionPipeHost _pipeHost;
    private readonly Func<(int Width, int Height, bool MatchPrimary)> _resolutionProvider;
    private readonly Func<IReadOnlyCollection<string>> _blockedTasksProvider;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private StartupAppsLogonGuard? _startupGuard;

    private bool _disposed;

    public ChildSessionConnectionState ConnectionState => _rdpHost.State;
    public bool IsAgentConnected => _pipeHost.IsAgentConnected;

    public event Action<ChildSessionConnectionState, string>? StateChanged;
    public event Action<bool>? PreviewVisibilityChanged;
    public event Action<bool>? AgentConnectionChanged;

    public ChildSessionController(
        AppPaths paths,
        LogHubService logs,
        ChildSessionEnvironmentService envService,
        RdpChildSessionHost rdpHost,
        ChildSessionPipeHost pipeHost,
        Func<(int Width, int Height, bool MatchPrimary)> resolutionProvider,
        Func<IReadOnlyCollection<string>> blockedTasksProvider)
    {
        _paths = paths;
        _logs = logs;
        _envService = envService;
        _rdpHost = rdpHost;
        _pipeHost = pipeHost;
        _resolutionProvider = resolutionProvider;
        _blockedTasksProvider = blockedTasksProvider;

        // A previous run may have crashed while startup apps were suppressed.
        if (!StartupAppsLogonGuard.RestorePending())
            _logs.LogWarning("child-session", "部分开机启动项或计划任务未能恢复，将在下次启动时重试。", "子会话");

        _rdpHost.StateChanged += (state, msg) =>
        {
            _logs.LogInfo("child-session", msg, "子会话RDP");
            StateChanged?.Invoke(state, msg);
        };

        _rdpHost.PreviewVisibilityChanged += visible => PreviewVisibilityChanged?.Invoke(visible);
        _pipeHost.AgentConnectionChanged += connected => AgentConnectionChanged?.Invoke(connected);
    }

    public ChildSessionEnvironmentStatus CheckEnvironment()
        => _envService.CheckEnvironment(_pipeHost.IsAgentConnected);

    public async Task<(bool Success, string Message)> RepairEnvironmentAsync(CancellationToken cancellationToken = default)
    {
        var systemSupport = ChildSessionEnvironmentService.CheckSystemSupport();
        if (!systemSupport.IsSupported)
        {
            var unsupportedMsg = Loc.Format("Child_UnsupportedAlertMessage", systemSupport.OsDisplayName);
            _logs.LogWarning("child-session", unsupportedMsg, "环境修复");
            return (false, unsupportedMsg);
        }

        var currentExe = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName
            ?? throw new InvalidOperationException("无法获取当前程序路径。");

        _logs.LogInfo("child-session", "开始修复 Windows 子会话环境...", "环境修复");
        var result = await _envService.RepairWithElevationAsync(currentExe, cancellationToken).ConfigureAwait(false);
        if (result.Success)
            _logs.LogInfo("child-session", result.Message, "环境修复");
        else
            _logs.LogError("child-session", result.Message, "环境修复");

        return result;
    }

    public async Task ConnectAsync(bool showPreview = false, CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ConnectInternalAsync(showPreview, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task EnsureConnectedWithAgentAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_rdpHost.State == ChildSessionConnectionState.Connected && _pipeHost.IsAgentConnected)
            {
                return;
            }

            await ConnectInternalAsync(showPreview: false, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task ConnectInternalAsync(bool showPreview, CancellationToken cancellationToken)
    {
        var env = _envService.CheckEnvironment(_pipeHost.IsAgentConnected);
        if (!env.IsSystemVersionSupported)
        {
            throw new InvalidOperationException(
                Loc.Format("Child_UnsupportedAlertMessage", env.SystemVersionDisplay));
        }

        if (!env.IsReady)
        {
            throw new InvalidOperationException(
                "Windows 子会话环境未就绪，请先点击“一键修复”。" +
                string.Join(" ", env.DiagnosticMessages));
        }

        try
        {
            var pipeName = $"OKManager.ChildAgent.{Guid.NewGuid():N}";
            _pipeHost.StartListening(pipeName);

            var (width, height, matchPrimary) = _resolutionProvider();
            uint? childSessionId = null;

            // Suppress startup apps (Run keys and Startup folders) while the child session's explorer.exe
            // initializes. The guard restores the settings itself after HoldDuration or on disconnect/exit.
            _startupGuard?.Dispose();
            _startupGuard = new StartupAppsLogonGuard(GetTasksToBlock());
            if (_startupGuard.FailedTasks.Count > 0)
                _logs.LogWarning("child-session", $"未能临时禁用计划任务: {string.Join(", ", _startupGuard.FailedTasks)}", "子会话");

            await _rdpHost.ConnectAsync(width, height, matchPrimary, showPreview, cancellationToken).ConfigureAwait(false);

            var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                childSessionId = ChildSessionEnvironmentService.TryGetChildSessionId();
                if (childSessionId.HasValue && _rdpHost.State == ChildSessionConnectionState.Connected)
                {
                    break;
                }
                await Task.Delay(400, cancellationToken).ConfigureAwait(false);
            }

            if (!childSessionId.HasValue)
            {
                throw new TimeoutException("RDP 连接后等待 Windows 子会话 ID 超时。");
            }

            _logs.LogInfo("child-session", $"子会话 #{childSessionId.Value} 已就绪，正在启动子会话代理...", "子会话");

            var currentExe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
            var launchDeadline = DateTimeOffset.UtcNow.AddSeconds(15);
            (bool Success, string Message) launchResult = (false, "尚未尝试启动。");

            while (DateTimeOffset.UtcNow < launchDeadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                launchResult = await ChildSessionProcessLauncher.LaunchWithElevationFallbackAsync(
                    childSessionId.Value,
                    _paths.AgentExecutablePath,
                    pipeName,
                    currentExe,
                    cancellationToken).ConfigureAwait(false);

                if (launchResult.Success)
                    break;

                if (!launchResult.Message.Contains("尚未找到交互式桌面进程", StringComparison.OrdinalIgnoreCase))
                    break;

                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }

            if (!launchResult.Success)
            {
                _logs.LogWarning("child-session", launchResult.Message, "子会话");
                throw new InvalidOperationException(launchResult.Message);
            }

            _logs.LogInfo("child-session", launchResult.Message, "子会话");

            var connected = await _pipeHost.WaitForAgentAsync(TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
            if (!connected)
            {
                throw new TimeoutException("子会话代理已启动，但在超时时间内未通过命名管道连接回主程序。");
            }
        }
        catch
        {
            await DisconnectInternalAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task DisconnectAsync()
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisconnectInternalAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task DisconnectInternalAsync()
    {
        _startupGuard?.Dispose();
        _startupGuard = null;

        var childSessionId = _pipeHost.AgentSessionId ?? ChildSessionEnvironmentService.TryGetChildSessionId();
        var hasActiveConnection = _pipeHost.IsAgentConnected
            || _rdpHost.State is ChildSessionConnectionState.Connected or ChildSessionConnectionState.Connecting
            || childSessionId.HasValue;

        if (!hasActiveConnection)
        {
            _pipeHost.StopListening();
            return;
        }

        _logs.LogInfo("child-session", "正在断开子会话并关闭运行代理...", "子会话");
        await _pipeHost.ShutdownAgentAsync().ConfigureAwait(false);
        await _rdpHost.DisconnectAsync().ConfigureAwait(false);

        if (childSessionId.HasValue)
        {
            if (ChildSessionEnvironmentService.TryLogoffSession(childSessionId.Value, wait: false))
            {
                _logs.LogInfo("child-session", $"已请求注销并关闭子会话 #{childSessionId.Value}。", "子会话");
            }

            var deadline = DateTimeOffset.UtcNow.AddSeconds(3);
            while (DateTimeOffset.UtcNow < deadline && ChildSessionEnvironmentService.TryGetChildSessionId() == childSessionId.Value)
            {
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The selected tasks that are still eligible. state.json is writable without elevation, so it must not
    /// be able to make this elevated app disable arbitrary (e.g. SYSTEM) tasks.
    /// </summary>
    private IReadOnlyList<string> GetTasksToBlock()
    {
        var selected = _blockedTasksProvider();
        if (selected.Count == 0) return [];
        try
        {
            return new LogonTaskService().ListUserLogonTasks()
                .Select(t => t.Path)
                .Where(p => selected.Contains(p, StringComparer.OrdinalIgnoreCase))
                .ToList();
        }
        catch (Exception ex)
        {
            _logs.LogWarning("child-session", $"读取登录计划任务失败: {ex.Message}", "子会话");
            return [];
        }
    }

    public void SetPreviewVisible(bool visible) => _rdpHost.SetPreviewVisible(visible);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _startupGuard?.Dispose();
        _startupGuard = null;
        _pipeHost.Dispose();
        _rdpHost.Dispose();
        _lifecycleLock.Dispose();
    }
}
