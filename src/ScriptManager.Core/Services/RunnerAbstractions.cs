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
}

public static class ProcessJobExtensions
{
    /// <summary>
    /// Waits until every process in the job has exited. Launchers such as <c>ok-ww.cmd</c>
    /// start the real program and exit immediately, so the root process exiting does not
    /// mean the script has finished.
    /// </summary>
    public static async Task WaitForAllProcessesExitAsync(this IProcessJob job, CancellationToken cancellationToken)
    {
        while (job.ActiveProcessCount > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        }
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
