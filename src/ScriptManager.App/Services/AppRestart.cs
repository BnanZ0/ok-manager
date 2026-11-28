using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using ScriptManager.Core.Services;

namespace ScriptManager.App.Services;

/// <summary>Restarts OK-Manager after an in-app update.</summary>
public static class AppRestart
{
    /// <summary>Passed to the new instance with this process id; it waits for this process to exit first.</summary>
    public const string WaitPidArgument = "--wait-pid";

    /// <summary>Starts the (updated) app and shuts this instance down. The app is already elevated, so no UAC prompt.</summary>
    public static void RestartApp()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            exe = Path.Combine(AppContext.BaseDirectory, AppUpdateService.AppExecutableName);

        Process.Start(new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
            ArgumentList = { WaitPidArgument, Environment.ProcessId.ToString() }
        });

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
        else
            Environment.Exit(0);
    }

    public static void WaitForExit(int pid, TimeSpan timeout)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.WaitForExit(timeout);
        }
        catch (ArgumentException)
        {
            // Already exited.
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }
}
