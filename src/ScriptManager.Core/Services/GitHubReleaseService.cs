using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed class GitHubReleaseService : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    public GitHubReleaseService(HttpClient? httpClient = null)
    {
        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _http = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OK-Manager", "1.0"));
            _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
            if (!string.IsNullOrWhiteSpace(token))
            {
                _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            }

            _ownsHttpClient = true;
        }
    }

    public async Task<ReleaseInfo> CheckLatestReleaseAsync(
        ScriptManifest manifest,
        CancellationToken cancellationToken = default)
    {
        var source = manifest.Source;
        if (source.Type == DownloadSourceType.DirectUrl)
        {
            return ResolveDirectUrlRelease(source);
        }

        if (string.IsNullOrWhiteSpace(source.Repo) || !source.Repo.Contains('/'))
        {
            throw new InvalidOperationException($"Invalid GitHub repo '{source.Repo}'. Expected 'owner/repo'.");
        }

        var release = await FetchReleaseDtoAsync(source.Repo.Trim(), source.IncludePrereleases, cancellationToken)
            .ConfigureAwait(false);

        var matchedAsset = SelectBestAsset(release.Assets, source.AssetPattern);
        if (matchedAsset is null)
        {
            var available = string.Join(", ", release.Assets.Select(a => a.Name));
            throw new InvalidOperationException(
                $"No release asset matched pattern '{source.AssetPattern}' in release '{release.TagName}'. Available assets: {available}");
        }

        return new ReleaseInfo
        {
            TagName = release.TagName,
            Version = NormalizeVersion(release.TagName),
            Name = string.IsNullOrWhiteSpace(release.Name) ? release.TagName : release.Name,
            PublishedAt = release.PublishedAt,
            HtmlUrl = release.HtmlUrl,
            AssetName = matchedAsset.Name,
            AssetDownloadUrl = matchedAsset.BrowserDownloadUrl,
            AssetSizeBytes = matchedAsset.Size,
            IsPrerelease = release.Prerelease
        };
    }

    /// <summary>Latest published release of <paramref name="repo"/> ("owner/name"), including its notes and asset digests.</summary>
    public Task<GitHubReleaseDto> FetchLatestReleaseAsync(
        string repo,
        bool includePrereleases = false,
        CancellationToken cancellationToken = default)
        => FetchReleaseDtoAsync(repo, includePrereleases, cancellationToken);

    private async Task<GitHubReleaseDto> FetchReleaseDtoAsync(
        string repo,
        bool includePrereleases,
        CancellationToken cancellationToken)
    {
        if (!includePrereleases)
        {
            var latestUrl = $"https://api.github.com/repos/{repo}/releases/latest";
            using var latestResp = await _http.GetAsync(latestUrl, cancellationToken).ConfigureAwait(false);
            if (latestResp.IsSuccessStatusCode)
            {
                await using var stream = await latestResp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                var dto = await JsonSerializer.DeserializeAsync<GitHubReleaseDto>(stream, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                if (dto is not null)
                    return dto;
            }
            else if (latestResp.StatusCode != System.Net.HttpStatusCode.NotFound)
            {
                var body = await latestResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new HttpRequestException(
                    $"GitHub API error ({(int)latestResp.StatusCode} {latestResp.ReasonPhrase}) for {repo}: {Truncate(body, 220)}");
            }
        }

        var listUrl = $"https://api.github.com/repos/{repo}/releases?per_page=10";
        using var listResp = await _http.GetAsync(listUrl, cancellationToken).ConfigureAwait(false);
        if (!listResp.IsSuccessStatusCode)
        {
            var body = await listResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException(
                $"GitHub API error ({(int)listResp.StatusCode} {listResp.ReasonPhrase}) for {repo}: {Truncate(body, 220)}");
        }

        await using var listStream = await listResp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var releases = await JsonSerializer.DeserializeAsync<List<GitHubReleaseDto>>(listStream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var selected = releases?
            .Where(r => !r.Draft && (includePrereleases || !r.Prerelease))
            .FirstOrDefault();

        return selected ?? throw new InvalidOperationException($"No published releases found for GitHub repo '{repo}'.");
    }

    private static ReleaseInfo ResolveDirectUrlRelease(DownloadSource source)
    {
        if (string.IsNullOrWhiteSpace(source.DirectUrl))
            throw new InvalidOperationException("DirectUrl is empty.");

        var uri = new Uri(source.DirectUrl);
        var fileName = Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = "package.zip";
        }

        return new ReleaseInfo
        {
            TagName = "direct",
            Version = "direct",
            Name = fileName,
            AssetName = fileName,
            AssetDownloadUrl = source.DirectUrl,
            AssetSizeBytes = 0,
            HtmlUrl = source.DirectUrl
        };
    }

    public static GitHubAssetDto? SelectBestAsset(IReadOnlyList<GitHubAssetDto> assets, string patternList)
    {
        if (assets.Count == 0)
            return null;

        var patterns = (string.IsNullOrWhiteSpace(patternList) ? "*" : patternList)
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var pattern in patterns)
        {
            var regex = WildcardToRegex(pattern);
            var match = assets.FirstOrDefault(a => regex.IsMatch(a.Name));
            if (match is not null)
                return match;
        }

        return null;
    }

    public static bool MatchesWildcard(string text, string pattern)
        => WildcardToRegex(pattern).IsMatch(text);

    public static string NormalizeVersion(string? raw)
        => string.IsNullOrWhiteSpace(raw) ? string.Empty : raw.Trim().TrimStart('v', 'V');

    private static Regex WildcardToRegex(string wildcard)
    {
        var escaped = Regex.Escape(wildcard)
            .Replace("\\*", ".*")
            .Replace("\\?", ".");
        return new Regex($"^{escaped}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..max] + "...";

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    public sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("draft")]
        public bool Draft { get; set; }

        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; set; }

        [JsonPropertyName("published_at")]
        public DateTimeOffset? PublishedAt { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAssetDto> Assets { get; set; } = new();
    }

    public sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public long Size { get; set; }

        /// <summary>"sha256:&lt;hex&gt;" for assets uploaded after GitHub started recording digests.</summary>
        [JsonPropertyName("digest")]
        public string? Digest { get; set; }
    }
}
