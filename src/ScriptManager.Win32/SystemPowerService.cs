using System.Diagnostics;

namespace ScriptManager.Win32;

/// <summary>
/// Schedules or cancels a graceful Windows PC shutdown via shutdown.exe.
/// </summary>
public static class SystemPowerService
{
    public static (bool Success, string? ErrorMessage) ScheduleShutdown(int delaySeconds, string comment)
    {
        try
        {
            var seconds = Math.Max(0, delaySeconds);
            var safeComment = (comment ?? string.Empty).Replace("\"", "'");
            var psi = new ProcessStartInfo
            {
                FileName = "shutdown.exe",
                Arguments = $"/s /t {seconds} /c \"{safeComment}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, "Failed to start shutdown.exe.");

            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(5000);
            return proc.ExitCode == 0
                ? (true, null)
                : (false, string.IsNullOrWhiteSpace(stderr) ? $"shutdown.exe exited with code {proc.ExitCode}." : stderr.Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static bool CancelShutdown()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "shutdown.exe",
                Arguments = "/a",
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc is null) return false;
            proc.WaitForExit(5000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
