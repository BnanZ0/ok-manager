using System.Diagnostics;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class ExecutionAndPipeTests : IDisposable
{
    private readonly string _tempRoot;

    public ExecutionAndPipeTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerExecTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task JobObject_TerminatesEntireProcessTreeOnDispose()
    {
        using var job = new JobObject();
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c ping -n 30 127.0.0.1 >nul",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        job.AssignProcess(proc);
        Assert.False(proc.HasExited);

        job.Dispose();

        await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(proc.HasExited);
    }

    [Fact]
    public async Task MainDesktopRunner_StreamsLogsAndPersistsToFile()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var runner = new MainDesktopScriptRunner(paths, logs, new Win32ProcessJobFactory());

        var captured = new List<LogEntry>();
        logs.EntryLogged += e => captured.Add(e);

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var manifest = new ScriptManifest
        {
            Id = "echo-test",
            Name = "Echo Test",
            Executable = cmdPath,
            Arguments = "/c echo hello-stdout && echo hello-stderr 1>&2",
            InstallDirectory = _tempRoot
        };

        var result = await runner.RunAsync(manifest);

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.WasCancelled);
        Assert.Contains(captured, e => e.ScriptId == "echo-test" && e.Level == LogLevelKind.StdOut && e.Message.Contains("hello-stdout"));
        Assert.Contains(captured, e => e.ScriptId == "echo-test" && e.Level == LogLevelKind.StdErr && e.Message.Contains("hello-stderr"));

        var logFile = logs.GetLogFilePath("echo-test");
        Assert.True(File.Exists(logFile));
        var content = await File.ReadAllTextAsync(logFile);
        Assert.Contains("hello-stdout", content);
    }

    [Fact]
    public async Task ChildSessionPipeHost_CommunicatesWithRealAgentProcess()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var pipeHost = new ChildSessionPipeHost(logs);

        var pipeName = "OKManager.TestPipe." + Guid.NewGuid().ToString("N");
        pipeHost.StartListening(pipeName);

        // Locate built ScriptManager.Agent.exe
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var agentExe = Path.Combine(repoRoot, "src", "ScriptManager.Agent", "bin", "Debug", "net10.0-windows", "ScriptManager.Agent.exe");
        if (!File.Exists(agentExe))
        {
            agentExe = Path.Combine(repoRoot, "src", "ScriptManager.Agent", "bin", "Release", "net10.0-windows", "ScriptManager.Agent.exe");
        }
        Assert.True(File.Exists(agentExe), $"Expected built agent at {agentExe}");

        var captured = new List<LogEntry>();
        logs.EntryLogged += e => captured.Add(e);

        using var agentProc = Process.Start(new ProcessStartInfo
        {
            FileName = agentExe,
            Arguments = $"--pipe \"{pipeName}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        try
        {
            var connected = await pipeHost.WaitForAgentAsync(TimeSpan.FromSeconds(10));
            Assert.True(connected, "Agent failed to connect to Named Pipe.");

            var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var manifest = new ScriptManifest
            {
                Id = "pipe-script",
                Name = "Pipe Script",
                Executable = cmdPath,
                SupportsChildSession = true
            };

            var runResult = await pipeHost.RunScriptAsync(
                manifest,
                cmdPath,
                "/c echo hello-over-named-pipe",
                _tempRoot);

            Assert.Equal(0, runResult.ExitCode);
            Assert.False(runResult.WasCancelled);
            Assert.Contains(captured, e => e.ScriptId == "pipe-script" && e.Message.Contains("hello-over-named-pipe"));

            await pipeHost.ShutdownAgentAsync();
            await agentProc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(agentProc.HasExited);
        }
        finally
        {
            if (!agentProc.HasExited)
            {
                agentProc.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact]
    public void ChildSessionEnvironmentService_ReportsStatusWithoutThrowing()
    {
        var env = new ChildSessionEnvironmentService().CheckEnvironment();
        Assert.True(env.IsWindows64Bit);
        Assert.False(string.IsNullOrWhiteSpace(env.TermServiceStatus));
        Assert.False(string.IsNullOrWhiteSpace(env.ScheduleServiceStatus));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
