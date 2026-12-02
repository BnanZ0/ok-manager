using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public class DiscoveryAndOrderingTests : IDisposable
{
    private readonly string _tempRoot;

    public DiscoveryAndOrderingTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ok-manager-discovery-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    private static ScriptManifest Manifest(string id, string exe, string? gameProcess = null, string? queueExe = null) => new()
    {
        Id = id,
        Name = id,
        Executable = exe,
        QueueExecutable = queueExe,
        GameWindow = gameProcess is null ? null : new GameWindowSpec { Process = gameProcess },
        Source = new DownloadSource { Type = DownloadSourceType.DirectUrl, DirectUrl = "https://example.invalid/pkg.zip" }
    };

    [Fact]
    public void CatalogOrdering_prioritizes_installed_games_and_puts_games_with_installed_app_at_end()
    {
        var catalog = new[]
        {
            Manifest("maa", "MAA.exe", gameProcess: null),
            Manifest("bettergi", "BetterGI.exe", gameProcess: "YuanShen.exe"),
            Manifest("m7a", "March7th Launcher.exe", gameProcess: "StarRail.exe"),
            Manifest("okww", "ok-ww.cmd", gameProcess: "Client-Win64-Shipping.exe"),
            Manifest("ww-alt", "WWAlt.exe", gameProcess: "Client-Win64-Shipping.exe"),
            Manifest("gi-alt", "GIAlt.exe", gameProcess: "YuanShen.exe"),
        };

        // YuanShen and Client-Win64-Shipping are installed on the system; StarRail is not.
        var detectedGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "yuanshen",
            "client-win64-shipping"
        };

        // Wuthering Waves already has an app installed.
        var gamesWithApp = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "client-win64-shipping"
        };

        var ordered = CatalogProjectOrdering.Order(catalog, detectedGames, gamesWithApp);

        // Tier 0 (game detected, no app yet): bettergi, gi-alt
        // Tier 1 (game not detected / no gameWindow, no app yet): maa, m7a
        // Tier 2 (game already has an app installed): okww, ww-alt
        Assert.Equal(
            new[] { "bettergi", "gi-alt", "maa", "m7a", "okww", "ww-alt" },
            ordered.Select(o => o.Manifest.Id).ToArray());

        Assert.True(ordered[0].IsGameDetected);
        Assert.False(ordered[0].GameAlreadyHasApp);
        Assert.False(ordered[2].IsGameDetected);
        Assert.False(ordered[2].GameAlreadyHasApp);
        Assert.True(ordered[4].IsGameDetected);
        Assert.True(ordered[4].GameAlreadyHasApp);
    }

    [Fact]
    public void InstalledAppDiscovery_matches_direct_queue_and_wrapper_shortcuts()
    {
        var betterGiDir = CreateAppDir("BetterGI", "BetterGI.exe");
        var m7aDir = CreateAppDir("M7A", "March7th Launcher.exe", "March7th Assistant.exe");
        var okwwDir = CreateAppDir("okww", "ok-ww.cmd");
        var missingDir = Path.Combine(_tempRoot, "MissingApp");

        var catalog = new[]
        {
            Manifest("bettergi", "BetterGI.exe", "YuanShen.exe"),
            Manifest("m7a", "March7th Launcher.exe", "StarRail.exe", queueExe: "March7th Assistant.exe"),
            Manifest("okww", "ok-ww.cmd", "Client-Win64-Shipping.exe"),
            Manifest("maa", "MAA.exe"),
        };

        var shortcuts = new[]
        {
            new ShortcutInfo(@"C:\Desktop\BetterGI.lnk", Path.Combine(betterGiDir, "BetterGI.exe"), betterGiDir, null),
            new ShortcutInfo(@"C:\StartMenu\M7A.lnk", Path.Combine(m7aDir, "March7th Assistant.exe"), m7aDir, null),
            new ShortcutInfo(@"C:\TaskBar\OKWW.lnk", @"C:\Windows\System32\cmd.exe", okwwDir, "/c ok-ww.cmd"),
            // Broken shortcut whose executable does not exist on disk must be ignored.
            new ShortcutInfo(@"C:\Desktop\MAA.lnk", Path.Combine(missingDir, "MAA.exe"), missingDir, null),
        };

        var detected = InstalledAppDiscoveryService.MatchShortcutsToCatalog(catalog, shortcuts);

        Assert.Equal(3, detected.Count);
        Assert.Contains(detected, d => d.ScriptId == "bettergi" && d.InstallDirectory == betterGiDir);
        Assert.Contains(detected, d => d.ScriptId == "m7a" && d.InstallDirectory == m7aDir);
        Assert.Contains(detected, d => d.ScriptId == "okww" && d.InstallDirectory == okwwDir);
        Assert.DoesNotContain(detected, d => d.ScriptId == "maa");
    }

    [Fact]
    public void InstalledAppDiscovery_matches_git_source_checkout_shortcuts()
    {
        var okwwRepo = CreateGitRepoDir(
            "ok-wuthering-waves",
            remoteUrl: "https://github.com/ok-oldking/ok-wuthering-waves",
            mainScript: "main.py",
            pyAppifyYml: "name: \"ok-ww\"\nprofiles:\n  - main_script: \"main.py\"\n");
        var okGf2Fork = CreateGitRepoDir(
            "ok-gf2-fork",
            remoteUrl: "git@github.com:someuser/ok-gf2.git",
            mainScript: "main.py");
        var okEfLocalOnly = CreateGitRepoDir(
            "ok-ef-local",
            remoteUrl: null,
            mainScript: "main.py",
            pyAppifyYml: "name: \"ok-ef\"\nprofiles:\n  - main_script: \"main.py\"\n");
        var unrelatedRepo = CreateGitRepoDir(
            "unrelated-python-app",
            remoteUrl: "https://github.com/someone/unrelated-app.git",
            mainScript: "main.py");
        // Submodule URL mentioning ok-ap must NOT cause a false match when remote doesn't match.
        File.AppendAllText(
            Path.Combine(unrelatedRepo, ".git", "config"),
            "\n[submodule \"ok-ap\"]\n\turl = https://github.com/longer-sausage/ok-ap.git\n");

        var catalog = new[]
        {
            OkGitManifest("okww", "ok-ww.cmd", "ok-oldking/ok-wuthering-waves"),
            OkGitManifest("ok-gf2", "ok-gf2.exe", "ok-oldking/ok-gf2"),
            OkGitManifest("ok-end-field", "ok-ef.exe", "AliceJump/ok-end-field"),
            OkGitManifest("ok-ap", "ok-ap.exe", "longer-sausage/ok-ap"),
        };

        var shortcuts = new[]
        {
            // Typical Desktop shortcut to a git checkout venv pythonw.exe + main.py
            new ShortcutInfo(
                @"C:\Users\me\OneDrive\Desktop\ok-ww (Admin).lnk",
                Path.Combine(okwwRepo, ".venv", "Scripts", "pythonw.exe"),
                okwwRepo,
                Path.Combine(okwwRepo, "main.py")),
            // Shortcut without WorkingDirectory, resolved via .venv\Scripts\pythonw.exe
            new ShortcutInfo(
                @"C:\Users\me\Desktop\ok-gf2.lnk",
                Path.Combine(okGf2Fork, ".venv", "Scripts", "pythonw.exe"),
                null,
                $"-u \"{Path.Combine(okGf2Fork, "main.py")}\""),
            // Shortcut using system pythonw.exe with script path in Arguments and no WorkingDirectory
            new ShortcutInfo(
                @"C:\Users\me\Desktop\ok-ef.lnk",
                @"C:\Python312\pythonw.exe",
                null,
                $"\"{Path.Combine(okEfLocalOnly, "main.py")}\""),
            // Unrelated git repo shortcut must be ignored
            new ShortcutInfo(
                @"C:\Users\me\Desktop\unrelated.lnk",
                Path.Combine(unrelatedRepo, ".venv", "Scripts", "pythonw.exe"),
                unrelatedRepo,
                Path.Combine(unrelatedRepo, "main.py")),
        };

        var detected = InstalledAppDiscoveryService.MatchShortcutsToCatalog(catalog, shortcuts);

        Assert.Equal(3, detected.Count);
        Assert.Contains(detected, d =>
            d.ScriptId == "okww" &&
            d.InstallDirectory == okwwRepo &&
            d.SourceType == DownloadSourceType.GitCheckout);
        Assert.Contains(detected, d =>
            d.ScriptId == "ok-gf2" &&
            d.InstallDirectory == okGf2Fork &&
            d.SourceType == DownloadSourceType.GitCheckout);
        Assert.Contains(detected, d =>
            d.ScriptId == "ok-end-field" &&
            d.InstallDirectory == okEfLocalOnly &&
            d.SourceType == DownloadSourceType.GitCheckout);
        Assert.DoesNotContain(detected, d => d.ScriptId == "ok-ap");
    }

    [Fact]
    public void InstalledAppDiscovery_scans_recursive_and_top_level_locations()
    {
        var desktopDir = Path.Combine(_tempRoot, "Desktop");
        var startMenuSubDir = Path.Combine(_tempRoot, "StartMenu", "Programs", "Games");
        var taskbarDir = Path.Combine(_tempRoot, "TaskBar");
        Directory.CreateDirectory(desktopDir);
        Directory.CreateDirectory(startMenuSubDir);
        Directory.CreateDirectory(taskbarDir);

        var desktopLnk = Path.Combine(desktopDir, "a.lnk");
        var startLnk = Path.Combine(startMenuSubDir, "b.lnk");
        var taskbarLnk = Path.Combine(taskbarDir, "c.lnk");
        File.WriteAllText(desktopLnk, string.Empty);
        File.WriteAllText(startLnk, string.Empty);
        File.WriteAllText(taskbarLnk, string.Empty);

        var resolver = new StubShortcutResolver(new Dictionary<string, ShortcutInfo>(StringComparer.OrdinalIgnoreCase)
        {
            [desktopLnk] = new(desktopLnk, @"D:\a.exe", @"D:\", null),
            [startLnk] = new(startLnk, @"D:\b.exe", @"D:\", null),
            [taskbarLnk] = new(taskbarLnk, @"D:\c.exe", @"D:\", null),
        });

        var service = new InstalledAppDiscoveryService(
            resolver,
            () =>
            [
                new ShortcutSearchLocation(desktopDir, Recursive: false),
                new ShortcutSearchLocation(Path.Combine(_tempRoot, "StartMenu"), Recursive: true),
                new ShortcutSearchLocation(taskbarDir, Recursive: false),
            ]);

        var scanned = service.ScanShortcuts();
        Assert.Equal(3, scanned.Count);
    }

    [Fact]
    public void GameDiscovery_detects_direct_and_launcher_nested_game_executables_from_shortcuts()
    {
        var starRailDir = CreateAppDir("StarRail", "StarRail.exe");
        var wwRoot = Path.Combine(_tempRoot, "Wuthering Waves");
        var wwBin = Path.Combine(wwRoot, "Client", "Binaries", "Win64");
        Directory.CreateDirectory(wwBin);
        File.WriteAllText(Path.Combine(wwRoot, "Wuthering Waves.exe"), string.Empty);
        File.WriteAllText(Path.Combine(wwBin, "Client-Win64-Shipping.exe"), string.Empty);

        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "starrail",
            "client-win64-shipping",
            "yuanshen"
        };
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var shortcuts = new[]
        {
            new ShortcutInfo(@"C:\Desktop\StarRail.lnk", Path.Combine(starRailDir, "StarRail.exe"), starRailDir, null),
            new ShortcutInfo(@"C:\Desktop\WW.lnk", Path.Combine(wwRoot, "Wuthering Waves.exe"), wwRoot, null),
            new ShortcutInfo(@"C:\Desktop\Missing.lnk", Path.Combine(_tempRoot, "Missing", "YuanShen.exe"), null, null),
        };

        GameDiscoveryService.DetectFromShortcuts(wanted, found, shortcuts);

        Assert.Contains("starrail", found);
        Assert.Contains("client-win64-shipping", found);
        Assert.DoesNotContain("yuanshen", found);
    }

    [Fact]
    public void WindowsShortcutResolver_reads_real_lnk_file()
    {
        if (!OperatingSystem.IsWindows()) return;

        var targetExe = Path.Combine(_tempRoot, "TargetApp.exe");
        File.WriteAllText(targetExe, string.Empty);
        var lnkPath = Path.Combine(_tempRoot, "TargetApp.lnk");

        CreateWindowsShortcut(lnkPath, targetExe, _tempRoot, "--headless");

        var resolver = new WindowsShortcutResolver();
        var info = resolver.Resolve(lnkPath);

        Assert.NotNull(info);
        Assert.Equal(targetExe, info!.TargetPath, ignoreCase: true);
        Assert.Equal(_tempRoot, info.WorkingDirectory, ignoreCase: true);
        Assert.Equal("--headless", info.Arguments);
    }

    [Fact]
    public void AppState_CopyFrom_copies_settings_and_projects()
    {
        var source = new AppState
        {
            ThemePreference = "Dark",
            ChildSessionWidth = 2560,
            ChildSessionHeight = 1440,
            ChildSessionMatchPrimary = true,
            AutoCheckAppUpdate = false,
            RunReportEnabled = false,
            RunReportIntervalSeconds = 30,
            RunReportStuckMinutes = 10,
            LastRunVersion = "1.2.3",
            MirrorChyanCdk = "secret-cdk",
            AddedProjectIds = ["okww", "m7a"],
            Scripts = new Dictionary<string, InstalledScriptState>(StringComparer.OrdinalIgnoreCase)
            {
                ["okww"] = new() { ScriptId = "okww", SourceType = DownloadSourceType.Local, LocalDirectory = @"D:\okww" }
            }
        };

        var target = new AppState();
        target.CopyFrom(source);

        Assert.Equal("Dark", target.ThemePreference);
        Assert.Equal(2560, target.ChildSessionWidth);
        Assert.True(target.ChildSessionMatchPrimary);
        Assert.False(target.AutoCheckAppUpdate);
        Assert.Equal("secret-cdk", target.MirrorChyanCdk);
        Assert.Equal(new[] { "okww", "m7a" }, target.AddedProjectIds);
        Assert.Equal(@"D:\okww", target.Scripts["okww"].LocalDirectory);
    }

    private static ScriptManifest OkGitManifest(string id, string exe, string repo) => new()
    {
        Id = id,
        Name = id,
        Executable = exe,
        IsOkScript = true,
        HomepageUrl = $"https://github.com/{repo}",
        Source = new DownloadSource { Type = DownloadSourceType.GitHubRelease, Repo = repo }
    };

    private string CreateGitRepoDir(string name, string? remoteUrl, string mainScript, string? pyAppifyYml = null)
    {
        var dir = Path.Combine(_tempRoot, name);
        var gitDir = Path.Combine(dir, ".git");
        var scriptsDir = Path.Combine(dir, ".venv", "Scripts");
        Directory.CreateDirectory(gitDir);
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(dir, mainScript), "print('ok')\n");
        File.WriteAllText(Path.Combine(scriptsDir, "pythonw.exe"), string.Empty);

        var config = "[core]\n\trepositoryformatversion = 0\n";
        if (!string.IsNullOrWhiteSpace(remoteUrl))
        {
            config += $"[remote \"origin\"]\n\turl = {remoteUrl}\n";
        }
        File.WriteAllText(Path.Combine(gitDir, "config"), config);

        if (pyAppifyYml is not null)
        {
            File.WriteAllText(Path.Combine(dir, GitCheckoutService.PyAppifyYml), pyAppifyYml);
        }

        return dir;
    }

    private string CreateAppDir(string name, params string[] files)
    {
        var dir = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(dir);
        foreach (var file in files)
        {
            File.WriteAllText(Path.Combine(dir, file), string.Empty);
        }
        return dir;
    }

    private sealed class StubShortcutResolver(Dictionary<string, ShortcutInfo> map) : IShortcutResolver
    {
        public ShortcutInfo? Resolve(string lnkPath) => map.TryGetValue(lnkPath, out var info) ? info : null;
    }

    [SupportedOSPlatform("windows")]
    private static void CreateWindowsShortcut(string lnkPath, string targetPath, string workingDir, string arguments)
    {
        var type = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!;
        var obj = Activator.CreateInstance(type)!;
        try
        {
            var link = (IShellLinkWTest)obj;
            link.SetPath(targetPath);
            link.SetWorkingDirectory(workingDir);
            link.SetArguments(arguments);
            ((IPersistFile)obj).Save(lnkPath, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(obj);
        }
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkWTest
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
