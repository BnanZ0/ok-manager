using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed class ScriptExecutionCoordinator
{
    private readonly Dictionary<ExecutionSessionMode, IScriptSessionRunner> _runners;
    private readonly LogHubService _logs;

    public ScriptExecutionCoordinator(IEnumerable<IScriptSessionRunner> runners, LogHubService logs)
    {
        _runners = runners.ToDictionary(r => r.SessionMode);
        _logs = logs;
    }

    public bool IsRunning(string scriptId)
        => _runners.Values.Any(r => r.IsRunning(scriptId));

    public Task<ScriptRunResult> RunAsync(
        ScriptManifest manifest,
        ExecutionSessionMode mode,
        string? argumentsOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (mode == ExecutionSessionMode.ChildSession && !manifest.SupportsChildSession)
        {
            var err = $"脚本「{manifest.Name}」不支持在子会话中运行。";
            _logs.LogError(manifest.Id, err, "调度器");
            return Task.FromResult(new ScriptRunResult(manifest.Id, -1, false, err));
        }

        if (!_runners.TryGetValue(mode, out var runner))
        {
            var err = $"未注册「{mode}」模式对应的执行器。";
            _logs.LogError(manifest.Id, err, "调度器");
            return Task.FromResult(new ScriptRunResult(manifest.Id, -1, false, err));
        }

        return runner.RunAsync(manifest, argumentsOverride, cancellationToken);
    }

    public async Task StopAsync(string scriptId, CancellationToken cancellationToken = default)
    {
        foreach (var runner in _runners.Values)
        {
            if (runner.IsRunning(scriptId))
            {
                await runner.StopAsync(scriptId, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        foreach (var runner in _runners.Values)
        {
            await runner.StopAllAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
