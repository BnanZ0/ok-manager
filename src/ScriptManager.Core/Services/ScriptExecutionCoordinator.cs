using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed class ScriptExecutionCoordinator
{
    private readonly Dictionary<ExecutionSessionMode, IScriptSessionRunner> _runners;
    private readonly LogHubService _logs;
    private readonly AppPaths? _paths;
    private readonly Func<RunMonitorOptions?>? _reportOptions;

    /// <param name="paths">Where run reports go (logs/reports); null = no reports.</param>
    /// <param name="reportOptions">Current run report settings, read at the start of each run; null result = off.</param>
    public ScriptExecutionCoordinator(
        IEnumerable<IScriptSessionRunner> runners,
        LogHubService logs,
        AppPaths? paths = null,
        Func<RunMonitorOptions?>? reportOptions = null)
    {
        _runners = runners.ToDictionary(r => r.SessionMode);
        _logs = logs;
        _paths = paths;
        _reportOptions = reportOptions;
    }

    public bool IsRunning(string scriptId)
        => _runners.Values.Any(r => r.IsRunning(scriptId));

    public async Task<ScriptRunResult> RunAsync(
        ScriptManifest manifest,
        ExecutionSessionMode mode,
        string? argumentsOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (mode == ExecutionSessionMode.ChildSession && !manifest.SupportsChildSession)
        {
            var err = $"脚本「{manifest.Name}」不支持在子会话中运行。";
            _logs.LogError(manifest.Id, err, "调度器");
            return new ScriptRunResult(manifest.Id, -1, false, err);
        }

        if (!_runners.TryGetValue(mode, out var runner))
        {
            var err = $"未注册「{mode}」模式对应的执行器。";
            _logs.LogError(manifest.Id, err, "调度器");
            return new ScriptRunResult(manifest.Id, -1, false, err);
        }

        var monitor = StartMonitor(manifest, mode, argumentsOverride);
        ScriptRunResult result;
        try
        {
            result = await runner.RunAsync(manifest, argumentsOverride, cancellationToken, monitor?.Capture).ConfigureAwait(false);
        }
        catch
        {
            monitor?.Dispose();
            throw;
        }

        return monitor is null ? result : FinishMonitor(monitor, manifest, result);
    }

    private RunMonitor? StartMonitor(ScriptManifest manifest, ExecutionSessionMode mode, string? argumentsOverride)
    {
        if (_paths is null || _reportOptions?.Invoke() is not { } options) return null;

        // Another run of the same project is refused by the runner; do not let it write a report.
        if (IsRunning(manifest.Id)) return null;

        try
        {
            var command = $"\"{_paths.ResolveExecutablePath(manifest)}\" {argumentsOverride ?? manifest.Arguments}".TrimEnd();
            var dir = RunMonitor.NewReportDirectory(_paths, manifest.Id, DateTimeOffset.Now);
            return new RunMonitor(manifest, mode, command, dir, options, _logs);
        }
        catch (Exception ex)
        {
            _logs.LogWarning(manifest.Id, $"无法开始记录运行报告: {ex.Message}", RunMonitor.LogSource);
            return null;
        }
    }

    private ScriptRunResult FinishMonitor(RunMonitor monitor, ScriptManifest manifest, ScriptRunResult result)
    {
        try
        {
            var path = monitor.Finish(result);
            var issues = monitor.Issues;
            var summary = issues.Count == 0 ? "未发现问题" : $"发现 {issues.Count} 个问题";
            _logs.LogInfo(manifest.Id, $"运行报告（{summary}）: {path}", RunMonitor.LogSource);
            RunMonitor.PruneOldReports(_paths!, manifest.Id, _reportOptions?.Invoke()?.KeepReports ?? 20);
            RunMonitor.DeleteExpiredReports(_paths!);
            return result with { ReportPath = path, IssueCount = issues.Count };
        }
        catch (Exception ex)
        {
            _logs.LogWarning(manifest.Id, $"生成运行报告失败: {ex.Message}", RunMonitor.LogSource);
            return result;
        }
        finally
        {
            monitor.Dispose();
        }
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
