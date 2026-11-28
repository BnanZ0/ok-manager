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
    string? ErrorMessage = null);

public interface IScriptSessionRunner
{
    ExecutionSessionMode SessionMode { get; }
    bool IsRunning(string scriptId);
    Task<ScriptRunResult> RunAsync(
        ScriptManifest manifest,
        string? argumentsOverride = null,
        CancellationToken cancellationToken = default);
    Task StopAsync(string scriptId, CancellationToken cancellationToken = default);
    Task StopAllAsync(CancellationToken cancellationToken = default);
}
