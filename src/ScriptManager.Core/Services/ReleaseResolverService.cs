using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>Routes "latest release" lookups to the right backend for each manifest's source type.</summary>
public sealed class ReleaseResolverService
{
    private readonly GitHubReleaseService _gitHub;
    private readonly MirrorChyanService _mirrorChyan;

    public ReleaseResolverService(GitHubReleaseService gitHub, MirrorChyanService mirrorChyan)
    {
        _gitHub = gitHub;
        _mirrorChyan = mirrorChyan;
    }

    public Task<ReleaseInfo> CheckLatestReleaseAsync(
        ScriptManifest manifest,
        CancellationToken cancellationToken = default)
        => manifest.Source.Type switch
        {
            DownloadSourceType.MirrorChyan => _mirrorChyan.CheckLatestReleaseAsync(manifest, currentVersion: null, cancellationToken),
            DownloadSourceType.Local => Task.FromException<ReleaseInfo>(
                new InvalidOperationException("本地项目不支持在线更新。")),
            _ => _gitHub.CheckLatestReleaseAsync(manifest, cancellationToken)
        };
}
