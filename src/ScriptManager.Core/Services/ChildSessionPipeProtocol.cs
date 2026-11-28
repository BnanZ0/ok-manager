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
    Error
}

public sealed class AgentMessage
{
    public AgentMessageType Type { get; set; }
    public string? RequestId { get; set; }
    public string? ScriptId { get; set; }
    public string? Executable { get; set; }
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public bool RequiresAdmin { get; set; }
    public LogLevelKind LogLevel { get; set; } = LogLevelKind.Info;
    public string? LogSource { get; set; }
    public string? Message { get; set; }
    public int ExitCode { get; set; }
    public bool WasCancelled { get; set; }
    public int AgentPid { get; set; }
    public uint SessionId { get; set; }
    public bool IsElevated { get; set; }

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
