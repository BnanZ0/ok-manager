using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.Win32;

/// <summary>
/// Checks and repairs Windows Child Session prerequisites (x64, supported Windows edition/version,
/// WTSEnableChildSessions, TermService, Schedule) and launches the lightweight runner agent inside the child session.
/// </summary>
public sealed class ChildSessionEnvironmentService
{
    private static readonly Version MinimumSupportedOsVersion = new(6, 2); // Windows 8 / Server 2012

    public static ChildSessionSystemSupport CheckSystemSupport()
    {
        var is64Bit = Environment.Is64BitOperatingSystem;
        var osVersion = Environment.OSVersion.Version;
        var allowRemoteConnections = TryQueryAllowRemoteConnectionsPolicy();
        var (productName, editionId, currentBuild) = ReadRegistryOsInfo();
        var productType = TryGetProductType(osVersion);

        var supported = EvaluateSystemSupport(
            is64Bit,
            osVersion,
            allowRemoteConnections,
            editionId,
            productType);

        var displayName = FormatOsDisplayName(productName, editionId, currentBuild, osVersion, is64Bit);
        return new ChildSessionSystemSupport(supported, displayName, editionId);
    }

    public static bool EvaluateSystemSupport(
        bool is64Bit,
        Version osVersion,
        bool? allowRemoteConnectionsPolicy,
        string? editionId,
        uint? productType)
    {
        if (!is64Bit)
            return false;

        if (osVersion < MinimumSupportedOsVersion)
            return false;

        if (allowRemoteConnectionsPolicy.HasValue)
            return allowRemoteConnectionsPolicy.Value;

        if (productType.HasValue && IsUnsupportedProductType(productType.Value))
            return false;

        if (!string.IsNullOrWhiteSpace(editionId) && IsUnsupportedEditionId(editionId))
            return false;

        return true;
    }

