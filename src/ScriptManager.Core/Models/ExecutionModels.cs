using System.Text.Json.Serialization;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LogLevelKind
{
    Info,
    StdOut,
    StdErr,
    Warning,
    Error
}

public sealed record LogEntry(
    DateTimeOffset Timestamp,
    string ScriptId,
    LogLevelKind Level,
    string Source,
    string Message)
{
    public string FormattedLine =>
        $"[{Timestamp.LocalDateTime:HH:mm:ss}] [{Source}] {Message}";
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ExecutionTargetKind
{
    Desktop,
    Emulator
}

public sealed record ExecutionTarget(
    ExecutionTargetKind Kind,
    ExecutionSessionMode SessionMode,
    EmulatorInstanceInfo? EmulatorInstance = null)
{
    public static ExecutionTarget Desktop(ExecutionSessionMode mode)
        => new(ExecutionTargetKind.Desktop, mode, null);

    public static ExecutionTarget Emulator(EmulatorInstanceInfo instance)
        => new(ExecutionTargetKind.Emulator, ExecutionSessionMode.MainDesktop, instance);

    public string DisplayName => Kind == ExecutionTargetKind.Emulator && EmulatorInstance is not null
        ? $"{EmulatorInstance.BrandName} #{EmulatorInstance.Index}（{EmulatorInstance.Name}）"
        : SessionMode == ExecutionSessionMode.ChildSession ? Loc.Get("Common_ChildSession") : Loc.Get("Common_MainDesktop");

    public string ShortDisplayName => Kind == ExecutionTargetKind.Emulator && EmulatorInstance is not null
        ? $"{EmulatorInstance.BrandName} #{EmulatorInstance.Index}"
        : SessionMode == ExecutionSessionMode.ChildSession ? Loc.Get("Common_ChildSession") : Loc.Get("Common_MainDesktop");
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum QueueItemStatus
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Cancelled
}

public sealed class TaskQueueItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string ScriptId { get; init; } = string.Empty;
    public string ScriptName { get; init; } = string.Empty;
    public ExecutionSessionMode SessionMode { get; set; }
    public string? ArgumentsOverride { get; set; }

    /// <summary>ok-script one-time task to run (class name), shown in the queue. Null for other projects.</summary>
    public string? TaskName { get; set; }
    public QueueItemStatus Status { get; set; } = QueueItemStatus.Pending;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int? ExitCode { get; set; }
    public string? ErrorMessage { get; set; }
}
