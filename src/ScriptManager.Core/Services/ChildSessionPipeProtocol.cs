using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AgentMessageType
{
    Ping,
    Pong,
    StartScript,
    StopScript,
    StopAll,
    Shutdown,
    Log,
    ScriptStarted,
    ScriptExited,
    Error,

    /// <summary>Agent → host: a run-report screenshot was saved (Frame* fields).</summary>
    Frame,

    /// <summary>Host → agent: take a run-report screenshot of ScriptId now.</summary>
    CaptureNow
}

public sealed class AgentMessage
{
    public AgentMessageType Type { get; set; }
    public string? RequestId { get; set; }
    public string? ScriptId { get; set; }
    public string? Executable { get; set; }
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? OutputEncoding { get; set; }
    public bool RequiresAdmin { get; set; }
    public LogLevelKind LogLevel { get; set; } = LogLevelKind.Info;
    public string? LogSource { get; set; }
    public string? Message { get; set; }
    public int ExitCode { get; set; }
    public bool WasCancelled { get; set; }
    public int AgentPid { get; set; }
    public uint SessionId { get; set; }
    public bool IsElevated { get; set; }

    /// <summary>Pong: the Windows account the agent runs as.</summary>
    public string? AccountName { get; set; }

    /// <summary>Pong: the agent runs as SYSTEM or another service account instead of the user.</summary>
    public bool IsServiceAccount { get; set; }

    // ---- run report screenshots ----

    /// <summary>StartScript: folder to save screenshots in; null = no screenshots.</summary>
    public string? CaptureDirectory { get; set; }
    public int CaptureIntervalMs { get; set; }
    public string? GameProcess { get; set; }
    public string? GameTitle { get; set; }

    /// <summary>Frame: the saved screenshot.</summary>
    public int FrameSequence { get; set; }
    public DateTimeOffset? FrameTime { get; set; }
    public string? FrameKind { get; set; }
    public string? FrameFile { get; set; }
    public int FrameWidth { get; set; }
    public int FrameHeight { get; set; }
    public double FrameChange { get; set; }
    public string? FrameTitle { get; set; }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public string SerializeLine() => JsonSerializer.Serialize(this, JsonOptions);

    public static AgentMessage? DeserializeLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;
        return JsonSerializer.Deserialize<AgentMessage>(line, JsonOptions);
    }
}
