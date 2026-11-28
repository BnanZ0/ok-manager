namespace ScriptManager.Core.Models;

public enum ChildSessionConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Error
}

public sealed class ChildSessionEnvironmentStatus
{
    public bool IsWindows64Bit { get; init; }
    public bool IsAdministrator { get; init; }
    public bool IsChildSessionsEnabled { get; init; }
    public string TermServiceStatus { get; init; } = "Unknown";
    public bool IsTermServiceRunning { get; init; }
    public string ScheduleServiceStatus { get; init; } = "Unknown";
    public bool IsScheduleServiceRunning { get; init; }
    public uint? ActiveChildSessionId { get; init; }
    public bool IsAgentConnected { get; init; }
    public IReadOnlyList<string> DiagnosticMessages { get; init; } = Array.Empty<string>();

    public bool IsReady =>
        IsWindows64Bit &&
        IsChildSessionsEnabled &&
        IsTermServiceRunning &&
        IsScheduleServiceRunning;
}

public sealed record ChildSessionResolutionPreset(
    string Label,
    int Width,
    int Height,
    bool MatchPrimary = false)
{
    public override string ToString() => Label;
}
