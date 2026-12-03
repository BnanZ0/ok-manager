using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Hosts a local Named Pipe server in the main desktop app that accepts a connection
/// from the lightweight ScriptManager.Agent running inside the Windows Child Session.
/// </summary>
public sealed class ChildSessionPipeHost : IDisposable
{
    private readonly LogHubService _logs;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ScriptRunResult>> _pendingRuns = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RunCapture> _captures = new(StringComparer.OrdinalIgnoreCase);

    private NamedPipeServerStream? _server;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private CancellationTokenSource? _sessionCts;
    private Task? _readLoopTask;
    private TaskCompletionSource<bool>? _connectedTcs;
    private bool _disposed;

    public string PipeName { get; private set; } = string.Empty;
    public bool IsAgentConnected => _server is { IsConnected: true };
    public int? AgentPid { get; private set; }
    public uint? AgentSessionId { get; private set; }

    public event Action<bool>? AgentConnectionChanged;

    public ChildSessionPipeHost(LogHubService logs)
    {
        _logs = logs;
    }

    public void StartListening(string pipeName)
    {
        StopListening();

        PipeName = pipeName;
        _sessionCts = new CancellationTokenSource();
        _connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var security = new PipeSecurity();
        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is not null)
        {
            security.AddAccessRule(new PipeAccessRule(
                currentUser,
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
        }

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        _server = NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 65536,
            outBufferSize: 65536,
            security);

        _readLoopTask = Task.Run(() => AcceptAndReadLoopAsync(_server, _sessionCts.Token));
        _logs.LogInfo("child-session", $"命名管道服务端已开始监听: \\\\.\\pipe\\{pipeName}", "子会话管道");
    }

