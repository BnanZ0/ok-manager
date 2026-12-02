using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed class AppPaths
{
    public string BaseDirectory { get; }
    public string ScriptsDirectory { get; }
    public string InstalledRootDirectory { get; }
    public string DownloadsDirectory { get; }
    public string LogsDirectory { get; }
    public string StateFilePath { get; }
    public string AgentExecutablePath { get; }

    public AppPaths(string? baseDirectory = null)
    {
        BaseDirectory = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory);
        ScriptsDirectory = Path.Combine(BaseDirectory, "scripts");
        InstalledRootDirectory = Path.Combine(BaseDirectory, "installed");
        DownloadsDirectory = Path.Combine(BaseDirectory, "downloads");
        LogsDirectory = Path.Combine(BaseDirectory, "logs");
        StateFilePath = Path.Combine(BaseDirectory, "state.json");
        // Release builds publish the agent next to the app so both share one self-contained runtime;
        // development builds copy it to agent\. Check for the .dll as well so a stale .exe in the
        // root output folder cannot shadow the valid agent\ copy.
        var publishedAgent = Path.Combine(BaseDirectory, "ScriptManager.Agent.exe");
        var publishedAgentDll = Path.Combine(BaseDirectory, "ScriptManager.Agent.dll");
        AgentExecutablePath = File.Exists(publishedAgent) && File.Exists(publishedAgentDll)
            ? publishedAgent
            : Path.Combine(BaseDirectory, "agent", "ScriptManager.Agent.exe");
    }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(ScriptsDirectory);
        Directory.CreateDirectory(InstalledRootDirectory);
        Directory.CreateDirectory(DownloadsDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }

    public string ResolveInstallDirectory(ScriptManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest.InstallDirectory))
        {
            return Path.Combine(InstalledRootDirectory, manifest.Id);
        }

        return Path.IsPathRooted(manifest.InstallDirectory)
            ? Path.GetFullPath(manifest.InstallDirectory)
            : Path.GetFullPath(Path.Combine(BaseDirectory, manifest.InstallDirectory));
    }

    public string ResolveExecutablePath(ScriptManifest manifest)
    {
        var installDir = ResolveInstallDirectory(manifest);
        var primary = ResolveRelativeOrRooted(installDir, manifest.Executable);
        if (File.Exists(primary))
            return primary;

        foreach (var alt in manifest.AlternateExecutables)
        {
            if (string.IsNullOrWhiteSpace(alt)) continue;
            var candidate = ResolveRelativeOrRooted(installDir, alt);
            if (File.Exists(candidate))
                return candidate;
        }

        return primary;
    }

    private static string ResolveRelativeOrRooted(string baseDir, string path)
        => Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(baseDir, path));

    public string ResolveWorkingDirectory(ScriptManifest manifest)
    {
        var installDir = ResolveInstallDirectory(manifest);
        if (string.IsNullOrWhiteSpace(manifest.WorkingDirectory))
        {
            var exeDir = Path.GetDirectoryName(ResolveExecutablePath(manifest));
            return !string.IsNullOrWhiteSpace(exeDir) ? exeDir : installDir;
        }

        return Path.IsPathRooted(manifest.WorkingDirectory)
            ? Path.GetFullPath(manifest.WorkingDirectory)
            : Path.GetFullPath(Path.Combine(installDir, manifest.WorkingDirectory));
    }
}
