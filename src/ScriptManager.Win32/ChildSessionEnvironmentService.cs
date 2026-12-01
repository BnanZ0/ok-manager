using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using ScriptManager.Core.Models;

namespace ScriptManager.Win32;

/// <summary>
/// Checks and repairs Windows Child Session prerequisites (x64, WTSEnableChildSessions,
/// TermService, Schedule) and launches the lightweight runner agent inside the child session.
/// </summary>
public sealed class ChildSessionEnvironmentService
{
    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public ChildSessionEnvironmentStatus CheckEnvironment(bool isAgentConnected = false)
    {
        var diagnostics = new List<string>();
        var is64Bit = Environment.Is64BitOperatingSystem;
        if (!is64Bit)
            diagnostics.Add("需要 64 位 Windows 操作系统。");

        var isAdmin = IsAdministrator();

        bool childEnabled = false;
        try
        {
            if (!WTSIsChildSessionsEnabled(out childEnabled))
            {
                var err = Marshal.GetLastWin32Error();
                diagnostics.Add($"查询子会话状态失败（Win32 错误码 {err}）。");
            }
            else if (!childEnabled)
            {
                diagnostics.Add("Windows 子会话功能尚未启用（WTSEnableChildSessions 为关闭）。");
            }
        }
        catch (Exception ex)
        {
            diagnostics.Add($"查询子会话状态异常: {ex.Message}");
        }

        var (termStatus, termRunning) = QueryService("TermService", diagnostics);
        var (schedStatus, schedRunning) = QueryService("Schedule", diagnostics);

        uint? childSessionId = TryGetChildSessionId();

        if (diagnostics.Count == 0)
        {
            diagnostics.Add("Windows 子会话所有前置检查均已通过。");
        }

        return new ChildSessionEnvironmentStatus
        {
            IsWindows64Bit = is64Bit,
            IsAdministrator = isAdmin,
            IsChildSessionsEnabled = childEnabled,
            TermServiceStatus = termStatus,
            IsTermServiceRunning = termRunning,
            ScheduleServiceStatus = schedStatus,
            IsScheduleServiceRunning = schedRunning,
            ActiveChildSessionId = childSessionId,
            IsAgentConnected = isAgentConnected,
            DiagnosticMessages = diagnostics
        };
    }

    public static uint? TryGetChildSessionId()
    {
        try
        {
            if (WTSGetChildSessionId(out var sessionId) && sessionId != 0xFFFFFFFF && sessionId != 0)
            {
                return sessionId;
            }
        }
        catch
        {
            // Ignore when unavailable.
        }
        return null;
    }

    public static bool TryLogoffSession(uint sessionId, bool wait = false)
    {
        try
        {
            return WTSLogoffSession(IntPtr.Zero, (int)sessionId, wait);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Performs the privileged repair operations directly. Must be called from an elevated process.
    /// </summary>
    public static (bool Success, string Message) RepairElevated()
    {
        if (!IsAdministrator())
        {
            return (false, "修复环境需要管理员权限。");
        }

        var notes = new List<string>();

        if (!WTSEnableChildSessions(true))
        {
            var err = Marshal.GetLastWin32Error();
            return (false, $"启用子会话失败（WTSEnableChildSessions 错误码 {err}）。");
        }
        notes.Add("已启用 Windows 子会话。");

        EnsureServiceRunning("TermService", "demand", notes);
        EnsureServiceRunning("Schedule", "auto", notes);

        return (true, string.Join(" ", notes));
    }

    /// <summary>
    /// Runs repair directly if elevated, otherwise triggers a UAC-elevated self-invocation
    /// with '--repair-child-session' so the user gets a standard Windows UAC prompt.
    /// </summary>
    public async Task<(bool Success, string Message)> RepairWithElevationAsync(
        string currentExecutablePath,
        CancellationToken cancellationToken = default)
    {
        if (IsAdministrator())
        {
            return await Task.Run(RepairElevated, cancellationToken).ConfigureAwait(false);
        }

        var psi = new ProcessStartInfo
        {
            FileName = currentExecutablePath,
            Arguments = "--repair-child-session",
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, "启动提权修复进程失败。");

            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return proc.ExitCode == 0
                ? (true, "已通过管理员权限完成子会话环境修复。")
                : (false, $"提权修复失败，退出码 {proc.ExitCode}。");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED
        {
            return (false, "用户已取消 UAC 提权请求。");
        }
        catch (Exception ex)
        {
            return (false, $"提权失败: {ex.Message}");
        }
    }

    private static (string Status, bool Running) QueryService(string serviceName, List<string> diagnostics)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            var status = sc.Status;
            var statusZh = FormatServiceStatus(status);
            var running = status == ServiceControllerStatus.Running;
            if (!running)
            {
                diagnostics.Add($"服务 {serviceName} 当前状态为「{statusZh}」（需要运行中）。");
            }
            return (statusZh, running);
        }
        catch (Exception ex)
        {
            diagnostics.Add($"检测服务 {serviceName} 失败: {ex.Message}");
            return ("不可用", false);
        }
    }

    private static string FormatServiceStatus(ServiceControllerStatus status) => status switch
    {
        ServiceControllerStatus.Running => "运行中",
        ServiceControllerStatus.Stopped => "已停止",
        ServiceControllerStatus.StartPending => "正在启动",
        ServiceControllerStatus.StopPending => "正在停止",
        ServiceControllerStatus.Paused => "已暂停",
        ServiceControllerStatus.PausePending => "正在暂停",
        ServiceControllerStatus.ContinuePending => "正在恢复",
        _ => status.ToString()
    };

    private static void EnsureServiceRunning(string serviceName, string startMode, List<string> notes)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            if (sc.StartType == ServiceStartMode.Disabled)
            {
                RunSc($"config {serviceName} start= {startMode}");
                notes.Add($"已重新启用服务 {serviceName}。");
            }

            sc.Refresh();
            if (sc.Status != ServiceControllerStatus.Running)
            {
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                notes.Add($"已启动服务 {serviceName}。");
            }
        }
        catch (Exception ex)
        {
            notes.Add($"启动服务 {serviceName} 失败: {ex.Message}");
        }
    }

    private static void RunSc(string args)
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "sc.exe",
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true
        });
        proc?.WaitForExit(10000);
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSEnableChildSessions([MarshalAs(UnmanagedType.Bool)] bool bEnable);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSIsChildSessionsEnabled([MarshalAs(UnmanagedType.Bool)] out bool pbEnabled);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSGetChildSessionId(out uint pSessionId);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSLogoffSession(IntPtr hServer, int sessionId, [MarshalAs(UnmanagedType.Bool)] bool bWait);
}
