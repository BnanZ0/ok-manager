using System.Text.Json.Serialization;

namespace ScriptManager.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RunHistoryOutcome
{
    Succeeded,
    PartialFailed,
    Failed,
    Cancelled
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RunHistoryItemStatus
{
    Succeeded,
    Failed,
    Cancelled
}

/// <summary>
/// Persisted record of a single app (or target) execution within a queue run or standalone run.
/// </summary>
public sealed class RunHistoryItem
{
    public string ScriptId { get; set; } = string.Empty;
    public string ScriptName { get; set; } = string.Empty;
    public string TargetName { get; set; } = string.Empty;
    public string? TaskName { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    public RunHistoryItemStatus Status { get; set; }
    public int ExitCode { get; set; }
    public int IssueCount { get; set; }
    public string? ErrorMessage { get; set; }
    public string? ReportPath { get; set; }
}

/// <summary>
/// Persisted record of one top-level run (either a full queue run or a single-project run).
/// Retained for 7 days alongside the HTML run reports.
/// </summary>
public sealed class RunHistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public bool IsQueueRun { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    public RunHistoryOutcome Outcome { get; set; }
    public string Summary { get; set; } = string.Empty;
    public List<RunHistoryItem> Items { get; set; } = new();
}
