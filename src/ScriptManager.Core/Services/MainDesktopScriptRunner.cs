using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Principal;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed class MainDesktopScriptRunner : IScriptSessionRunner, IDisposable
{
    private readonly AppPaths _paths;
    private readonly LogHubService _logs;
    private readonly IProcessJobFactory _jobFactory;
    private readonly ConcurrentDictionary<string, ActiveProcess> _active = new(StringComparer.OrdinalIgnoreCase);

    public ExecutionSessionMode SessionMode => ExecutionSessionMode.MainDesktop;

    public MainDesktopScriptRunner(AppPaths paths, LogHubService logs, IProcessJobFactory jobFactory)
    {
        _paths = paths;
        _logs = logs;
        _jobFactory = jobFactory;
    }

    public bool IsRunning(string scriptId) => _active.ContainsKey(scriptId);

    public async Task<ScriptRunResult> RunAsync(
        ScriptManifest manifest,
        string? argumentsOverride = null,
        CancellationToken cancellationToken = default)
    {
        var exePath = _paths.ResolveExecutablePath(manifest);
        if (!File.Exists(exePath))
        {
            var err = $"未找到可执行文件: {exePath}，请先安装脚本。";
            _logs.LogError(manifest.Id, err, "运行器");
            return new ScriptRunResult(manifest.Id, -1, false, err);
        }

        var workingDir = _paths.ResolveWorkingDirectory(manifest);
        var args = argumentsOverride ?? manifest.Arguments ?? string.Empty;

        var needsElevation = manifest.RequiresAdmin && !IsProcessElevated();
        var active = new ActiveProcess(CancellationTokenSource.CreateLinkedTokenSource(cancellationToken));

        if (!_active.TryAdd(manifest.Id, active))
        {
            active.Dispose();
            return new ScriptRunResult(manifest.Id, -1, false, $"Script '{manifest.Id}' is already running.");
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                WorkingDirectory = workingDir
            };

            if (needsElevation)
            {
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                _logs.LogWarning(
                    manifest.Id,
                    "Script requires Administrator privileges and OK-Manager is not elevated. Launching via UAC prompt (stdout/stderr redirection unavailable unless OK-Manager runs elevated).",
                    "Runner");
            }
            else
            {
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
            }

            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            active.Process = process;

            if (!needsElevation)
            {
                process.OutputDataReceived += (_, e) =>
                {
                    if (e.Data is not null)
                        _logs.Log(manifest.Id, LogLevelKind.StdOut, "stdout", e.Data);
                };
                process.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data is not null)
                        _logs.Log(manifest.Id, LogLevelKind.StdErr, "stderr", e.Data);
                };
            }

            _logs.LogInfo(manifest.Id, $"在主桌面启动: \"{exePath}\" {args}", "运行器");

            if (!process.Start())
            {
                return new ScriptRunResult(manifest.Id, -1, false, "Process.Start returned false.");
            }

            if (!needsElevation)
            {
                try
                {
                    var job = _jobFactory.CreateKillOnCloseJob();
                    job.AssignProcess(process);
                    active.Job = job;
                }
                catch (Exception ex)
                {
                    _logs.LogWarning(manifest.Id, $"Could not attach process to Windows Job Object: {ex.Message}", "Runner");
                }

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }

            using var reg = active.Cts.Token.Register(() => TerminateActive(active, manifest.Id));

            try
            {
                await process.WaitForExitAsync(active.Cts.Token).ConfigureAwait(false);

                if (active.Job is { ActiveProcessCount: > 0 } job)
                {
                    _logs.LogInfo(manifest.Id, $"启动器已退出（退出码 {process.ExitCode}），等待其子进程结束...", "运行器");
                    await job.WaitForAllProcessesExitAsync(active.Cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                TerminateActive(active, manifest.Id);
                try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
                _logs.LogInfo(manifest.Id, "已终止脚本及其整个进程树。", "运行器");
                return new ScriptRunResult(manifest.Id, -1, WasCancelled: true);
            }

            var exitCode = process.ExitCode;
            _logs.LogInfo(manifest.Id, $"进程已退出，退出码 {exitCode}。", "运行器");
            return new ScriptRunResult(manifest.Id, exitCode, WasCancelled: false);
        }
        catch (Exception ex)
        {
            _logs.LogError(manifest.Id, $"启动失败: {ex.Message}", "运行器");
            return new ScriptRunResult(manifest.Id, -1, WasCancelled: false, ErrorMessage: ex.Message);
        }
        finally
        {
            _active.TryRemove(manifest.Id, out _);
            active.Dispose();
        }
    }

    public Task StopAsync(string scriptId, CancellationToken cancellationToken = default)
    {
        if (_active.TryGetValue(scriptId, out var active))
        {
            _logs.LogInfo(scriptId, "Stopping script and child process tree...", "Runner");
            active.Cts.Cancel();
            TerminateActive(active, scriptId);
        }

        return Task.CompletedTask;
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        var ids = _active.Keys.ToArray();
        foreach (var id in ids)
        {
            await StopAsync(id, cancellationToken).ConfigureAwait(false);
        }
    }

    private void TerminateActive(ActiveProcess active, string scriptId)
    {
        try
        {
            if (active.Job is not null)
            {
                active.Job.Terminate(1);
                active.Job.Dispose();
                active.Job = null;
            }
            else if (active.Process is { HasExited: false } proc)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            _logs.LogWarning(scriptId, $"Termination cleanup note: {ex.Message}", "Runner");
        }
    }

    private static bool IsProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        foreach (var kv in _active)
        {
            kv.Value.Cts.Cancel();
            TerminateActive(kv.Value, kv.Key);
            kv.Value.Dispose();
        }
        _active.Clear();
    }

    private sealed class ActiveProcess : IDisposable
    {
        public CancellationTokenSource Cts { get; }
        public Process? Process { get; set; }
        public IProcessJob? Job { get; set; }

        public ActiveProcess(CancellationTokenSource cts)
        {
            Cts = cts;
        }

        public void Dispose()
        {
            Job?.Dispose();
            Process?.Dispose();
            Cts.Dispose();
        }
    }
}
