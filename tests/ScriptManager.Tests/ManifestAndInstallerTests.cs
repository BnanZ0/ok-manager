using System.IO.Compression;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class ManifestAndInstallerTests : IDisposable
{
    private readonly string _tempRoot;

    public ManifestAndInstallerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void SampleManifests_LoadAndValidateCleanly()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var sampleScriptsDir = Path.Combine(repoRoot, "scripts");

        var paths = new AppPaths(_tempRoot);
        paths.EnsureDirectoriesExist();
        foreach (var file in Directory.EnumerateFiles(sampleScriptsDir, "*.json"))
        {
            File.Copy(file, Path.Combine(paths.ScriptsDirectory, Path.GetFileName(file)), overwrite: true);
        }

        var service = new ManifestService(paths);
        var result = service.LoadAll();

        Assert.Empty(result.Errors);
        Assert.Contains(result.Manifests, m => m.Id == "maa" && !m.SupportsChildSession && m.DefaultSessionMode == ExecutionSessionMode.MainDesktop);
        Assert.Contains(result.Manifests, m => m.Id == "okww" && m.Source.Type == DownloadSourceType.MirrorChyan && m.Source.ResourceId == "okww" && m.SupportsChildSession && m.DefaultSessionMode == ExecutionSessionMode.ChildSession);
    }

    [Fact]
    public void AssetPatternMatcher_SelectsByPriorityOrder()
    {
        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "MAA-v5.0.0-linux-x64.tar.gz", BrowserDownloadUrl = "https://example.invalid/linux" },
            new() { Name = "MAA-v5.0.0-win-x64.zip", BrowserDownloadUrl = "https://example.invalid/win-zip" },
            new() { Name = "MAA-v5.0.0-win-arm64.zip", BrowserDownloadUrl = "https://example.invalid/arm" }
        };

        var match = GitHubReleaseService.SelectBestAsset(assets, "MAA-v*-win-x64.zip|*.7z|*.zip");

        Assert.NotNull(match);
        Assert.Equal("MAA-v5.0.0-win-x64.zip", match!.Name);
    }

    [Fact]
    public async Task ZipExtraction_StripsSingleTopLevelFolderAndBlocksPathTraversal()
    {
        var zipPath = Path.Combine(_tempRoot, "sample.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("MAA-v5.1.0/MAA.exe");
            using (var writer = new StreamWriter(entry.Open()))
            {
                writer.Write("dummy-binary");
            }

            var cfg = archive.CreateEntry("MAA-v5.1.0/config/settings.json");
            using (var cfgWriter = new StreamWriter(cfg.Open()))
            {
                cfgWriter.Write("{}");
            }
        }

        var extractDir = Path.Combine(_tempRoot, "out");
        await InstallerService.ExtractArchiveAsync(zipPath, extractDir, stripTopLevelDirectory: true);

        Assert.True(File.Exists(Path.Combine(extractDir, "MAA.exe")));
        Assert.True(File.Exists(Path.Combine(extractDir, "config", "settings.json")));

        // Verify zip-slip protection
        var maliciousZip = Path.Combine(_tempRoot, "evil.zip");
        using (var archive = ZipFile.Open(maliciousZip, ZipArchiveMode.Create))
        {
            var evil = archive.CreateEntry("../escaped.txt");
            using var writer = new StreamWriter(evil.Open());
            writer.Write("bad");
        }

        var safeDir = Path.Combine(_tempRoot, "safe-out");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => InstallerService.ExtractArchiveAsync(maliciousZip, safeDir, stripTopLevelDirectory: false));
    }

    [Fact]
    public void InstallerArgs_ReplacesPlaceholdersCorrectly()
    {
        var args = InstallerService.BuildInstallerArgs(
            "/VERYSILENT /DIR=\"{installDir}\"",
            "/S",
            @"C:\Tools\ok-ww",
            @"C:\Downloads\setup.exe");

        Assert.Equal("/VERYSILENT /DIR=\"C:\\Tools\\ok-ww\"", args);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
