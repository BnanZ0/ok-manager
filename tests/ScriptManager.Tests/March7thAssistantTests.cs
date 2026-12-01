using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class March7thAssistantTests : IDisposable
{
    private readonly string _tempRoot;

    public March7thAssistantTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    private IReadOnlyList<ScriptManifest> LoadCatalog()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var paths = new AppPaths(_tempRoot);
        paths.EnsureDirectoriesExist();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(repoRoot, "scripts"), "*.json"))
            File.Copy(file, Path.Combine(paths.ScriptsDirectory, Path.GetFileName(file)), overwrite: true);

        var result = new ManifestService(paths).LoadAll();
        Assert.Empty(result.Errors);
        return result.Manifests;
    }

    [Fact]
    public void M7a_OffersMirrorChyanThenGitHubFullPackage()
    {
        var m7a = LoadCatalog().Single(m => m.Id == "m7a");

        var sources = m7a.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("March7thAssistant", sources[0].ResourceId);
        Assert.True(m7a.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.ChildSession, m7a.DefaultSessionMode);

        // The GitHub release also ships update.7z (a partial package) and an Android apk: pick the full 7z.
        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "update.7z" },
            new() { Name = "March7thAssistant_full_android.apk" },
            new() { Name = "March7thAssistant_full.zip" },
            new() { Name = "March7thAssistant_full.7z" }
        };
        Assert.Equal("March7thAssistant_full.7z", GitHubReleaseService.SelectBestAsset(assets, sources[1].AssetPattern)!.Name);
    }

    [Fact]
    public void M7a_StartOpensGui_QueueRunsFullRunWithoutWaitingForEnter()
    {
        var m7a = LoadCatalog().Single(m => m.Id == "m7a");

        Assert.Equal("March7th Launcher.exe", m7a.Executable);

        var queued = ManifestService.CreateQueueRunManifest(m7a);
        Assert.Equal("m7a", queued.Id);
        Assert.Equal("March7th Assistant.exe", queued.Executable);
        // Close the game and M7A after the run, whatever after_finish says in the user's M7A config
        // (Shutdown/Sleep would cut the queue short, Loop would never exit).
        Assert.Equal("main --non-interactive --after-finish Exit", queued.Arguments);
        Assert.Equal("March7th Launcher.exe", m7a.Executable); // catalog manifest unchanged
    }

    [Fact]
    public void QueueRunManifest_IsTheManifestItself_WhenNoQueueCommandIsSet()
    {
        var okww = LoadCatalog().Single(m => m.Id == "okww");
        Assert.Same(okww, ManifestService.CreateQueueRunManifest(okww));
    }

    [Fact]
    public void OnlyOkScriptProjectsAreMarkedForSourceInstall()
    {
        var catalog = LoadCatalog();
        Assert.True(catalog.Single(m => m.Id == "okww").IsOkScript);
        Assert.False(catalog.Single(m => m.Id == "maa").IsOkScript);
        Assert.False(catalog.Single(m => m.Id == "m7a").IsOkScript);
        Assert.False(catalog.Single(m => m.Id == "bettergi").IsOkScript);
    }

    [Fact]
    public void BetterGi_OffersMirrorChyanThenGitHubArchive_AndRunsOneDragonInQueue()
    {
        var bgi = LoadCatalog().Single(m => m.Id == "bettergi");

        var sources = bgi.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("BGI", sources[0].ResourceId);
        Assert.True(bgi.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.ChildSession, bgi.DefaultSessionMode);
        Assert.Equal("BetterGI.exe", bgi.Executable);
        Assert.Equal("YuanShen.exe", bgi.GameWindow?.Process);

        // GitHub release ships BetterGI.Install.*.exe and BetterGI_v*.7z: pick the portable 7z archive.
        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "BetterGI.Install.0.67.0.exe" },
            new() { Name = "BetterGI_v0.67.0.7z" }
        };
        Assert.Equal("BetterGI_v0.67.0.7z", GitHubReleaseService.SelectBestAsset(assets, sources[1].AssetPattern)!.Name);

        var queued = ManifestService.CreateQueueRunManifest(bgi);
        Assert.Equal("bettergi", queued.Id);
        Assert.Equal("BetterGI.exe", queued.Executable);
        Assert.Equal("startOneDragon", queued.Arguments);
    }

    [Fact]
    public void LogLines_DropTerminalColourCodes()
    {
        Assert.Equal("2026-11-30 01:23:56,370 | ERROR | 首次使用请先打开图形界面",
            LogHubService.StripAnsi("2026-11-30 01:23:56,370 | \u001b[91mERROR\u001b[0m | 首次使用请先打开图形界面"));
        Assert.Equal("plain", LogHubService.StripAnsi("plain"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
