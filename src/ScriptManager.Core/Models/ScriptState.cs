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
    Uninstalling,
    Error
}

public sealed class InstalledScriptState
{
    public string ScriptId { get; set; } = string.Empty;
    public string? InstalledVersion { get; set; }
    public DateTimeOffset? InstalledAtUtc { get; set; }
    public string? InstalledAssetName { get; set; }
    public ExecutionSessionMode? PreferredSessionMode { get; set; }

    /// <summary>Source the user chose when adding the project (null = the manifest's first source).</summary>
    public DownloadSourceType? SourceType { get; set; }

    /// <summary>Folder of an existing install when <see cref="SourceType"/> is Local.</summary>
    public string? LocalDirectory { get; set; }
}

public sealed class AppState
{
    public string ThemePreference { get; set; } = "Default";
    public int ChildSessionWidth { get; set; } = 1920;
    public int ChildSessionHeight { get; set; } = 1080;
    public bool ChildSessionMatchPrimary { get; set; }

    /// <summary>Check GitHub for a newer OK-Manager when the app starts.</summary>
    public bool AutoCheckAppUpdate { get; set; } = true;

    /// <summary>OK-Manager version of the previous start, to announce an update once. Null on first run.</summary>
    public string? LastRunVersion { get; set; }
    public Dictionary<string, InstalledScriptState> Scripts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ids of the catalog projects the user has added, in display order. Empty on first run.</summary>
    public List<string> AddedProjectIds { get; set; } = new();

    /// <summary>
    /// MirrorChyan CDK entered by the user. One key works for every MirrorChyan project.
    /// Stored only in the local, git-ignored state.json.
    /// </summary>
    public string? MirrorChyanCdk { get; set; }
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

    /// <summary>Expected SHA-256 of the package (hex), verified after download when present.</summary>
    public string? Sha256 { get; init; }
}

public sealed record InstallProgressReport(
    string Stage,
    double Percentage,
    long BytesTransferred = 0,
    long TotalBytes = 0,
    string? Detail = null);
