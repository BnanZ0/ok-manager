using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class ZzzOneDragonTests : IDisposable
{
    private readonly string _tempRoot;

    public ZzzOneDragonTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    private static string RepoRoot
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private IReadOnlyList<ScriptManifest> LoadCatalog()
    {
        var paths = new AppPaths(_tempRoot);
        paths.EnsureDirectoriesExist();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot, "scripts"), "*.json"))
            File.Copy(file, Path.Combine(paths.ScriptsDirectory, Path.GetFileName(file)), overwrite: true);

        var result = new ManifestService(paths).LoadAll();
        Assert.Empty(result.Errors);
        return result.Manifests;
    }

    [Fact]
    public void ZzzOd_OffersMirrorChyanThenGitHubWithRuntimeFull_AndHasValidIcon()
    {
        var zzz = LoadCatalog().Single(m => m.Id == "zzz-od");

        var sources = zzz.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("ZZZ-OneDragon", sources[0].ResourceId);
        Assert.Equal(".zip", sources[0].PackageExtension);
        Assert.Equal("OneDragon-Anything/ZenlessZoneZero-OneDragon", sources[1].Repo);
        Assert.False(zzz.IsOkScript);
        Assert.True(zzz.RequiresAdmin);
        Assert.True(zzz.SupportsDesktop);
        Assert.True(zzz.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.ChildSession, zzz.DefaultSessionMode);
        Assert.Equal("utf-8", zzz.OutputEncoding);
        Assert.Equal("ZenlessZoneZero.exe", zzz.GameWindow?.Process);
        Assert.Equal("OneDragon-RuntimeLauncher.exe", zzz.Executable);
        Assert.Equal(new[] { "OneDragon-Launcher.exe" }, zzz.AlternateExecutables);

        var iconFile = Path.Combine(RepoRoot, "scripts", zzz.Icon!);
        Assert.True(File.Exists(iconFile), $"Missing icon file: {iconFile}");
        Assert.True(new FileInfo(iconFile).Length > 0);

        // Latest GitHub releases ship updater zips, Installer.exe, Full-Environment, and WithRuntime-Full:
        // prefer WithRuntime-Full so the embedded runtime and models work out of the box.
        var v26Assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "ZenlessZoneZero-OneDragon-Environment.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-Launcher.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-RuntimeLauncher.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.6.1-Full-Environment.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.6.1-Full.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.6.1-Installer.exe" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.6.1-WithRuntime-Full.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.6.1-WithRuntime.zip" }
        };
        Assert.Equal(
            "ZenlessZoneZero-OneDragon-v2.6.1-WithRuntime-Full.zip",
            GitHubReleaseService.SelectBestAsset(v26Assets, sources[1].AssetPattern)!.Name);

        // Older releases without WithRuntime-Full fall back to Full-Environment.
        var legacyAssets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "ZenlessZoneZero-OneDragon-Launcher.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.3.3-Full-Environment.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.3.3-Full.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.3.3-Installer.exe" }
        };
        Assert.Equal(
            "ZenlessZoneZero-OneDragon-v2.3.3-Full-Environment.zip",
            GitHubReleaseService.SelectBestAsset(legacyAssets, sources[1].AssetPattern)!.Name);
    }

    [Fact]
    public void ZzzOd_StartOpensGui_QueueRunsOneDragonAndClosesGame()
    {
        var zzz = LoadCatalog().Single(m => m.Id == "zzz-od");

        Assert.Equal(string.Empty, zzz.Arguments);

        var queued = ManifestService.CreateQueueRunManifest(zzz);
        Assert.Equal("zzz-od", queued.Id);
        Assert.Equal("OneDragon-RuntimeLauncher.exe", queued.Executable);
        Assert.Equal(new[] { "OneDragon-Launcher.exe" }, queued.AlternateExecutables);
        Assert.Equal("--onedragon --close-game", queued.Arguments);
        Assert.Equal(string.Empty, zzz.Arguments); // catalog manifest unchanged
    }

    [Fact]
    public void ZzzOd_ResolvesRuntimeLauncherFirst_AndFallsBackToOriginalLauncher()
    {
        var zzz = LoadCatalog().Single(m => m.Id == "zzz-od");
        var paths = new AppPaths(_tempRoot);

        // Legacy / MirrorChyan install containing only OneDragon-Launcher.exe
        var legacyDir = Path.Combine(_tempRoot, "legacy");
        Directory.CreateDirectory(legacyDir);
        var legacyExe = Path.Combine(legacyDir, "OneDragon-Launcher.exe");
        File.WriteAllText(legacyExe, string.Empty);

        var legacyManifest = ManifestService.CreateEffectiveManifest(zzz, DownloadSourceType.Local, legacyDir);
        Assert.Equal(legacyExe, paths.ResolveExecutablePath(legacyManifest));
        Assert.Equal(legacyDir, ManifestService.FindLocalInstallDirectory(zzz, legacyDir));

        // When both exist, prefer OneDragon-RuntimeLauncher.exe (matches AUTO-MAS launcher priority)
        var runtimeExe = Path.Combine(legacyDir, "OneDragon-RuntimeLauncher.exe");
        File.WriteAllText(runtimeExe, string.Empty);
        Assert.Equal(runtimeExe, paths.ResolveExecutablePath(legacyManifest));

        // Subfolder detection works for either launcher
        var parentDir = Path.Combine(_tempRoot, "parent");
        var nestedDir = Path.Combine(parentDir, "ZenlessZoneZero-OneDragon");
        Directory.CreateDirectory(nestedDir);
        File.WriteAllText(Path.Combine(nestedDir, "OneDragon-Launcher.exe"), string.Empty);
        Assert.Equal(nestedDir, ManifestService.FindLocalInstallDirectory(zzz, parentDir));
    }

    [Fact]
    public void ZzzOd_ShortcutDiscoveryMatchesBothLauncherVariants()
    {
        var catalog = LoadCatalog();

        var legacyDir = Path.Combine(_tempRoot, "zzz-legacy");
        Directory.CreateDirectory(legacyDir);
        var legacyExe = Path.Combine(legacyDir, "OneDragon-Launcher.exe");
        File.WriteAllText(legacyExe, string.Empty);

        var legacyShortcuts = new[]
        {
            new ShortcutInfo(
                Path.Combine(_tempRoot, "绝区零一条龙.lnk"),
                legacyExe,
                legacyDir,
                null)
        };

        var legacyDetected = InstalledAppDiscoveryService.MatchShortcutsToCatalog(catalog, legacyShortcuts);
        var legacyMatch = Assert.Single(legacyDetected, d => d.ScriptId == "zzz-od");
        Assert.Equal(legacyDir, legacyMatch.InstallDirectory);
        Assert.Equal(DownloadSourceType.Local, legacyMatch.SourceType);

        var runtimeDir = Path.Combine(_tempRoot, "zzz-runtime");
        Directory.CreateDirectory(runtimeDir);
        var runtimeExe = Path.Combine(runtimeDir, "OneDragon-RuntimeLauncher.exe");
        File.WriteAllText(runtimeExe, string.Empty);

        var runtimeShortcuts = new[]
        {
            new ShortcutInfo(
                Path.Combine(_tempRoot, "绝区零一条龙-集成.lnk"),
                runtimeExe,
                runtimeDir,
                null)
        };

        var runtimeDetected = InstalledAppDiscoveryService.MatchShortcutsToCatalog(catalog, runtimeShortcuts);
        var runtimeMatch = Assert.Single(runtimeDetected, d => d.ScriptId == "zzz-od");
        Assert.Equal(runtimeDir, runtimeMatch.InstallDirectory);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
