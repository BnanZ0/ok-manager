using System.Text.Json.Serialization;

namespace ScriptManager.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ExecutionSessionMode
{
    MainDesktop,
    ChildSession
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DownloadSourceType
{
    GitHubRelease,
    DirectUrl
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InstallerType
{
    Auto,
    Archive,
    InnoSetup,
    Nsis,
    Msi,
    Executable
}

public sealed class DownloadSource
{
    public DownloadSourceType Type { get; set; } = DownloadSourceType.GitHubRelease;

    /// <summary>GitHub repository in "owner/repo" format when Type is GitHubRelease.</summary>
    public string? Repo { get; set; }

    /// <summary>Direct download URL when Type is DirectUrl.</summary>
    public string? DirectUrl { get; set; }

    /// <summary>
    /// Wildcard pattern(s) separated by '|' in priority order, e.g. "MAA-v*-win-x64.zip|*.7z".
    /// </summary>
    public string AssetPattern { get; set; } = "*.zip";

    public bool IncludePrereleases { get; set; }

    public InstallerType InstallerType { get; set; } = InstallerType.Auto;

    /// <summary>
    /// Optional silent installer arguments. Supports "{installDir}" placeholder.
    /// </summary>
    public string? SilentArgs { get; set; }

    /// <summary>
    /// When extracting archives, flatten a single top-level directory if present.
    /// </summary>
    public bool StripTopLevelDirectory { get; set; } = true;
}

public sealed class ScriptManifest
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = "Automation";
    public string? HomepageUrl { get; set; }
    public DownloadSource Source { get; set; } = new();

    /// <summary>Install directory, relative to app base directory or absolute.</summary>
    public string InstallDirectory { get; set; } = string.Empty;

    /// <summary>Executable path relative to InstallDirectory (or absolute).</summary>
    public string Executable { get; set; } = string.Empty;

    /// <summary>Default launch arguments.</summary>
    public string Arguments { get; set; } = string.Empty;

    /// <summary>Optional working directory relative to InstallDirectory (or absolute).</summary>
    public string? WorkingDirectory { get; set; }

    public bool RequiresAdmin { get; set; }
    public bool SupportsChildSession { get; set; }
    public ExecutionSessionMode DefaultSessionMode { get; set; } = ExecutionSessionMode.MainDesktop;

    /// <summary>Source manifest file path on disk (populated at load time).</summary>
    [JsonIgnore]
    public string? ManifestPath { get; set; }
}
