using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>Routes "latest release" lookups to the right backend for each manifest's source type.</summary>
public sealed class ReleaseResolverService
{
    private readonly GitHubReleaseService _gitHub;
    private readonly MirrorChyanService _mirrorChyan;
    private readonly GitCheckoutService _gitCheckout;
    private readonly PyAppifyUpdateService _pyAppify;
    private readonly AppPaths _paths;

    public ReleaseResolverService(
        GitHubReleaseService gitHub,
        MirrorChyanService mirrorChyan,
        GitCheckoutService gitCheckout,
        PyAppifyUpdateService pyAppify,
        AppPaths paths)
    {
        _gitHub = gitHub;
        _mirrorChyan = mirrorChyan;
        _gitCheckout = gitCheckout;
        _pyAppify = pyAppify;
        _paths = paths;
    }

    /// <summary>
    /// The pyappify app of an install downloaded from GitHub, which then updates incrementally
    /// through git instead of downloading the whole package again. Null for other installs.
    /// </summary>
    public PyAppifyApp? FindIncrementalApp(ScriptManifest manifest)
    {
        if (manifest.Source.Type != DownloadSourceType.GitHubRelease) return null;
        var installDir = _paths.ResolveInstallDirectory(manifest);
        return File.Exists(_paths.ResolveExecutablePath(manifest)) ? PyAppifyUpdateService.FindApp(installDir) : null;
    }

    public Task<ReleaseInfo> CheckLatestReleaseAsync(
        ScriptManifest manifest,
        CancellationToken cancellationToken = default)
        => manifest.Source.Type switch
        {
            DownloadSourceType.MirrorChyan => _mirrorChyan.CheckLatestReleaseAsync(manifest, currentVersion: null, cancellationToken),
            DownloadSourceType.GitCheckout => _gitCheckout.CheckLatestAsync(manifest, cancellationToken),
            DownloadSourceType.GitHubRelease when FindIncrementalApp(manifest) is { } app
                => _pyAppify.CheckLatestAsync(manifest, app, cancellationToken),
            DownloadSourceType.Local => Task.FromException<ReleaseInfo>(
                new InvalidOperationException("本地项目不支持在线更新。")),
            _ => _gitHub.CheckLatestReleaseAsync(manifest, cancellationToken)
        };
}
