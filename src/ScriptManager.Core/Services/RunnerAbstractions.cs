using System.Diagnostics;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public interface IProcessJob : IDisposable
{
    void AssignProcess(Process process);
    void AssignProcessHandle(IntPtr processHandle);
    void Terminate(uint exitCode = 1);

    /// <summary>Number of processes still alive in the job (children included).</summary>
    int ActiveProcessCount { get; }

    /// <summary>Ids of the processes in the job (children included).</summary>
    IReadOnlyList<int> GetProcessIds();

    /// <summary>The processes in the job with their parent id and executable path (null when unreadable).</summary>
    IReadOnlyList<JobProcessInfo> GetProcesses();

    /// <summary>Lets the processes still in the job keep running when the job is closed.</summary>
    void KeepProcessesOnClose();
}

public sealed record JobProcessInfo(int Id, int ParentId, string? ExecutablePath);

public static class ProcessJobExtensions
{
    /// <summary>
    /// Waits until every script process in the job has exited. Launchers such as <c>ok-ww.cmd</c>
    /// start the real program and exit immediately, so the root process exiting does not mean the
    /// script has finished. Processes of the game (see <see cref="GameProcessTree"/>) are not waited
    /// for: a script may start the game and leave it running, and the game would otherwise keep the
    /// run going forever.
    /// </summary>
    /// <returns>The game processes still running once the script processes have exited.</returns>
    public static async Task<IReadOnlyList<JobProcessInfo>> WaitForScriptProcessesExitAsync(
        this IProcessJob job,
        string? gameProcess,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var processes = job.GetProcesses();
            if (processes.Count == 0)
                return Array.Empty<JobProcessInfo>();

            var game = GameProcessTree.Find(processes, gameProcess);
            if (game.Count == processes.Count)
                return processes;

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Picks out the game's processes among the processes of a run.</summary>
public static class GameProcessTree
{
    /// <summary>
    /// Ids of the game processes in <paramref name="processes"/>: those named <paramref name="gameProcess"/>,
    /// the game's own launchers (ancestors whose executable sits in the game's folder or a folder above it,
    /// e.g. <c>Wuthering Waves.exe</c> above <c>Client\Binaries\Win64\Client-Win64-Shipping.exe</c>),
    /// and every descendant of those.
    /// </summary>
    public static IReadOnlySet<int> Find(IReadOnlyList<JobProcessInfo> processes, string? gameProcess)
    {
        var result = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(gameProcess) || processes.Count == 0)
            return result;

        var spec = new GameWindowSpec { Process = gameProcess };
        var byId = new Dictionary<int, JobProcessInfo>();
        foreach (var p in processes)
            byId.TryAdd(p.Id, p);

        foreach (var p in processes)
        {
            if (!spec.Matches(Path.GetFileName(p.ExecutablePath ?? string.Empty), null))
                continue;

            result.Add(p.Id);
            var gameDir = Path.GetDirectoryName(p.ExecutablePath);
            var current = p;
            var seen = new HashSet<int> { p.Id };
            while (byId.TryGetValue(current.ParentId, out var parent)
                   && seen.Add(parent.Id)
                   && IsInOrAbove(parent.ExecutablePath, gameDir))
            {
                result.Add(parent.Id);
                current = parent;
            }
        }

        // Descendants of the game and its launchers (e.g. KRWebClient.exe).
        bool added;
        do
        {
            added = false;
            foreach (var p in processes)
            {
                if (!result.Contains(p.Id) && p.ParentId != p.Id && result.Contains(p.ParentId))
                    added |= result.Add(p.Id);
            }
        } while (added);

        return result;
    }

    private static bool IsInOrAbove(string? executablePath, string? gameDir)
    {
        if (string.IsNullOrEmpty(executablePath) || string.IsNullOrEmpty(gameDir))
            return false;
        var dir = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrEmpty(dir))
            return false;
        dir = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var game = gameDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return game.Equals(dir, StringComparison.OrdinalIgnoreCase)
               || game.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

public interface IProcessJobFactory
{
    IProcessJob CreateKillOnCloseJob(string? name = null);
}

public sealed record ScriptRunResult(
    string ScriptId,
    int ExitCode,
    bool WasCancelled,
    string? ErrorMessage = null)
{
    /// <summary>The run report (report.html) written for this run, if any.</summary>
    public string? ReportPath { get; init; }

    /// <summary>Number of issues flagged by <see cref="RunMonitor"/> during this run.</summary>
    public int IssueCount { get; init; }
}

public interface IScriptSessionRunner
{
    ExecutionSessionMode SessionMode { get; }
    bool IsRunning(string scriptId);
    /// <param name="capture">Screenshot the run for its report; null = no screenshots.</param>
    Task<ScriptRunResult> RunAsync(
        ScriptManifest manifest,
        string? argumentsOverride = null,
        CancellationToken cancellationToken = default,
        RunCapture? capture = null);
    Task StopAsync(string scriptId, CancellationToken cancellationToken = default);
    Task StopAllAsync(CancellationToken cancellationToken = default);
}