    public async Task<bool> WaitForAgentAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (IsAgentConnected) return true;
        if (_connectedTcs is null) return false;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            var completed = await _connectedTcs.Task.WaitAsync(cts.Token).ConfigureAwait(false);
            return completed;
        }
        catch (OperationCanceledException)
        {
            return IsAgentConnected;
        }
    }

    public async Task<ScriptRunResult> RunScriptAsync(
        ScriptManifest manifest,
        string executablePath,
        string arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default,
        RunCapture? capture = null)
    {
        if (!IsAgentConnected)
        {
            return new ScriptRunResult(manifest.Id, -1, false, "Child Session runner agent is not connected.");
        }

        var tcs = new TaskCompletionSource<ScriptRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pendingRuns.TryAdd(manifest.Id, tcs))
        {
            return new ScriptRunResult(manifest.Id, -1, false, $"Script '{manifest.Id}' is already running in Child Session.");
        }

        try
        {
            if (capture is not null)
            {
                // The agent captures inside the child session and saves the files where the host can read them.
                _captures[manifest.Id] = capture;
                var scriptId = manifest.Id;
                capture.CaptureNow = () => _ = SendAsync(new AgentMessage { Type = AgentMessageType.CaptureNow, ScriptId = scriptId }, CancellationToken.None)
                    .ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }

            await SendAsync(new AgentMessage
            {
                Type = AgentMessageType.StartScript,
                ScriptId = manifest.Id,
                Executable = executablePath,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                OutputEncoding = manifest.OutputEncoding,
                RequiresAdmin = manifest.RequiresAdmin,
                CaptureDirectory = capture?.FramesDirectory,
                CaptureIntervalMs = capture is null ? 0 : (int)capture.Interval.TotalMilliseconds,
                // Also needed without capture: the agent does not wait for the game's processes.
                GameProcess = capture?.GameWindow?.Process ?? manifest.GameWindow?.Process,
                GameTitle = capture?.GameWindow?.Title ?? manifest.GameWindow?.Title
            }, cancellationToken).ConfigureAwait(false);

            using var reg = cancellationToken.Register(() =>
            {
                _ = StopScriptAsync(manifest.Id, CancellationToken.None);
            });

            return await tcs.Task.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _pendingRuns.TryRemove(manifest.Id, out _);
            return new ScriptRunResult(manifest.Id, -1, false, ex.Message);
        }
        finally
        {
            if (capture is not null && _captures.TryRemove(manifest.Id, out var removed))
                removed.CaptureNow = null;
        }
    }

    public bool IsScriptRunning(string scriptId) => _pendingRuns.ContainsKey(scriptId);
    public bool HasRunningScripts => !_pendingRuns.IsEmpty;

    public async Task StopScriptAsync(string scriptId, CancellationToken cancellationToken = default)
    {
        if (!IsAgentConnected) return;
        await SendAsync(new AgentMessage
        {
            Type = AgentMessageType.StopScript,
            ScriptId = scriptId
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAllScriptsAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAgentConnected) return;
        await SendAsync(new AgentMessage { Type = AgentMessageType.StopAll }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ShutdownAgentAsync(CancellationToken cancellationToken = default)
    {
        if (IsAgentConnected)
        {
            try
            {
                await SendAsync(new AgentMessage { Type = AgentMessageType.Shutdown }, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Ignore if pipe already closing.
            }
        }

        StopListening();
    }

    public async Task SendPingAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAgentConnected) return;
        await SendAsync(new AgentMessage { Type = AgentMessageType.Ping }, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendAsync(AgentMessage message, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_writer is null || !IsAgentConnected)
                throw new InvalidOperationException("Child Session agent pipe is not connected.");

            await _writer.WriteLineAsync(message.SerializeLine().AsMemory(), cancellationToken).ConfigureAwait(false);
            await _writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task AcceptAndReadLoopAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        try
        {
            await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            _reader = new StreamReader(server, new UTF8Encoding(false), leaveOpen: true);
            _writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = false };

            _logs.LogInfo("child-session", "子会话运行代理已通过命名管道建立连接。", "子会话管道");
            _connectedTcs?.TrySetResult(true);
            AgentConnectionChanged?.Invoke(true);

            await SendPingAsync(ct).ConfigureAwait(false);

            while (!ct.IsCancellationRequested && server.IsConnected)
            {
                var line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                var msg = AgentMessage.DeserializeLine(line);
                if (msg is null)
                    continue;

                HandleIncomingMessage(msg);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }
        catch (Exception ex)
        {
            _logs.LogWarning("child-session", $"Child pipe disconnected: {ex.Message}", "ChildPipe");
        }
        finally
        {
            _connectedTcs?.TrySetResult(false);
            AgentPid = null;
            AgentSessionId = null;

            foreach (var kv in _pendingRuns)
            {
                if (_pendingRuns.TryRemove(kv.Key, out var tcs))
                {
                    tcs.TrySetResult(new ScriptRunResult(kv.Key, -1, WasCancelled: true, ErrorMessage: "Child Session agent disconnected."));
                }
            }

            AgentConnectionChanged?.Invoke(false);
        }
    }

    private void HandleIncomingMessage(AgentMessage msg)
    {
        switch (msg.Type)
        {
            case AgentMessageType.Pong:
                var isFirstPong = AgentPid is null;
                AgentPid = msg.AgentPid;
                AgentSessionId = msg.SessionId;
                if (isFirstPong)
                {
                    _logs.LogInfo("child-session", $"代理就绪（PID={msg.AgentPid}, 会话={msg.SessionId}, 管理员={(msg.IsElevated ? "是" : "否")}, 账户={msg.AccountName ?? "未知"}）。", "子会话代理");
                    if (msg.IsServiceAccount)
                        _logs.LogWarning("child-session", $"子会话代理正以服务账户 {msg.AccountName} 运行，而不是当前用户；脚本可能使用错误的用户配置，请断开并重新连接子会话。", "子会话代理");
                    else if (!msg.IsElevated)
                        _logs.LogWarning("child-session", "子会话代理没有管理员权限，需要管理员权限的脚本将无法启动。", "子会话代理");
                }
                break;

            case AgentMessageType.Log:
                _logs.Log(
                    msg.ScriptId ?? "child-session",
                    msg.LogLevel,
                    msg.LogSource ?? "ChildAgent",
                    msg.Message ?? string.Empty);
                break;

            case AgentMessageType.ScriptStarted:
                _logs.LogInfo(msg.ScriptId ?? "child-session", msg.Message ?? "Started in Child Session.", "ChildAgent");
                break;

            case AgentMessageType.ScriptExited:
                if (!string.IsNullOrWhiteSpace(msg.ScriptId) &&
                    _pendingRuns.TryRemove(msg.ScriptId, out var tcs))
                {
                    tcs.TrySetResult(new ScriptRunResult(
                        msg.ScriptId,
                        msg.ExitCode,
                        msg.WasCancelled,
                        msg.Message));
                }
                break;

            case AgentMessageType.Frame:
                if (!string.IsNullOrWhiteSpace(msg.ScriptId) &&
                    _captures.TryGetValue(msg.ScriptId, out var capture) &&
                    !string.IsNullOrWhiteSpace(msg.FrameFile) && !string.IsNullOrWhiteSpace(msg.FrameKind))
                {
                    capture.OnFrame?.Invoke(new RunFrame(
                        msg.FrameSequence,
                        msg.FrameTime ?? DateTimeOffset.Now,
                        msg.FrameKind,
                        msg.FrameFile,
                        msg.FrameWidth,
                        msg.FrameHeight,
                        msg.FrameChange,
                        msg.FrameTitle));
                }
                break;

            case AgentMessageType.Error:
                _logs.LogError(msg.ScriptId ?? "child-session", msg.Message ?? "Unknown agent error.", "ChildAgent");
                if (!string.IsNullOrWhiteSpace(msg.ScriptId) &&
                    _pendingRuns.TryRemove(msg.ScriptId, out var errTcs))
                {
                    errTcs.TrySetResult(new ScriptRunResult(msg.ScriptId, -1, false, msg.Message));
                }
                break;
        }
    }

    public void StopListening()
    {
        try { _sessionCts?.Cancel(); } catch { }
        try { _writer?.Dispose(); } catch { }
        try { _reader?.Dispose(); } catch { }
        try { _server?.Dispose(); } catch { }
        try { _sessionCts?.Dispose(); } catch { }

        _writer = null;
        _reader = null;
        _server = null;
        _sessionCts = null;
        AgentPid = null;
        AgentSessionId = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopListening();
        _writeLock.Dispose();
    }
}
