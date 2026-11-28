using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScriptManager.Win32;

/// <summary>
/// Launches the lightweight ScriptManager.Agent inside an existing Windows Child Session
/// without installing a permanent Windows Service by duplicating the primary token of an
/// interactive process already running inside that child session (e.g. explorer.exe / sihost.exe).
/// </summary>
public static class ChildSessionProcessLauncher
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
    private const uint TOKEN_DUPLICATE = 0x0002;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint MAXIMUM_ALLOWED = 0x02000000;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const uint LOGON_WITH_PROFILE = 0x00000001;

    public static (bool Success, int Pid, string Message) LaunchInSession(
        uint targetSessionId,
        string executablePath,
        string arguments,
        string? workingDirectory = null)
    {
        if (!File.Exists(executablePath))
            return (false, 0, $"未找到代理可执行文件: {executablePath}");

        var anchorPid = FindInteractiveProcessInSession(targetSessionId);
        if (anchorPid is null)
            return (false, 0, $"在子会话 #{targetSessionId} 中尚未找到交互式桌面进程（explorer.exe/sihost.exe）。");

        IntPtr hProcess = IntPtr.Zero;
        IntPtr hToken = IntPtr.Zero;
        IntPtr hPrimaryToken = IntPtr.Zero;
        IntPtr envBlock = IntPtr.Zero;

        try
        {
            hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)anchorPid.Value);
            if (hProcess == IntPtr.Zero)
                return (false, 0, $"OpenProcess(PID {anchorPid.Value}) failed: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");

            if (!OpenProcessToken(hProcess, TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY, out hToken))
                return (false, 0, $"OpenProcessToken failed: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");

            if (!DuplicateTokenEx(hToken, MAXIMUM_ALLOWED, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out hPrimaryToken))
                return (false, 0, $"DuplicateTokenEx failed: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");

            CreateEnvironmentBlock(out envBlock, hPrimaryToken, false);

            var commandLine = $"\"{executablePath}\" {arguments}".Trim();
            var workDir = workingDirectory ?? Path.GetDirectoryName(executablePath) ?? Environment.CurrentDirectory;

            var si = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                lpDesktop = @"winsta0\default"
            };

            // Try CreateProcessAsUserW first (works when elevated with SeAssignPrimaryTokenPrivilege).
            if (CreateProcessAsUserW(
                    hPrimaryToken,
                    null,
                    commandLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW,
                    envBlock,
                    workDir,
                    ref si,
                    out var pi))
            {
                var pid = pi.dwProcessId;
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                return (true, pid, $"已在子会话 #{targetSessionId} 中启动代理进程（PID {pid}）。");
            }

            var errAsUser = Marshal.GetLastWin32Error();

            // Fallback: CreateProcessWithTokenW (requires only SeImpersonatePrivilege, often available to Admin).
            if (CreateProcessWithTokenW(
                    hPrimaryToken,
                    LOGON_WITH_PROFILE,
                    null,
                    commandLine,
                    CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW,
                    envBlock,
                    workDir,
                    ref si,
                    out pi))
            {
                var pid = pi.dwProcessId;
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                return (true, pid, $"已在子会话 #{targetSessionId} 中启动代理进程（PID {pid}）。");
            }

            var errWithToken = Marshal.GetLastWin32Error();
            return (false, 0,
                $"无法在子会话 #{targetSessionId} 中启动代理（CreateProcessAsUser={errAsUser}, CreateProcessWithToken={errWithToken}），请以管理员身份运行。");
        }
        finally
        {
            if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
            if (hPrimaryToken != IntPtr.Zero) CloseHandle(hPrimaryToken);
            if (hToken != IntPtr.Zero) CloseHandle(hToken);
            if (hProcess != IntPtr.Zero) CloseHandle(hProcess);
        }
    }

    /// <summary>
    /// If not elevated, invokes an elevated one-shot helper of ScriptManager.App (--launch-child-agent)
    /// to spawn the agent inside the target Child Session without installing any Windows Service.
    /// </summary>
    public static async Task<(bool Success, string Message)> LaunchWithElevationFallbackAsync(
        uint targetSessionId,
        string agentExePath,
        string pipeName,
        string currentAppExePath,
        CancellationToken cancellationToken = default)
    {
        var args = $"--pipe \"{pipeName}\"";
        var direct = LaunchInSession(targetSessionId, agentExePath, args);
        if (direct.Success)
        {
            return (true, direct.Message);
        }

        if (ChildSessionEnvironmentService.IsAdministrator())
        {
            return (false, direct.Message);
        }

        var psi = new ProcessStartInfo
        {
            FileName = currentAppExePath,
            Arguments = $"--launch-child-agent {targetSessionId} \"{pipeName}\"",
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, "Failed to start elevated agent launcher.");

            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return proc.ExitCode == 0
                ? (true, $"Launched child-session agent via UAC helper into Session #{targetSessionId}.")
                : (false, $"Elevated agent launcher exited with code {proc.ExitCode}.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "UAC elevation cancelled while starting Child Session runner agent.");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to launch agent: {ex.Message}");
        }
    }

    private static int? FindInteractiveProcessInSession(uint sessionId)
    {
        string[] preferred = ["explorer", "sihost", "ctfmon", "taskhostw"];
        foreach (var name in preferred)
        {
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    if ((uint)proc.SessionId == sessionId)
                    {
                        return proc.Id;
                    }
                }
                catch
                {
                    // Skip inaccessible processes.
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public uint dwX;
        public uint dwY;
        public uint dwXSize;
        public uint dwYSize;
        public uint dwXCountChars;
        public uint dwYCountChars;
        public uint dwFillAttribute;
        public uint dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken,
        uint dwDesiredAccess,
        IntPtr lpTokenAttributes,
        int impersonationLevel,
        int tokenType,
        out IntPtr phNewToken);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, [MarshalAs(UnmanagedType.Bool)] bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessAsUserW(
        IntPtr hToken,
        string? lpApplicationName,
        string lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessWithTokenW(
        IntPtr hToken,
        uint dwLogonFlags,
        string? lpApplicationName,
        string lpCommandLine,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
