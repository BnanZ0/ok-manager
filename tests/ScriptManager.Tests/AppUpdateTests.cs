using System.Text.Json;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class AppUpdateTests : IDisposable
{
    private readonly string _root;
    private readonly string _app;
    private readonly string _payload;

    public AppUpdateTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        _app = Path.Combine(_root, "app");
        _payload = Path.Combine(_root, "payload");
        Directory.CreateDirectory(_app);
        Directory.CreateDirectory(_payload);
    }

    private static void Write(string dir, string rel, string content)
    {
        var path = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static void WriteManifest(string dir, params string[] files)
    {
        var manifest = new AppFileManifest
        {
            Version = "1.0.0",
            Files = files.Select(f => new AppFileEntry { Path = f }).ToList()
        };
        File.WriteAllText(Path.Combine(dir, AppUpdateService.FileManifestName), JsonSerializer.Serialize(manifest));
    }

    [Theory]
    [InlineData("1.2.4", "1.2.3", 1)]
    [InlineData("v1.10.0", "1.9.9", 1)]
    [InlineData("1.2.3", "v1.2.3", 0)]
    [InlineData("1.2.3", "1.2.3-beta.1", 1)]
    [InlineData("1.2.3-beta.2", "1.2.3-beta.1", 1)]
    [InlineData("1.2.3+abc", "1.2.3", 0)]
    [InlineData("garbage", "0.0.1", -1)]
    public void CompareVersions_OrdersSemanticVersions(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(AppUpdateService.CompareVersions(a, b)));
    }

    [Fact]
    public void ApplyUpdate_ReplacesAddsAndRemovesFiles_AndKeepsUserData()
    {
        Write(_app, "ScriptManager.App.exe", "old exe");
        Write(_app, "Old.dll", "dropped in new version");
        Write(_app, "scripts/okww.json", "old manifest");
        Write(_app, "state.json", "user state");
        Write(_app, "installed/okww/ok-ww.exe", "user project");
        Write(_app, "NotInManifest.txt", "unknown file, left alone");
        WriteManifest(_app, "ScriptManager.App.exe", "Old.dll", "scripts/okww.json", "state.json", "installed/okww/ok-ww.exe");

        Write(_payload, "ScriptManager.App.exe", "new exe");
        Write(_payload, "New.dll", "new");
        Write(_payload, "scripts/okww.json", "new manifest");
        Write(_payload, "state.json", "must not overwrite");
        WriteManifest(_payload, "ScriptManager.App.exe", "New.dll", "scripts/okww.json");

        // Simulate a loaded file: rename must still work while it is open with delete sharing.
        using (new FileStream(Path.Combine(_app, "ScriptManager.App.exe"), FileMode.Open, FileAccess.Read,
                   FileShare.Read | FileShare.Delete))
        {
            AppUpdateService.ApplyUpdate(_payload, _app);
        }

        Assert.Equal("new exe", File.ReadAllText(Path.Combine(_app, "ScriptManager.App.exe")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(_app, "New.dll")));
        Assert.Equal("new manifest", File.ReadAllText(Path.Combine(_app, "scripts/okww.json")));
        Assert.False(File.Exists(Path.Combine(_app, "Old.dll")));
        Assert.Equal("user state", File.ReadAllText(Path.Combine(_app, "state.json")));
        Assert.Equal("user project", File.ReadAllText(Path.Combine(_app, "installed/okww/ok-ww.exe")));
        Assert.True(File.Exists(Path.Combine(_app, "NotInManifest.txt")));
        Assert.Contains("New.dll", File.ReadAllText(Path.Combine(_app, AppUpdateService.FileManifestName)));

        Assert.True(File.Exists(Path.Combine(_app, "ScriptManager.App.exe.old")));
        AppUpdateService.CleanupAfterUpdate(_app);
        Assert.False(File.Exists(Path.Combine(_app, "ScriptManager.App.exe.old")));
        Assert.False(File.Exists(Path.Combine(_app, "Old.dll.old")));
        Assert.False(File.Exists(Path.Combine(_app, AppUpdateService.CleanupListName)));
    }

    [Fact]
    public void ApplyUpdate_RollsBackEverything_WhenAFileCannotBeReplaced()
    {
        Write(_app, "A.dll", "old a");
        Write(_app, "B.dll", "old b");
        Write(_payload, "A.dll", "new a");
        Write(_payload, "B.dll", "new b");
        Write(_payload, "C.dll", "new c");

        // Opened without delete sharing: it cannot be renamed, so the update must fail.
        var locked = new[] { "A.dll", "B.dll" }
            .Select(n => Path.Combine(_app, n))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Last();
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => AppUpdateService.ApplyUpdate(_payload, _app));
        }

        Assert.Equal("old a", File.ReadAllText(Path.Combine(_app, "A.dll")));
        Assert.Equal("old b", File.ReadAllText(Path.Combine(_app, "B.dll")));
        Assert.False(File.Exists(Path.Combine(_app, "A.dll.old")));
        Assert.False(File.Exists(Path.Combine(_app, AppUpdateService.CleanupListName)));
    }

    [Fact]
    public void ExtractChangelogNotes_ReturnsSectionsNewerThanCurrent()
    {
        const string changelog = """
            # 更新日志

            说明文字

            ## v1.3.0 (2026-12-10)
            - 新功能 C

            ## v1.2.0 (2026-12-01)
            - 新功能 B

            ## v1.1.0 (2026-11-28)
            - 新功能 A
            """;

        var notes = AppUpdateService.ExtractChangelogNotes(changelog, "1.1.0", "1.3.0");

        Assert.Contains("## v1.3.0 (2026-12-10)", notes);
        Assert.Contains("新功能 C", notes);
        Assert.Contains("新功能 B", notes);
        Assert.DoesNotContain("新功能 A", notes);
        Assert.DoesNotContain("说明文字", notes);
        Assert.True(notes.IndexOf("新功能 C", StringComparison.Ordinal) < notes.IndexOf("新功能 B", StringComparison.Ordinal));
    }

    [Fact]
    public void ExtractReleaseBodyNotes_TakesChineseSection()
    {
        const string body = """
            ### 更新日志 (中文)

            - 修复 A

            ### Changelog (English)

            - Fixed A

            ### 下载 / Downloads
            """;

        Assert.Equal("- 修复 A", AppUpdateService.ExtractReleaseBodyNotes(body));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }
}
