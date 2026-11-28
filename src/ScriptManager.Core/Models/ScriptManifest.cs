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
    DirectUrl,
    MirrorChyan,

    /// <summary>An existing install the user pointed at; nothing is downloaded.</summary>
    Local,

    /// <summary>A local git clone of the project's source, updated with git and pip.</summary>
    GitCheckout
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

    /// <summary>MirrorChyan resource id (rid) when Type is MirrorChyan, e.g. "okww".</summary>
    public string? ResourceId { get; set; }

    /// <summary>MirrorChyan update channel: stable, beta or alpha.</summary>
    public string? Channel { get; set; }

    /// <summary>Optional MirrorChyan os filter (win/linux/darwin). Leave empty for resources published without one.</summary>
    public string? Os { get; set; }

    /// <summary>Optional MirrorChyan arch filter (x86_64/aarch64). Leave empty for resources published without one.</summary>
    public string? Arch { get; set; }

    /// <summary>
    /// File extension used for the downloaded package when the source does not supply a file name
    /// (MirrorChyan download links carry none), e.g. ".7z".
    /// </summary>
    public string? PackageExtension { get; set; }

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

    /// <summary>
    /// Download sources the user can choose from when adding the project, in display order.
    /// When empty, <see cref="Source"/> is the only one. A local install is always offered as well.
    /// </summary>
    public List<DownloadSource> Sources { get; set; } = new();

    public IReadOnlyList<DownloadSource> GetDownloadSources()
        => Sources.Count > 0 ? Sources : new[] { Source };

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
