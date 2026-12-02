using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace ScriptManager.Win32;

/// <summary>
/// Manages starting OK-Manager automatically when the user logs into Windows.
/// Uses a Windows Task Scheduler logon task with HighestAvailable privileges so the
/// requireAdministrator app starts without a UAC prompt, and passes <see cref="AutoStartArgument"/>
/// so child sessions can immediately exit without launching a second instance.
/// </summary>
public sealed class WindowsStartupService
{
    public const string TaskName = "OK-Manager-AutoStart";
    public const string AutoStartArgument = "--autostart";

    public (bool Success, string? ErrorMessage) Sync(bool enabled, string? executablePath = null)
    {
        try
        {
            if (!enabled)
            {
                return RemoveTask();
            }

            var exe = executablePath ?? Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                return (false, "Executable path not found.");

            var workingDir = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory;
            var userId = WindowsIdentity.GetCurrent().Name;
            var xml = BuildTaskXml(userId, exe, AutoStartArgument, workingDir);

            var tempXml = Path.Combine(Path.GetTempPath(), $"ok-manager-autostart-{Guid.NewGuid():N}.xml");
            try
            {
                File.WriteAllText(tempXml, xml, Encoding.Unicode);
                var (exitCode, output) = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{tempXml}\" /F");
                return exitCode == 0
                    ? (true, null)
                    : (false, string.IsNullOrWhiteSpace(output) ? $"schtasks exited with code {exitCode}." : output.Trim());
            }
            finally
            {
                try { File.Delete(tempXml); } catch { }
            }
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static string BuildTaskXml(string userId, string executablePath, string arguments, string workingDirectory)
    {
        var escUser = SecurityElement.Escape(userId) ?? string.Empty;
        var escExe = SecurityElement.Escape(executablePath) ?? string.Empty;
        var escArgs = SecurityElement.Escape(arguments) ?? string.Empty;
        var escWorkDir = SecurityElement.Escape(workingDirectory) ?? string.Empty;

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Auto-start OK-Manager when the user logs on (never in child sessions).</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{escUser}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{escUser}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>false</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{escExe}</Command>
                  <Arguments>{escArgs}</Arguments>
                  <WorkingDirectory>{escWorkDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    private static (bool Success, string? ErrorMessage) RemoveTask()
    {
        var (exitCode, output) = RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
        // Exit code 1 when the task does not exist is fine for disabling startup.
        if (exitCode == 0)
            return (true, null);

        var (queryCode, _) = RunSchtasks($"/Query /TN \"{TaskName}\"");
        if (queryCode != 0)
            return (true, null);

        return (false, string.IsNullOrWhiteSpace(output) ? $"schtasks exited with code {exitCode}." : output.Trim());
    }

    private static (int ExitCode, string Output) RunSchtasks(string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi);
        if (proc is null)
            return (-1, "Failed to start schtasks.exe.");

        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(10_000);
        var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}".Trim();
        return (proc.ExitCode, combined);
    }
}
