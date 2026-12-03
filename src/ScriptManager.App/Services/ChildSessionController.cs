using System.Diagnostics;
using Microsoft.Win32;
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
        Func<(int Width, int Height, bool MatchPrimary)> resolutionProvider)
    {
        _paths = paths;
        _logs = logs;
        _envService = envService;
        _rdpHost = rdpHost;
        _pipeHost = pipeHost;
        _resolutionProvider = resolutionProvider;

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

            // Suppress HKCU/HKLM Run startup apps while the child session's explorer.exe initializes
            // (Windows 11 delays Run-key processing by ~10s after logon, so hold the guard briefly
            // and always restore it after ~15s or on disconnect/exit).
            _startupGuard?.Dispose();
            _startupGuard = new StartupAppsLogonGuard();
            var guard = _startupGuard;
            _ = Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ => guard.Dispose(), TaskScheduler.Default);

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

    public void SetPreviewVisible(bool visible) => _rdpHost.SetPreviewVisible(visible);

    private sealed class StartupAppsLogonGuard : IDisposable
    {
        private const string PolicyPath = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        private readonly List<(RegistryKey Root, string Name, object? Previous)> _saved = new();
        private int _disposed;

        public StartupAppsLogonGuard()
        {
            Apply(Registry.CurrentUser, "DisableCurrentUserRun");
            Apply(Registry.LocalMachine, "DisableLocalMachineRun");
        }

        private void Apply(RegistryKey root, string valueName)
        {
            try
            {
                using var key = root.CreateSubKey(PolicyPath);
                if (key is null) return;
                _saved.Add((root, valueName, key.GetValue(valueName)));
                key.SetValue(valueName, 1, RegistryValueKind.DWord);
            }
            catch
            {
                // Best effort (e.g. if not elevated for HKLM).
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            foreach (var (root, name, prev) in _saved)
            {
                try
                {
                    using var key = root.OpenSubKey(PolicyPath, writable: true);
                    if (key is null) continue;
                    if (prev is null)
                        key.DeleteValue(name, throwOnMissingValue: false);
                    else
                        key.SetValue(name, prev);
                }
                catch
                {
                    // Best effort.
                }
            }
        }
    }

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
