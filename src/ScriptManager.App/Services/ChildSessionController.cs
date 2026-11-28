using System.Diagnostics;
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
        var env = _envService.CheckEnvironment(_pipeHost.IsAgentConnected);
        if (!env.IsReady)
        {
            throw new InvalidOperationException(
                "Windows 子会话环境未就绪，请先点击“一键修复”。" +
                string.Join(" ", env.DiagnosticMessages));
        }

        var pipeName = $"OKManager.ChildAgent.{Guid.NewGuid():N}";
        _pipeHost.StartListening(pipeName);

        var (width, height, matchPrimary) = _resolutionProvider();
        await _rdpHost.ConnectAsync(width, height, matchPrimary, showPreview, cancellationToken).ConfigureAwait(false);

        uint? childSessionId = null;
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

    public async Task EnsureConnectedWithAgentAsync(CancellationToken cancellationToken = default)
    {
        if (_rdpHost.State == ChildSessionConnectionState.Connected && _pipeHost.IsAgentConnected)
        {
            return;
        }

        await ConnectAsync(showPreview: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task DisconnectAsync()
    {
        _logs.LogInfo("child-session", "正在断开子会话并关闭运行代理...", "子会话");
        await _pipeHost.ShutdownAgentAsync().ConfigureAwait(false);
        await _rdpHost.DisconnectAsync().ConfigureAwait(false);
    }

    public void SetPreviewVisible(bool visible) => _rdpHost.SetPreviewVisible(visible);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pipeHost.Dispose();
        _rdpHost.Dispose();
    }
}
