using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>A newer OK-Manager release found on GitHub.</summary>
public sealed class AppUpdateInfo
{
    public string Version { get; init; } = string.Empty;
    public string TagName { get; init; } = string.Empty;
    public DateTimeOffset? PublishedAt { get; init; }
    public string? ReleaseUrl { get; init; }

    /// <summary>Update notes: the changelog sections of every version newer than the running one.</summary>
    public string Notes { get; init; } = string.Empty;

    /// <summary>The update-only package. Null when the release has none (the user must run the installer).</summary>
    public string? PackageName { get; init; }
    public string? PackageUrl { get; init; }
    public long PackageSize { get; init; }
    public string? PackageSha256 { get; init; }
}

/// <summary>
/// Self-update of OK-Manager from its GitHub releases. A release carries
/// <c>OK-Manager-vX.Y.Z-setup.exe</c> (full installer) and <c>OK-Manager-vX.Y.Z-update.zip</c>
/// (the app folder only), which this service downloads and applies in place.
/// <para>
/// Applying works while the app is running: Windows lets a loaded exe or DLL be renamed, so each file
/// being replaced is moved aside to <c>*.old</c> and the new one copied in. Any failure rolls every
/// change back. The <c>*.old</c> files are listed in <c>update-cleanup.txt</c> and deleted on the next start.
/// User data (installed projects, downloads, logs, state.json) is never touched.
/// </para>
/// </summary>
public sealed class AppUpdateService : IDisposable
{
    public const string DefaultRepo = "ok-oldking/ok-manager";
    public const string UpdatePackagePattern = "OK-Manager-*-update.zip";
    public const string FileManifestName = "app-files.json";
    public const string CleanupListName = "update-cleanup.txt";
    public const string AppExecutableName = "ScriptManager.App.exe";
    private const string ChangelogFileName = "CHANGELOG.zh-CN.md";

    /// <summary>Top-level entries of the app folder that belong to the user and are never replaced or removed.</summary>
    private static readonly HashSet<string> ProtectedEntries = new(StringComparer.OrdinalIgnoreCase)
    {
        "installed", "downloads", "logs", "state.json", "state.json.tmp", CleanupListName
    };

    private readonly AppPaths _paths;
    private readonly GitHubReleaseService _gitHub;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly string _repo;

    public AppUpdateService(AppPaths paths, GitHubReleaseService gitHub, HttpClient? httpClient = null, string repo = DefaultRepo)
    {
        _paths = paths;
        _gitHub = gitHub;
        _repo = repo;
        if (httpClient is not null)
        {
            _http = httpClient;
        }
        else
        {
            _http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OK-Manager", CurrentVersion));
            _ownsHttpClient = true;
        }
    }

    /// <summary>Version of the running app, e.g. "1.2.3" (from the assembly's informational version).</summary>
    public static string CurrentVersion { get; } = ReadCurrentVersion();

