using System.Diagnostics;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public interface IProcessJob : IDisposable
{
    void AssignProcess(Process process);
    void AssignProcessHandle(IntPtr processHandle);
    void Terminate(uint exitCode = 1);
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
