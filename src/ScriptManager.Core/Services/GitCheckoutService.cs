using System.Text.RegularExpressions;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>The pyappify.yml profile values a checkout runs and installs with.</summary>
public sealed record PyAppifyProfile(
    string MainScript,
    string Requirements,
    string PipArgs,
    string? RequiresPython,
    bool Admin);

/// <summary>
/// Runs a project from a local git clone and updates it with git and pip, following
/// pyappify's "plain checkout" updater (pyappify/standalone.py, standalone_updater.py):
/// <list type="bullet">
/// <item>refuse to update while tracked files have local changes;</item>
/// <item>on a branch, fast-forward it to its upstream; on a detached version tag, move to the newest release tag;</item>
/// <item>run <c>pip install</c> with the profile's requirements and pip_args when they changed;</item>
/// <item>roll back to the previous commit when the dependency sync fails or is cancelled.</item>
/// </list>
/// Python comes from the checkout's own virtual environment (.venv / venv / env).
/// </summary>
public sealed partial class GitCheckoutService
{
    public const string PyAppifyYml = "pyappify.yml";
    public const string DefaultRequirements = "requirements.txt";
    public const string DefaultMainScript = "main.py";
    private static readonly string[] VenvNames = { ".venv", "venv", "env" };

    private readonly LogHubService _logs;

    public GitCheckoutService(LogHubService logs)
    {
        _logs = logs;
    }

    // ---------------------------------------------------------------- detection

    public static bool IsGitCheckout(string directory)
        => !string.IsNullOrWhiteSpace(directory) && Path.Exists(Path.Combine(directory, ".git"));

    /// <summary>python.exe of the checkout's virtual environment, or null when there is none yet.</summary>
    public static string? FindVenvPython(string checkout)
    {
        foreach (var name in VenvNames)
        {
            var python = Path.Combine(checkout, name, "Scripts", "python.exe");
            if (File.Exists(python))
                return python;
        }
        return null;
    }

    /// <summary>Where the virtual environment's python.exe is, or will be once created.</summary>
    public static string ResolvePythonPath(string checkout)
        => FindVenvPython(checkout) ?? Path.Combine(checkout, ".venv", "Scripts", "python.exe");

    public static PyAppifyProfile ReadProfile(string checkout)
    {
        var yml = Path.Combine(checkout, PyAppifyYml);
        return ParseProfile(File.Exists(yml) ? File.ReadAllText(yml) : null, File.Exists(Path.Combine(checkout, DefaultRequirements)));
    }