    private static bool IsUnsupportedEditionId(string editionId)
    {
        var id = editionId.Trim();
        return id.StartsWith("Core", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Cloud", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Home", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Starter", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnsupportedProductType(uint productType) => productType switch
    {
        0x02 => true, // PRODUCT_HOME_BASIC
        0x03 => true, // PRODUCT_HOME_PREMIUM
        0x05 => true, // PRODUCT_HOME_BASIC_N
        0x0B => true, // PRODUCT_STARTER
        0x1A => true, // PRODUCT_HOME_PREMIUM_N
        0x2F => true, // PRODUCT_STARTER_N
        0x42 => true, // PRODUCT_STARTER_E
        0x43 => true, // PRODUCT_HOME_BASIC_E
        0x44 => true, // PRODUCT_HOME_PREMIUM_E
        0x62 => true, // PRODUCT_CORE_N (Home N)
        0x63 => true, // PRODUCT_CORE_COUNTRYSPECIFIC (Home China)
        0x64 => true, // PRODUCT_CORE_SINGLELANGUAGE (Home Single Language)
        0x65 => true, // PRODUCT_CORE (Home)
        0xB2 => true, // PRODUCT_CLOUD (Windows S)
        0xB3 => true, // PRODUCT_CLOUDN
        0xB7 => true, // PRODUCT_CLOUDE (Windows SE)
        0xB8 => true, // PRODUCT_CLOUDEN
        _ => false
    };

    private static bool? TryQueryAllowRemoteConnectionsPolicy()
    {
        try
        {
            var hr = SLGetWindowsInformationDWORD(
                "TerminalServices-RemoteConnectionManager-AllowRemoteConnections",
                out var value);
            if (hr == 0)
            {
                return value != 0;
            }
        }
        catch
        {
            // Fall back to GetProductInfo / EditionID.
        }
        return null;
    }

    private static uint? TryGetProductType(Version osVersion)
    {
        try
        {
            if (GetProductInfo((uint)osVersion.Major, (uint)osVersion.Minor, 0, 0, out var productType) &&
                productType != 0)
            {
                return productType;
            }
        }
        catch
        {
            // Ignore when unavailable.
        }
        return null;
    }

    private static (string? ProductName, string? EditionId, int? CurrentBuild) ReadRegistryOsInfo()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key is null)
                return (null, null, null);

            var productName = key.GetValue("ProductName") as string;
            var editionId = key.GetValue("EditionID") as string;
            int? build = null;
            if (key.GetValue("CurrentBuildNumber") is string buildStr && int.TryParse(buildStr, out var parsedBuild))
            {
                build = parsedBuild;
            }
            return (productName, editionId, build);
        }
        catch
        {
            return (null, null, null);
        }
    }

    internal static string FormatOsDisplayName(
        string? productName,
        string? editionId,
        int? currentBuild,
        Version osVersion,
        bool is64Bit)
    {
        var name = productName?.Trim();
        if (!string.IsNullOrWhiteSpace(name))
        {
            var build = currentBuild ?? osVersion.Build;
            if (build >= 22000 && name.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
            {
                name = "Windows 11" + name["Windows 10".Length..];
            }
            return is64Bit ? name : $"{name} (32-bit)";
        }

        if (!string.IsNullOrWhiteSpace(editionId))
        {
            var fallback = $"Windows {osVersion.Major}.{osVersion.Minor} ({editionId})";
            return is64Bit ? fallback : $"{fallback} (32-bit)";
        }

        return is64Bit ? $"Windows {osVersion}" : $"Windows {osVersion} (32-bit)";
    }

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
        var systemSupport = CheckSystemSupport();
        if (!is64Bit)
            diagnostics.Add("需要 64 位 Windows 操作系统。");
        else if (!systemSupport.IsSupported)
            diagnostics.Add(Loc.Format("Child_DiagSystemUnsupported", systemSupport.OsDisplayName));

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
            IsSystemVersionSupported = systemSupport.IsSupported,
            SystemVersionDisplay = systemSupport.OsDisplayName,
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
    /// Returns true when the current process is running inside a local loopback RDP Child Session
    /// (as opposed to the main interactive console session).
    /// </summary>
    public static bool IsCurrentProcessInChildSession()
    {
        try
        {
            const uint WTS_CURRENT_SESSION = 0xFFFFFFFF;
            const int WTSClientName = 10;
            const int WTSClientAddress = 14;
            const int WTSClientProtocolType = 16;

            // 0 = Console, 1 = Legacy, 2 = RDP
            ushort protocolType = 0;
            if (WTSQuerySessionInformationW(IntPtr.Zero, WTS_CURRENT_SESSION, WTSClientProtocolType, out var protoBuf, out var protoBytes))
            {
                try
                {
                    if (protoBuf != IntPtr.Zero && protoBytes >= sizeof(ushort))
                    {
                        protocolType = (ushort)Marshal.ReadInt16(protoBuf);
                    }
                }
                finally
                {
                    if (protoBuf != IntPtr.Zero) WTSFreeMemory(protoBuf);
                }
            }

            // Console session is never a child session.
            if (protocolType != 2)
                return false;

            // Loopback RDP child session connects from the local machine itself.
            if (WTSQuerySessionInformationW(IntPtr.Zero, WTS_CURRENT_SESSION, WTSClientName, out var nameBuf, out var nameBytes))
            {
                try
                {
                    if (nameBuf != IntPtr.Zero && nameBytes > 0)
                    {
                        var clientName = Marshal.PtrToStringUni(nameBuf)?.TrimEnd('\0');
                        if (!string.IsNullOrWhiteSpace(clientName) &&
                            string.Equals(clientName, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
                finally
                {
                    if (nameBuf != IntPtr.Zero) WTSFreeMemory(nameBuf);
                }
            }

            if (WTSQuerySessionInformationW(IntPtr.Zero, WTS_CURRENT_SESSION, WTSClientAddress, out var addrBuf, out var addrBytes))
            {
                try
                {
                    if (addrBuf != IntPtr.Zero && addrBytes >= Marshal.SizeOf<WTS_CLIENT_ADDRESS>())
                    {
                        var addr = Marshal.PtrToStructure<WTS_CLIENT_ADDRESS>(addrBuf);
                        // AF_UNSPEC (0): local loopback child session often reports unspecified/empty address.
                        if (addr.AddressFamily == 0)
                            return true;
                        // AF_INET (2): IPv4 is stored at bytes [2..5]. Loopback is 127.x.x.x or 0.0.0.0.
                        if (addr.AddressFamily == 2 && addr.Address is { Length: >= 6 } &&
                            (addr.Address[2] == 127 || (addr.Address[2] == 0 && addr.Address[3] == 0 && addr.Address[4] == 0 && addr.Address[5] == 0)))
                            return true;
                        // AF_INET6 (23): IPv6 ::1 (bytes [2..17] = 15 zeros followed by 1).
                        if (addr.AddressFamily == 23 && addr.Address is { Length: >= 18 })
                        {
                            var isLoopback6 = true;
                            for (var i = 2; i < 17; i++)
                            {
                                if (addr.Address[i] != 0) { isLoopback6 = false; break; }
                            }
                            if (isLoopback6 && (addr.Address[17] == 1 || addr.Address[17] == 0))
                                return true;
                        }
                    }
                }
                finally
                {
                    if (addrBuf != IntPtr.Zero) WTSFreeMemory(addrBuf);
                }
            }
        }
        catch
        {
            // Fall through to false.
        }

        return false;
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

    [DllImport("slc.dll", CharSet = CharSet.Unicode)]
    private static extern int SLGetWindowsInformationDWORD(
        string pwszValueName,
        out uint pdwValue);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProductInfo(
        uint dwOSMajorVersion,
        uint dwOSMinorVersion,
        uint dwSpMajorVersion,
        uint dwSpMinorVersion,
        out uint pdwReturnedProductType);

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

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(
        IntPtr hServer,
        uint sessionId,
        int wtsInfoClass,
        out IntPtr ppBuffer,
        out uint pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_CLIENT_ADDRESS
    {
        public uint AddressFamily;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 20)]
        public byte[] Address;
    }
}
