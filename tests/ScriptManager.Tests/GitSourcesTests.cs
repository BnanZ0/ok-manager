using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class GitSourcesTests : IDisposable
{
    private readonly string _tempRoot;

    public GitSourcesTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void ParseProfile_ReadsFirstProfile_IgnoringCommentsAndOtherProfiles()
    {
        const string yml = """
            name: "ok-ww"
            uac: true
            profiles:
              - name: "China"
                git_url: "https://cnb.cool/ok-oldking/ok-ww-update2.git"
                main_script: "main.py"   # the entry point
                requires_python: "3.12"
                requirements: "requirements.txt"
                pip_args: "--no-deps"
                admin: true
              - name: "Global"
                main_script: "other.py"
            """;

        var profile = GitCheckoutService.ParseProfile(yml, hasDefaultRequirements: false);

        Assert.Equal("main.py", profile.MainScript);
        Assert.Equal("requirements.txt", profile.Requirements);
        Assert.Equal("--no-deps", profile.PipArgs);
        Assert.Equal("3.12", profile.RequiresPython);
        Assert.True(profile.Admin);
    }

    [Fact]
    public void ParseProfile_DefaultsWithoutPyAppifyYml()
    {
        var withReqs = GitCheckoutService.ParseProfile(null, hasDefaultRequirements: true);
        var without = GitCheckoutService.ParseProfile(null, hasDefaultRequirements: false);

        Assert.Equal("main.py", withReqs.MainScript);
        Assert.Equal("requirements.txt", withReqs.Requirements);
        Assert.Equal(string.Empty, without.Requirements);
        Assert.Null(without.RequiresPython);
    }

    [Fact]
    public void NewestReleaseTag_IgnoresPrereleasesAndSortsNumerically()
    {
        var tags = new[] { "v3.8.9", "v3.8.18", "v3.8.19-beta.1", "v3.8.2", "nightly", "v3.10.0-rc" };
        Assert.Equal("v3.8.18", GitCheckoutService.NewestReleaseTag(tags));
        Assert.Null(GitCheckoutService.NewestReleaseTag(new[] { "latest", "v1.0-beta" }));
    }

    [Fact]
    public void ValidateGitCheckout_RequiresGitAndMainScript()
    {
        var notGit = Directory.CreateDirectory(Path.Combine(_tempRoot, "plain")).FullName;
        var noMain = Directory.CreateDirectory(Path.Combine(_tempRoot, "nomain", ".git")).Parent!.FullName;
        var good = Directory.CreateDirectory(Path.Combine(_tempRoot, "good", ".git")).Parent!.FullName;
        File.WriteAllText(Path.Combine(good, "main.py"), "");

        Assert.NotNull(ManifestService.ValidateGitCheckout(notGit));
        Assert.NotNull(ManifestService.ValidateGitCheckout(noMain));
        Assert.Null(ManifestService.ValidateGitCheckout(good));
    }

    [Fact]
    public void EffectiveManifest_GitCheckout_RunsMainScriptWithVenvPython()
    {
        var checkout = Directory.CreateDirectory(Path.Combine(_tempRoot, "clone", ".git")).Parent!.FullName;
        File.WriteAllText(Path.Combine(checkout, GitCheckoutService.PyAppifyYml),
            "profiles:\n  - name: a\n    main_script: \"app.py\"\n");
        var catalog = new ScriptManifest { Id = "okww", Name = "OK-WW", Executable = "ok-ww.cmd", InstallDirectory = "installed/okww" };

        var effective = ManifestService.CreateEffectiveManifest(catalog, DownloadSourceType.GitCheckout, checkout);

        Assert.Equal(DownloadSourceType.GitCheckout, effective.Source.Type);
        Assert.Equal(checkout, effective.InstallDirectory);
        Assert.Equal(Path.Combine(checkout, ".venv", "Scripts", "python.exe"), effective.Executable);
        Assert.Equal("-X utf8 -u \"app.py\"", effective.Arguments);
        Assert.Equal("ok-ww.cmd", catalog.Executable);
    }

    [Fact]
    public void PyAppify_FindsAppAndInheritsProfileKeysFromFirst()
    {
        var appDir = Path.Combine(_tempRoot, "install", "data", "apps", "ok-ww");
        Directory.CreateDirectory(Path.Combine(appDir, "working"));
        File.WriteAllText(Path.Combine(appDir, "app.json"), """
            {
              "current_version": "v3.8.17",
              "current_profile": "Global",
              "profiles": [
                { "name": "China", "git_url": "https://cnb.cool/x.git", "requirements": "requirements.txt", "pip_args": "--no-deps" },
                { "name": "Global", "git_url": "https://github.com/x.git", "requirements": "", "pip_args": "" }
              ]
            }
            """);

        var app = PyAppifyUpdateService.FindApp(Path.Combine(_tempRoot, "install"));
        Assert.NotNull(app);
        Assert.Equal("ok-ww", app!.Name);

        var info = PyAppifyUpdateService.ReadAppJson(app);
        Assert.Equal("v3.8.17", info.CurrentVersion);
        Assert.Equal("Global", info.Profile.Name);
        Assert.Equal("https://github.com/x.git", info.Profile.GitUrl);
        Assert.Equal("requirements.txt", info.Profile.Requirements);
        Assert.Equal("--no-deps", info.Profile.PipArgs);
    }

    [Fact]
    public void PyAppify_NoAppInPlainInstall()
    {
        Assert.Null(PyAppifyUpdateService.FindApp(_tempRoot));
    }

    [Fact]
    public void Manifest_CannotListGitCheckoutAsDownloadSource()
    {
        Assert.NotNull(ManifestService.ValidateSource(new DownloadSource { Type = DownloadSourceType.GitCheckout }));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