    /// <summary>
    /// Reads the first profile of a pyappify.yml (profiles inherit unset keys from the first one,
    /// so the first is what the launcher uses by default). Only the flat keys pyappify uses are read.
    /// </summary>
    public static PyAppifyProfile ParseProfile(string? ymlText, bool hasDefaultRequirements)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(ymlText))
        {
            var inProfiles = false;
            var profileIndex = 0;
            foreach (var raw in ymlText.Split('\n'))
            {
                var line = StripComment(raw.TrimEnd('\r'));
                if (string.IsNullOrWhiteSpace(line)) continue;

                if (!char.IsWhiteSpace(line[0]))
                {
                    inProfiles = line.TrimEnd().Equals("profiles:", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inProfiles) continue;

                var trimmed = line.Trim();
                if (trimmed.StartsWith("- "))
                {
                    profileIndex++;
                    trimmed = trimmed[2..].Trim();
                }
                if (profileIndex != 1) continue;

                var colon = trimmed.IndexOf(':');
                if (colon <= 0) continue;
                var key = trimmed[..colon].Trim();
                var value = Unquote(trimmed[(colon + 1)..].Trim());
                values[key] = value;
            }
        }

        string Get(string key, string fallback)
            => values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

        var requirements = Get("requirements", hasDefaultRequirements ? DefaultRequirements : string.Empty);
        return new PyAppifyProfile(
            MainScript: Get("main_script", DefaultMainScript),
            Requirements: requirements,
            PipArgs: Get("pip_args", string.Empty),
            RequiresPython: values.TryGetValue("requires_python", out var py) && !string.IsNullOrWhiteSpace(py) ? py : null,
            Admin: Get("admin", "false").Equals("true", StringComparison.OrdinalIgnoreCase));
    }

    private static string StripComment(string line)
    {
        var inSingle = false;
        var inDouble = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '#' && !inSingle && !inDouble && (i == 0 || char.IsWhiteSpace(line[i - 1])))
                return line[..i];
        }
        return line;
    }

    private static string Unquote(string value)
        => value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\'')
            ? value[1..^1]
            : value;

    // ---------------------------------------------------------------- versions

    [GeneratedRegex(@"^v?\d+(\.\d+)*$", RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseTagRegex();

    public static bool IsReleaseTag(string tag) => ReleaseTagRegex().IsMatch(tag);

    public static string? NewestReleaseTag(IEnumerable<string> tags)
        => tags.Where(IsReleaseTag)
            .OrderByDescending(t => ParseVersion(t))
            .FirstOrDefault();

    private static Version ParseVersion(string tag)
    {
        var parts = tag.TrimStart('v', 'V').Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToList();
        while (parts.Count < 4) parts.Add(0);
        return new Version(parts[0], parts[1], parts[2], parts[3]);
    }

    /// <summary>The checkout's current version: the release tag at HEAD, else "branch@hash" or the short hash.</summary>
    public async Task<string> GetCurrentVersionAsync(string checkout, CancellationToken ct = default)
    {
        var tags = await GitAsync(checkout, new[] { "tag", "--points-at", "HEAD" }, ct: ct).ConfigureAwait(false);
        var tagAtHead = NewestReleaseTag(SplitLines(tags.StdOut));
        var branch = await CurrentBranchAsync(checkout, ct).ConfigureAwait(false);
        var hash = (await GitCheckedAsync(checkout, new[] { "rev-parse", "--short", "HEAD" }, ct).ConfigureAwait(false)).Trim();

        if (branch is null)
            return tagAtHead ?? hash;
        return tagAtHead is null ? $"{branch}@{hash}" : $"{branch}@{tagAtHead}";
    }

    /// <summary>
    /// Fetches and reports what an update would move to: the upstream of the current branch,
    /// or the newest release tag for a detached checkout.
    /// </summary>
    public async Task<ReleaseInfo> CheckLatestAsync(ScriptManifest manifest, CancellationToken ct = default)
    {
        var checkout = manifest.InstallDirectory;
        EnsureCheckout(checkout);

        _logs.LogInfo(manifest.Id, "git fetch --tags ...", "Git");
        await GitCheckedAsync(checkout, new[] { "fetch", "--tags", "--force", "--prune", "origin" }, ct).ConfigureAwait(false);

        var branch = await CurrentBranchAsync(checkout, ct).ConfigureAwait(false);
        string tag;
        if (branch is not null)
        {
            var upstream = await UpstreamAsync(checkout, ct).ConfigureAwait(false)
                           ?? throw new InvalidOperationException($"分支 {branch} 没有设置上游分支，无法更新。");
            var hash = (await GitCheckedAsync(checkout, new[] { "rev-parse", "--short", upstream }, ct).ConfigureAwait(false)).Trim();
            var tags = await GitAsync(checkout, new[] { "tag", "--points-at", upstream }, ct: ct).ConfigureAwait(false);
            var tagAtUpstream = NewestReleaseTag(SplitLines(tags.StdOut));
            tag = tagAtUpstream is null ? $"{branch}@{hash}" : $"{branch}@{tagAtUpstream}";
        }
        else
        {
            var tags = await GitCheckedAsync(checkout, new[] { "tag", "--list" }, ct).ConfigureAwait(false);
            tag = NewestReleaseTag(SplitLines(tags))
                  ?? throw new InvalidOperationException("仓库中没有版本标签，且当前不在任何分支上，无法确定要更新到的版本。");
        }

        return new ReleaseInfo
        {
            TagName = tag,
            Version = tag,
            Name = tag,
            AssetName = "git",
            AssetDownloadUrl = string.Empty,
            HtmlUrl = manifest.HomepageUrl
        };
    }

    // ---------------------------------------------------------------- update / setup

    /// <summary>
    /// Creates the virtual environment when missing and installs the profile's requirements,
    /// without moving the checkout. Used when the checkout is first added and for "同步依赖".
    /// </summary>
    public async Task SyncDependenciesAsync(
        ScriptManifest manifest,
        IProgress<InstallProgressReport>? progress,
        CancellationToken ct)
    {
        var checkout = manifest.InstallDirectory;
        EnsureCheckout(checkout);
        var profile = ReadProfile(checkout);

        var python = await EnsureVenvAsync(manifest.Id, checkout, profile, progress, ct).ConfigureAwait(false);
        await PipInstallAsync(manifest.Id, checkout, python, profile, progress, ct).ConfigureAwait(false);
        progress?.Report(new InstallProgressReport("完成", 100, Detail: "依赖已同步"));
    }

    /// <summary>Moves the checkout to <paramref name="target"/> (from <see cref="CheckLatestAsync"/>) and syncs dependencies.</summary>
    public async Task UpdateAsync(
        ScriptManifest manifest,
        ReleaseInfo target,
        IProgress<InstallProgressReport>? progress,
        CancellationToken ct)
    {
        var checkout = manifest.InstallDirectory;
        EnsureCheckout(checkout);

        progress?.Report(new InstallProgressReport("检查本地修改", 5));
        var status = await GitCheckedAsync(checkout, new[] { "status", "--porcelain", "--untracked-files=no" }, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(status))
        {
            throw new InvalidOperationException("仓库中已跟踪的文件有本地修改，请先提交或暂存（git stash）后再更新。");
        }

        var oldCommit = (await GitCheckedAsync(checkout, new[] { "rev-parse", "HEAD" }, ct).ConfigureAwait(false)).Trim();
        var branch = await CurrentBranchAsync(checkout, ct).ConfigureAwait(false);
        var oldProfile = ReadProfile(checkout);
        var oldRequirements = ReadRequirementsContent(checkout, oldProfile);

        progress?.Report(new InstallProgressReport("正在更新代码", 20, Detail: target.TagName));
        try
        {
            if (branch is not null)
            {
                _logs.LogInfo(manifest.Id, $"git merge --ff-only（分支 {branch}）", "Git");
                var upstream = await UpstreamAsync(checkout, ct).ConfigureAwait(false)
                               ?? throw new InvalidOperationException($"分支 {branch} 没有设置上游分支，无法更新。");
                await GitCheckedAsync(checkout, new[] { "merge", "--ff-only", upstream }, ct).ConfigureAwait(false);
            }
            else
            {
                _logs.LogInfo(manifest.Id, $"git checkout {target.TagName}", "Git");
                await GitCheckedAsync(checkout, new[] { "checkout", "--quiet", "refs/tags/" + target.TagName }, ct).ConfigureAwait(false);
            }

            if (File.Exists(Path.Combine(checkout, ".gitmodules")))
            {
                progress?.Report(new InstallProgressReport("正在更新子模块", 35));
                await GitCheckedAsync(checkout, new[] { "submodule", "update", "--init", "--recursive" }, ct).ConfigureAwait(false);
            }

            var newProfile = ReadProfile(checkout);
            var newRequirements = ReadRequirementsContent(checkout, newProfile);
            var python = await EnsureVenvAsync(manifest.Id, checkout, newProfile, progress, ct).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(newProfile.Requirements))
            {
                _logs.LogInfo(manifest.Id, "没有配置依赖，跳过 pip。", "Git");
            }
            else if (newProfile.Requirements != oldProfile.Requirements
                     || newProfile.PipArgs != oldProfile.PipArgs
                     || newRequirements != oldRequirements)
            {
                await PipInstallAsync(manifest.Id, checkout, python, newProfile, progress, ct).ConfigureAwait(false);
            }
            else
            {
                _logs.LogInfo(manifest.Id, "依赖未变化，跳过 pip。", "Git");
            }
        }
        catch (Exception ex)
        {
            await RollbackAsync(manifest.Id, checkout, oldCommit, branch).ConfigureAwait(false);
            if (ex is OperationCanceledException) throw;
            throw new InvalidOperationException($"{ex.Message}（已回滚到更新前的版本）", ex);
        }

        progress?.Report(new InstallProgressReport("完成", 100, Detail: $"已更新到 {target.TagName}"));
    }

    private async Task RollbackAsync(string scriptId, string checkout, string oldCommit, string? branch)
    {
        try
        {
            // Uncancellable: leave the checkout where it was.
            var args = branch is not null
                ? new[] { "reset", "--keep", oldCommit }
                : new[] { "checkout", "--quiet", oldCommit };
            await GitCheckedAsync(checkout, args, CancellationToken.None).ConfigureAwait(false);
            _logs.LogWarning(scriptId, $"已回滚到 {oldCommit[..Math.Min(12, oldCommit.Length)]}。", "Git");
        }
        catch (Exception ex)
        {
            _logs.LogError(scriptId, $"回滚失败: {ex.Message}", "Git");
        }
    }

    private async Task<string> EnsureVenvAsync(
        string scriptId,
        string checkout,
        PyAppifyProfile profile,
        IProgress<InstallProgressReport>? progress,
        CancellationToken ct)
    {
        var existing = FindVenvPython(checkout);
        if (existing is not null) return existing;

        progress?.Report(new InstallProgressReport("正在创建虚拟环境", 40, Detail: ".venv"));
        var venv = Path.Combine(checkout, ".venv");

        // Prefer the Windows "py" launcher with the profile's Python version, as pyappify pins it.
        var attempts = new List<(string File, string[] Args)>();
        if (!string.IsNullOrWhiteSpace(profile.RequiresPython))
            attempts.Add(("py", new[] { "-" + profile.RequiresPython, "-m", "venv", venv }));
        attempts.Add(("python", new[] { "-m", "venv", venv }));

        var errors = new List<string>();
        foreach (var (file, args) in attempts)
        {
            try
            {
                _logs.LogInfo(scriptId, $"{file} {string.Join(' ', args)}", "Python");
                var result = await ProcessRunner.RunAsync(file, args, checkout, cancellationToken: ct).ConfigureAwait(false);
                if (result.ExitCode == 0 && FindVenvPython(checkout) is { } python)
                    return python;
                errors.Add($"{file}: {Last(result.CombinedOutput)}");
            }
            catch (InvalidOperationException ex)
            {
                errors.Add(ex.Message);
            }
        }

        var wanted = profile.RequiresPython is null ? "Python" : $"Python {profile.RequiresPython}";
        throw new InvalidOperationException($"无法创建虚拟环境，请先安装 {wanted}，或在仓库中手动创建 .venv。{string.Join("；", errors)}");
    }

    private async Task PipInstallAsync(
        string scriptId,
        string checkout,
        string python,
        PyAppifyProfile profile,
        IProgress<InstallProgressReport>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(profile.Requirements))
        {
            _logs.LogInfo(scriptId, "没有配置依赖，跳过 pip。", "pip");
            return;
        }

        var args = new List<string> { "-m", "pip", "install", "--no-warn-script-location", "--disable-pip-version-check" };
        args.AddRange(profile.PipArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (profile.Requirements.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            var path = Path.Combine(checkout, profile.Requirements);
            if (!File.Exists(path))
                throw new InvalidOperationException($"找不到依赖文件 {path}");
            args.Add("-r");
            args.Add(path);
        }
        else
        {
            args.AddRange(profile.Requirements.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        progress?.Report(new InstallProgressReport("正在安装依赖（pip）", 60, Detail: profile.Requirements));
        _logs.LogInfo(scriptId, $"pip install {string.Join(' ', args.Skip(3))}", "pip");

        var result = await ProcessRunner.RunAsync(
            python, args, checkout,
            onLine: line =>
            {
                _logs.LogInfo(scriptId, line, "pip");
                if (line.StartsWith("Collecting") || line.StartsWith("Downloading") || line.StartsWith("Installing")
                    || line.StartsWith("Successfully") || line.StartsWith("Requirement already"))
                {
                    progress?.Report(new InstallProgressReport("正在安装依赖（pip）", 60, Detail: line.Trim()));
                }
            },
            cancellationToken: ct).ConfigureAwait(false);

        if (result.ExitCode != 0)
            throw new InvalidOperationException($"pip install 失败（退出码 {result.ExitCode}）: {Last(result.StdErr)}");
    }

    private static string? ReadRequirementsContent(string checkout, PyAppifyProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Requirements)) return null;
        var file = profile.Requirements.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            ? profile.Requirements
            : "pyproject.toml";
        var path = Path.Combine(checkout, file);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    // ---------------------------------------------------------------- git plumbing

    private static void EnsureCheckout(string checkout)
    {
        if (!IsGitCheckout(checkout))
            throw new InvalidOperationException($"「{checkout}」不是 git 仓库。");
    }

    private static async Task<string?> CurrentBranchAsync(string checkout, CancellationToken ct)
    {
        var result = await GitAsync(checkout, new[] { "symbolic-ref", "--quiet", "--short", "HEAD" }, ct: ct).ConfigureAwait(false);
        return result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.StdOut) ? result.StdOut.Trim() : null;
    }

    private static async Task<string?> UpstreamAsync(string checkout, CancellationToken ct)
    {
        var result = await GitAsync(checkout, new[] { "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}" }, ct: ct).ConfigureAwait(false);
        return result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.StdOut) ? result.StdOut.Trim() : null;
    }

    private static Task<string> GitCheckedAsync(string checkout, string[] args, CancellationToken ct)
        => GitCli.CheckedAsync(checkout, args, ct);

    private static Task<ProcessResult> GitAsync(string checkout, string[] args, CancellationToken ct = default)
        => GitCli.RunAsync(checkout, args, ct);

    private static IEnumerable<string> SplitLines(string text) => GitCli.SplitLines(text);

    private static string Last(string text) => GitCli.LastLines(text);
}
