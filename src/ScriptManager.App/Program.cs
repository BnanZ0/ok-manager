using Avalonia;
using ScriptManager.Core.Services;
using ScriptManager.Win32;
using System;

namespace ScriptManager.App;

sealed class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            if (string.Equals(args[0], "--repair-child-session", StringComparison.OrdinalIgnoreCase))
            {
                var (success, _) = ChildSessionEnvironmentService.RepairElevated();
                return success ? 0 : 1;
            }

            if (string.Equals(args[0], "--launch-child-agent", StringComparison.OrdinalIgnoreCase) &&
                args.Length >= 3 &&
                uint.TryParse(args[1], out var sessionId))
            {
                var pipeName = args[2];
                var paths = new AppPaths();
                var (success, _, _) = ChildSessionProcessLauncher.LaunchInSession(
                    sessionId,
                    paths.AgentExecutablePath,
                    $"--pipe \"{pipeName}\"");
                return success ? 0 : 1;
            }
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