    private static string ReadCurrentVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(AppUpdateService).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                   ?? assembly.GetName().Version?.ToString(3)
                   ?? "0.0.0";
        var plus = info.IndexOf('+'); // the SDK appends "+<commit>"
        return plus >= 0 ? info[..plus] : info;
    }

    /// <summary>Returns the latest release when it is newer than <paramref name="currentVersion"/>, else null.</summary>
    public async Task<AppUpdateInfo?> CheckForUpdateAsync(string? currentVersion = null, CancellationToken cancellationToken = default)
    {
        currentVersion ??= CurrentVersion;
        var release = await _gitHub.FetchLatestReleaseAsync(_repo, includePrereleases: false, cancellationToken)
            .ConfigureAwait(false);
        var latest = GitHubReleaseService.NormalizeVersion(release.TagName);
        if (CompareVersions(latest, currentVersion) <= 0)
            return null;

        var asset = GitHubReleaseService.SelectBestAsset(release.Assets, UpdatePackagePattern);
        var notes = await FetchNotesAsync(release, currentVersion, latest, cancellationToken).ConfigureAwait(false);

        return new AppUpdateInfo
        {
            Version = latest,
            TagName = release.TagName,
            PublishedAt = release.PublishedAt,
            ReleaseUrl = release.HtmlUrl,
            Notes = notes,
            PackageName = asset?.Name,
            PackageUrl = asset?.BrowserDownloadUrl,
            PackageSize = asset?.Size ?? 0,
            PackageSha256 = ParseSha256Digest(asset?.Digest)
        };
    }

    /// <summary>
    /// Update notes: the changelog at the release tag, cut to the versions after the current one.
    /// Falls back to the Chinese section of the release body (written from the same changelog).
    /// </summary>
    private async Task<string> FetchNotesAsync(
        GitHubReleaseService.GitHubReleaseDto release, string currentVersion, string latestVersion, CancellationToken ct)
    {
        try
        {
            var url = $"https://raw.githubusercontent.com/{_repo}/{Uri.EscapeDataString(release.TagName)}/{ChangelogFileName}";
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var changelog = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var notes = ExtractChangelogNotes(changelog, currentVersion, latestVersion);
                if (!string.IsNullOrWhiteSpace(notes))
                    return notes;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            // Fall back to the release body.
        }

        return ExtractReleaseBodyNotes(release.Body);
    }

    /// <summary>
    /// Joins the <c>## vX.Y.Z</c> sections of <paramref name="changelog"/> whose version is newer than
    /// <paramref name="currentVersion"/> and not newer than <paramref name="latestVersion"/>, newest first.
    /// </summary>
    public static string ExtractChangelogNotes(string changelog, string currentVersion, string latestVersion)
    {
        var result = new StringBuilder();
        var include = false;
        foreach (var rawLine in changelog.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var token = line[3..].Trim().Split(' ', 2)[0].Trim('[', ']');
                var version = GitHubReleaseService.NormalizeVersion(token);
                include = TryParseVersion(version, out _, out _)
                          && CompareVersions(version, currentVersion) > 0
                          && CompareVersions(version, latestVersion) <= 0;
                if (include)
                {
                    if (result.Length > 0) result.AppendLine();
                    result.AppendLine(line);
                }
                continue;
            }

            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                include = false;
                continue;
            }

            if (include)
                result.AppendLine(line);
        }

        return result.ToString().Trim();
    }

    /// <summary>The "更新日志 (中文)" section of a release body, or the whole body without the downloads section.</summary>
    public static string ExtractReleaseBodyNotes(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return string.Empty;

        var lines = body.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.StartsWith("### 更新日志", StringComparison.Ordinal));
        if (start < 0)
            return body.Trim();

        var end = Array.FindIndex(lines, start + 1, l => l.StartsWith("### ", StringComparison.Ordinal));
        var section = lines[(start + 1)..(end < 0 ? lines.Length : end)];
        return string.Join('\n', section).Trim();
    }

    private static string? ParseSha256Digest(string? digest)
    {
        const string prefix = "sha256:";
        return digest is not null && digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? digest[prefix.Length..].Trim().ToLowerInvariant()
            : null;
    }

    /// <summary>Downloads and verifies the update package and extracts it. Returns the extracted folder.</summary>
    public async Task<string> DownloadAsync(
        AppUpdateInfo update,
        IProgress<InstallProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(update.PackageUrl) || string.IsNullOrWhiteSpace(update.PackageName))
            throw new InvalidOperationException("该版本没有提供更新包，请下载完整安装包进行安装。");

        var workDir = Path.Combine(_paths.DownloadsDirectory, "app-update");
        if (Directory.Exists(workDir))
            Directory.Delete(workDir, recursive: true);
        Directory.CreateDirectory(workDir);

        var packagePath = Path.Combine(workDir, Path.GetFileName(update.PackageName));
        using (var response = await _http.GetAsync(update.PackageUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                   .ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? update.PackageSize;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var target = new FileStream(packagePath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);

            var buffer = new byte[1 << 16];
            long received = 0;
            var lastReport = DateTime.MinValue;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;
                if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(150))
                {
                    lastReport = DateTime.UtcNow;
                    var pct = total > 0 ? received * 85.0 / total : 0;
                    progress?.Report(new InstallProgressReport("下载中", pct, received, total));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(update.PackageSha256))
        {
            progress?.Report(new InstallProgressReport("校验中", 88, Detail: "正在校验 SHA-256..."));
            var actual = await InstallerService.ComputeSha256Async(packagePath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actual, update.PackageSha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(packagePath);
                throw new InvalidOperationException($"更新包 SHA-256 校验失败（期望 {update.PackageSha256}，实际 {actual}）。");
            }
        }

        progress?.Report(new InstallProgressReport("解压中", 92, Detail: "正在解压更新包..."));
        var payloadDir = Path.Combine(workDir, "payload");
        // ExtractToDirectory refuses entries that would land outside the target folder.
        await Task.Run(() => ZipFile.ExtractToDirectory(packagePath, payloadDir), cancellationToken).ConfigureAwait(false);
        File.Delete(packagePath);

        if (!File.Exists(Path.Combine(payloadDir, AppExecutableName)))
            throw new InvalidOperationException($"更新包无效：缺少 {AppExecutableName}。");

        return payloadDir;
    }

    /// <summary>
    /// Replaces the app files in <paramref name="targetDir"/> with those in <paramref name="payloadDir"/>.
    /// Files listed in the installed <c>app-files.json</c> but missing from the new version are removed.
    /// All-or-nothing: on failure every change is undone and the exception rethrown.
    /// </summary>
    public static void ApplyUpdate(string payloadDir, string targetDir)
    {
        payloadDir = Path.GetFullPath(payloadDir);
        targetDir = Path.GetFullPath(targetDir);

        var newFiles = Directory.EnumerateFiles(payloadDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(payloadDir, f))
            .Where(rel => !IsProtected(rel))
            .ToList();
        var newSet = new HashSet<string>(newFiles.Select(NormalizeRelative), StringComparer.OrdinalIgnoreCase);

        var removed = (ReadFileManifest(Path.Combine(targetDir, FileManifestName))?.Files ?? new List<AppFileEntry>())
            .Select(f => f.Path)
            .Where(rel => !string.IsNullOrWhiteSpace(rel) && IsSafeRelative(rel) && !IsProtected(rel))
            .Where(rel => !newSet.Contains(NormalizeRelative(rel)))
            .Where(rel => File.Exists(Path.Combine(targetDir, rel)))
            .ToList();

        // (dest, backup): backup is where the previous file was moved, null when dest did not exist before.
        var changes = new List<(string Dest, string? Backup)>();
        try
        {
            foreach (var rel in newFiles)
            {
                var dest = Path.Combine(targetDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                string? backup = null;
                if (File.Exists(dest))
                {
                    backup = MoveAside(dest);
                }
                changes.Add((dest, backup));
                File.Copy(Path.Combine(payloadDir, rel), dest, overwrite: false);
            }

            foreach (var rel in removed)
            {
                var dest = Path.Combine(targetDir, rel);
                changes.Add((dest, MoveAside(dest)));
            }
        }
        catch
        {
            Rollback(changes);
            throw;
        }

        var backups = changes.Where(c => c.Backup is not null).Select(c => c.Backup!).ToList();
        if (backups.Count > 0)
        {
            try
            {
                File.AppendAllLines(Path.Combine(targetDir, CleanupListName), backups, new UTF8Encoding(false));
            }
            catch
            {
                // The update itself succeeded; leftover *.old files are harmless.
            }
        }
    }

    /// <summary>Deletes the <c>*.old</c> files of a previous update. Call at startup, before anything is loaded from them.</summary>
    public static void CleanupAfterUpdate(string targetDir)
    {
        var listPath = Path.Combine(targetDir, CleanupListName);
        if (File.Exists(listPath))
        {
            var remaining = new List<string>();
            foreach (var path in File.ReadAllLines(listPath).Where(l => !string.IsNullOrWhiteSpace(l)))
            {
                try
                {
                    if (File.Exists(path))
                    {
                        File.SetAttributes(path, FileAttributes.Normal);
                        File.Delete(path);
                    }
                }
                catch
                {
                    remaining.Add(path); // still locked (e.g. the old agent is running); retry next start
                }
            }

            try
            {
                if (remaining.Count == 0) File.Delete(listPath);
                else File.WriteAllLines(listPath, remaining, new UTF8Encoding(false));
            }
            catch
            {
                // best effort
            }
        }

        try
        {
            var workDir = Path.Combine(targetDir, "downloads", "app-update");
            if (Directory.Exists(workDir))
                Directory.Delete(workDir, recursive: true);
        }
        catch
        {
            // best effort
        }
    }

    private static string MoveAside(string path)
    {
        var backup = path + ".old";
        for (var i = 1; File.Exists(backup); i++)
        {
            try
            {
                File.SetAttributes(backup, FileAttributes.Normal);
                File.Delete(backup);
            }
            catch
            {
                backup = $"{path}.{i}.old"; // an older backup is still locked
            }
        }

        File.Move(path, backup);
        return backup;
    }

    private static void Rollback(List<(string Dest, string? Backup)> changes)
    {
        for (var i = changes.Count - 1; i >= 0; i--)
        {
            var (dest, backup) = changes[i];
            try
            {
                if (File.Exists(dest) && (backup is null || File.Exists(backup)))
                    File.Delete(dest);
                if (backup is not null && File.Exists(backup))
                    File.Move(backup, dest);
            }
            catch
            {
                // Keep undoing the rest.
            }
        }
    }

    private static bool IsProtected(string relativePath)
    {
        var first = NormalizeRelative(relativePath).Split('/', 2)[0];
        return ProtectedEntries.Contains(first)
               || first.EndsWith(".local.json", StringComparison.OrdinalIgnoreCase)
               || relativePath.EndsWith(".old", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeRelative(string relativePath)
        => !Path.IsPathRooted(relativePath)
           && !NormalizeRelative(relativePath).Split('/').Any(part => part is ".." or "." or "");

    private static string NormalizeRelative(string relativePath) => relativePath.Replace('\\', '/');

    public static AppFileManifest? ReadFileManifest(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<AppFileManifest>(File.ReadAllText(path))
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Compares "1.2.3" / "v1.2.3" / "1.2.3-beta.1" versions; a prerelease sorts before its release.</summary>
    public static int CompareVersions(string? a, string? b)
    {
        var okA = TryParseVersion(a, out var va, out var preA);
        var okB = TryParseVersion(b, out var vb, out var preB);
        if (!okA || !okB)
            return okA.CompareTo(okB); // an unparseable version is the oldest

        var cmp = va.CompareTo(vb);
        if (cmp != 0) return cmp;
        if (preA.Length == 0 || preB.Length == 0)
            return preB.Length.CompareTo(preA.Length); // the one without a suffix is newer
        return string.Compare(preA, preB, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseVersion(string? raw, out Version version, out string prerelease)
    {
        version = new Version(0, 0, 0);
        prerelease = string.Empty;
        var text = GitHubReleaseService.NormalizeVersion(raw);
        var plus = text.IndexOf('+');
        if (plus >= 0) text = text[..plus];
        var dash = text.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = text[(dash + 1)..];
            text = text[..dash];
        }

        if (!Version.TryParse(text.Contains('.') ? text : text + ".0", out var parsed))
            return false;
        version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
        return true;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _http.Dispose();
    }
}

public sealed class AppFileManifest
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("files")]
    public List<AppFileEntry> Files { get; set; } = new();
}

public sealed class AppFileEntry
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }
}
