using System.Text.Json.Serialization;

namespace ScriptManager.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScriptRunState
{
    Idle,
    CheckingUpdate,
    Installing,
    Running,
    Stopping,
    Error
}

public sealed class InstalledScriptState
{
    public string ScriptId { get; set; } = string.Empty;
    public string? InstalledVersion { get; set; }
    public DateTimeOffset? InstalledAtUtc { get; set; }
    public string? InstalledAssetName { get; set; }
    public ExecutionSessionMode? PreferredSessionMode { get; set; }
}

public sealed class AppState
{
    public string ThemePreference { get; set; } = "Default";
    public int ChildSessionWidth { get; set; } = 1920;
    public int ChildSessionHeight { get; set; } = 1080;
    public bool ChildSessionMatchPrimary { get; set; }
    public Dictionary<string, InstalledScriptState> Scripts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ReleaseInfo
{
    public string TagName { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public DateTimeOffset? PublishedAt { get; init; }
    public string? HtmlUrl { get; init; }
    public string AssetName { get; init; } = string.Empty;
    public string AssetDownloadUrl { get; init; } = string.Empty;
    public long AssetSizeBytes { get; init; }
    public bool IsPrerelease { get; init; }
}

public sealed record InstallProgressReport(
    string Stage,
    double Percentage,
    long BytesTransferred = 0,
    long TotalBytes = 0,
    string? Detail = null);
