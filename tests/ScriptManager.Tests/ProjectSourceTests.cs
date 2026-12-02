using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class ProjectSourceTests : IDisposable
{
    private readonly string _tempRoot;

    public ProjectSourceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    private ScriptManifest LoadOkww()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var paths = new AppPaths(_tempRoot);
        paths.EnsureDirectoriesExist();
        File.Copy(Path.Combine(repoRoot, "scripts", "okww.json"), Path.Combine(paths.ScriptsDirectory, "okww.json"), overwrite: true);

        var result = new ManifestService(paths).LoadAll();
        Assert.Empty(result.Errors);
        return Assert.Single(result.Manifests);
    }

    [Fact]
    public void Okww_OffersMirrorChyanThenGitHub()
    {
        var manifest = LoadOkww();

        var sources = manifest.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal(DownloadSourceType.MirrorChyan, manifest.Source.Type);
    }

    [Fact]
    public void Okww_GitHubPattern_PicksChinaPackage()
    {
        var github = LoadOkww().GetDownloadSources().Single(s => s.Type == DownloadSourceType.GitHubRelease);
        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "ok-ww-win32-China-3.8.18.7z" },
            new() { Name = "ok-ww-win32-Global-3.8.18.7z" }
        };

        Assert.Equal("ok-ww-win32-China-3.8.18.7z", GitHubReleaseService.SelectBestAsset(assets, github.AssetPattern)!.Name);
    }

    [Fact]
    public void EffectiveManifest_UsesChosenSource_WithoutChangingCatalog()
    {
        var catalog = LoadOkww();

        var github = ManifestService.CreateEffectiveManifest(catalog, DownloadSourceType.GitHubRelease, null);
        var fallback = ManifestService.CreateEffectiveManifest(catalog, sourceType: null, localDirectory: null);

        Assert.Equal(DownloadSourceType.GitHubRelease, github.Source.Type);
        Assert.Equal("ok-oldking/ok-wuthering-waves", github.Source.Repo);
        Assert.Equal(DownloadSourceType.MirrorChyan, fallback.Source.Type);
        Assert.Equal(DownloadSourceType.MirrorChyan, catalog.Source.Type);
    }

    [Fact]
    public void EffectiveManifest_Local_PointsInstallDirectoryAtFolder()
    {
        var catalog = LoadOkww();
        var localDir = Path.Combine(_tempRoot, "my-okww");

        var local = ManifestService.CreateEffectiveManifest(catalog, DownloadSourceType.Local, localDir);
        var paths = new AppPaths(_tempRoot);

        Assert.Equal(DownloadSourceType.Local, local.Source.Type);
        Assert.Equal(Path.Combine(localDir, "ok-ww.cmd"), paths.ResolveExecutablePath(local));
    }

    [Fact]
    public void FindLocalInstallDirectory_AcceptsFolderOrItsParent()
    {
        var catalog = LoadOkww();
        var parent = Path.Combine(_tempRoot, "games");
        var install = Path.Combine(parent, "ok-ww");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "ok-ww.cmd"), "@echo off");
        var empty = Path.Combine(_tempRoot, "empty");
        Directory.CreateDirectory(empty);

        Assert.Equal(install, ManifestService.FindLocalInstallDirectory(catalog, install));
        Assert.Equal(install, ManifestService.FindLocalInstallDirectory(catalog, parent));
        Assert.Null(ManifestService.FindLocalInstallDirectory(catalog, empty));
    }

    [Fact]
    public void Manifest_CannotListLocalAsDownloadSource()
    {
        var manifest = new ScriptManifest
        {
            Id = "x",
            Name = "x",
            Executable = "x.exe",
            Sources = { new DownloadSource { Type = DownloadSourceType.Local } }
        };
        manifest.Source = manifest.Sources[0];

        Assert.NotNull(ManifestService.Validate(manifest));
    }

    [Fact]
    public void ReleaseResolver_LocalPyAppify_FindsIncrementalAppAndReadsVersion()
    {
        var catalog = LoadOkww();
        var localDir = Path.Combine(_tempRoot, "local-okww");
        var appDir = Path.Combine(localDir, "data", "apps", "ok-ww");
        Directory.CreateDirectory(Path.Combine(appDir, "working"));
        File.WriteAllText(Path.Combine(localDir, "ok-ww.cmd"), "@echo off");
        File.WriteAllText(Path.Combine(appDir, "app.json"), """
            {
              "current_version": "v3.8.18",
              "current_profile": "China",
              "profiles": [
                { "name": "China", "git_url": "https://example.invalid/ok-ww.git", "requirements": "requirements.txt", "pip_args": "" }
              ]
            }
            """);

        var local = ManifestService.CreateEffectiveManifest(catalog, DownloadSourceType.Local, localDir);
        var paths = new AppPaths(_tempRoot);
        var logs = new LogHubService(paths);
        using var github = new GitHubReleaseService();
        using var mirror = new MirrorChyanService(() => null);
        var resolver = new ReleaseResolverService(github, mirror, new GitCheckoutService(logs), new PyAppifyUpdateService(logs), paths);

        var app = resolver.FindIncrementalApp(local);
        Assert.NotNull(app);
        Assert.Equal("v3.8.18", resolver.TryReadLocalInstalledVersion(local));
    }

    [Fact]
    public void ReleaseResolver_CreateInstallManifest_ForLocal_UsesDownloadSourceAndPreservesLocalDirectory()
    {
        var catalog = LoadOkww();
        var localDir = Path.Combine(_tempRoot, "my-local-okww");
        var local = ManifestService.CreateEffectiveManifest(catalog, DownloadSourceType.Local, localDir);
        var paths = new AppPaths(_tempRoot);
        var logs = new LogHubService(paths);
        using var github = new GitHubReleaseService();
        using var mirror = new MirrorChyanService(() => null);
        var resolver = new ReleaseResolverService(github, mirror, new GitCheckoutService(logs), new PyAppifyUpdateService(logs), paths);

        var release = new ReleaseInfo { TagName = "v3.9.0", Version = "3.9.0", AssetName = "ok-ww.7z", AssetDownloadUrl = "https://example.invalid/ok-ww.7z" };
        var installManifest = resolver.CreateInstallManifest(local, release);

        Assert.Equal(DownloadSourceType.GitHubRelease, installManifest.Source.Type);
        Assert.Equal(Path.GetFullPath(localDir), installManifest.InstallDirectory);
        Assert.Equal(DownloadSourceType.Local, local.Source.Type);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
