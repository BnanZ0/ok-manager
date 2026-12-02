using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed record ShortcutInfo(
    string ShortcutPath,
    string? TargetPath,
    string? WorkingDirectory,
    string? Arguments);

public sealed record ShortcutSearchLocation(string DirectoryPath, bool Recursive);

public sealed record DetectedInstalledApp(
    string ScriptId,
    string InstallDirectory,
    string ShortcutPath,
    DownloadSourceType SourceType = DownloadSourceType.Local);

public interface IShortcutResolver
{
    ShortcutInfo? Resolve(string lnkPath);
}

/// <summary>
/// Resolves Windows .lnk shortcut files via Shell COM (IShellLinkW + IPersistFile).
/// </summary>
public sealed class WindowsShortcutResolver : IShortcutResolver
{
    private const uint StgmRead = 0x00000000;
    private const uint SlgpRawPath = 0x00000004;
    private const int MaxPathChars = 1024;
    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");

    public ShortcutInfo? Resolve(string lnkPath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(lnkPath) || !File.Exists(lnkPath))
            return null;

        return ResolveWindows(lnkPath);
    }

    [SupportedOSPlatform("windows")]
    private static ShortcutInfo? ResolveWindows(string lnkPath)
    {
        object? comObj = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidShellLink);
            if (type is null) return null;

            comObj = Activator.CreateInstance(type);
            if (comObj is not IShellLinkW link || comObj is not IPersistFile persistFile)
                return null;

            persistFile.Load(lnkPath, (int)StgmRead);

            var targetBuf = new StringBuilder(MaxPathChars);
            link.GetPath(targetBuf, targetBuf.Capacity, IntPtr.Zero, SlgpRawPath);
            var target = NormalizeExpandedPath(targetBuf.ToString());
            if (string.IsNullOrEmpty(target))
            {
                targetBuf.Clear();
                link.GetPath(targetBuf, targetBuf.Capacity, IntPtr.Zero, 0);
                target = NormalizeExpandedPath(targetBuf.ToString());
            }

            var workDirBuf = new StringBuilder(MaxPathChars);
            link.GetWorkingDirectory(workDirBuf, workDirBuf.Capacity);
            var workingDir = NormalizeExpandedPath(workDirBuf.ToString());

            var argsBuf = new StringBuilder(MaxPathChars);
            link.GetArguments(argsBuf, argsBuf.Capacity);
            var arguments = argsBuf.Length > 0 ? argsBuf.ToString().Trim() : null;

            if (string.IsNullOrEmpty(target) && string.IsNullOrEmpty(workingDir))
                return null;

            return new ShortcutInfo(lnkPath, target, workingDir, arguments);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (comObj is not null && Marshal.IsComObject(comObj))
            {
                try { Marshal.FinalReleaseComObject(comObj); } catch { }
            }
        }
    }

    private static string? NormalizeExpandedPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var expanded = Environment.ExpandEnvironmentVariables(raw.Trim());
        return string.IsNullOrWhiteSpace(expanded) ? null : expanded;
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}

/// <summary>
/// Scans Start Menu, Desktop, and Pinned Taskbar shortcuts to detect catalog apps that are already
/// installed on the machine.
/// </summary>
public sealed class InstalledAppDiscoveryService
{
    private readonly IShortcutResolver _resolver;
    private readonly Func<IReadOnlyList<ShortcutSearchLocation>> _locationsProvider;

    public InstalledAppDiscoveryService(
        IShortcutResolver? resolver = null,
        Func<IReadOnlyList<ShortcutSearchLocation>>? locationsProvider = null)
    {
        _resolver = resolver ?? new WindowsShortcutResolver();
        _locationsProvider = locationsProvider ?? GetDefaultLocations;
    }

    public static IReadOnlyList<ShortcutSearchLocation> GetDefaultLocations()
    {
        var locations = new List<ShortcutSearchLocation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path, bool recursive)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path);
                if (seen.Add(full) && Directory.Exists(full))
                    locations.Add(new ShortcutSearchLocation(full, recursive));
            }
            catch
            {
                // Ignore invalid or inaccessible paths.
            }
        }

        // Pinned taskbar shortcuts
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            Add(Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"), recursive: false);
        }

        // Desktop (current user + public)
        Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), recursive: false);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), recursive: false);

        // Start Menu (current user + all users)
        Add(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), recursive: true);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), recursive: true);

        return locations;
    }

    /// <summary>Enumerates and resolves all .lnk shortcuts from Desktop, Start Menu, and Pinned Taskbar.</summary>
    public IReadOnlyList<ShortcutInfo> ScanShortcuts(CancellationToken cancellationToken = default)
    {
        var results = new List<ShortcutInfo>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var location in _locationsProvider())
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var lnkPath in EnumerateLnkFilesSafe(location.DirectoryPath, location.Recursive, cancellationToken))
            {
                if (!seenFiles.Add(lnkPath)) continue;
                var resolved = _resolver.Resolve(lnkPath);
                if (resolved is not null)
                    results.Add(resolved);
            }
        }

        return results;
    }

    /// <summary>Matches resolved shortcuts against catalog manifests and returns detected local installs.</summary>
    public IReadOnlyList<DetectedInstalledApp> DiscoverApps(
        IReadOnlyList<ScriptManifest> catalog,
        IReadOnlyList<ShortcutInfo>? shortcuts = null,
        CancellationToken cancellationToken = default)
    {
        if (catalog.Count == 0) return Array.Empty<DetectedInstalledApp>();

        var resolvedShortcuts = shortcuts ?? ScanShortcuts(cancellationToken);
        if (resolvedShortcuts.Count == 0) return Array.Empty<DetectedInstalledApp>();

        return MatchShortcutsToCatalog(catalog, resolvedShortcuts);
    }

    public static IReadOnlyList<DetectedInstalledApp> MatchShortcutsToCatalog(
        IReadOnlyList<ScriptManifest> catalog,
        IReadOnlyList<ShortcutInfo> shortcuts)
    {
        var detected = new List<DetectedInstalledApp>();
        var matchedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var manifest in catalog)
        {
            if (matchedIds.Contains(manifest.Id)) continue;

            var exeNames = GetManifestExecutableNames(manifest);
            if (exeNames.Count == 0 && !manifest.IsOkScript) continue;

            foreach (var shortcut in shortcuts)
            {
                if (exeNames.Count > 0)
                {
                    var installDir = TryMatchShortcut(manifest, exeNames, shortcut);
                    if (installDir is not null)
                    {
                        matchedIds.Add(manifest.Id);
                        detected.Add(new DetectedInstalledApp(manifest.Id, installDir, shortcut.ShortcutPath, DownloadSourceType.Local));
                        break;
                    }
                }

                if (manifest.IsOkScript)
                {
                    var gitCheckoutDir = TryMatchGitCheckoutShortcut(manifest, shortcut);
                    if (gitCheckoutDir is not null)
                    {
                        matchedIds.Add(manifest.Id);
                        detected.Add(new DetectedInstalledApp(manifest.Id, gitCheckoutDir, shortcut.ShortcutPath, DownloadSourceType.GitCheckout));
                        break;
                    }
                }
            }
        }

        return detected;
    }

    private static string? TryMatchGitCheckoutShortcut(ScriptManifest manifest, ShortcutInfo shortcut)
    {
        foreach (var candidateDir in GetGitCandidateDirectories(shortcut))
        {
            if (ManifestService.ValidateGitCheckout(candidateDir) is not null)
                continue;

            if (DoesGitCheckoutMatchManifest(candidateDir, manifest))
                return Path.GetFullPath(candidateDir);
        }

        return null;
    }

    private static IEnumerable<string> GetGitCandidateDirectories(ShortcutInfo shortcut)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool TryAccept(string? dir, out string fullDir)
        {
            fullDir = string.Empty;
            if (string.IsNullOrWhiteSpace(dir)) return false;
            try
            {
                var candidate = Path.GetFullPath(dir.Trim());
                if (Directory.Exists(candidate) && seen.Add(candidate))
                {
                    fullDir = candidate;
                    return true;
                }
            }
            catch
            {
                // Ignore malformed paths.
            }
            return false;
        }

        if (TryAccept(shortcut.WorkingDirectory, out var workDir))
            yield return workDir;

        if (!string.IsNullOrWhiteSpace(shortcut.TargetPath))
        {
            var targetDir = Path.GetDirectoryName(shortcut.TargetPath);
            // Shortcuts to a venv interpreter look like <repo>\.venv\Scripts\pythonw.exe.
            if (!string.IsNullOrWhiteSpace(targetDir) &&
                string.Equals(Path.GetFileName(targetDir), "Scripts", StringComparison.OrdinalIgnoreCase))
            {
                var venvDir = Path.GetDirectoryName(targetDir);
                var repoDir = string.IsNullOrWhiteSpace(venvDir) ? null : Path.GetDirectoryName(venvDir);
                if (TryAccept(repoDir, out var resolvedRepo))
                    yield return resolvedRepo;
            }

            if (TryAccept(targetDir, out var resolvedTargetDir))
                yield return resolvedTargetDir;
        }

        foreach (var scriptDir in ExtractPythonScriptDirectories(shortcut.Arguments, shortcut.WorkingDirectory))
        {
            if (TryAccept(scriptDir, out var resolvedScriptDir))
                yield return resolvedScriptDir;
        }
    }

    private static IEnumerable<string> ExtractPythonScriptDirectories(string? arguments, string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(arguments)) yield break;

        foreach (var token in TokenizeArguments(arguments))
        {
            if (!token.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
                continue;

            string? fullPath = null;
            try
            {
                if (Path.IsPathRooted(token))
                    fullPath = Path.GetFullPath(token);
                else if (!string.IsNullOrWhiteSpace(workingDirectory))
                    fullPath = Path.GetFullPath(Path.Combine(workingDirectory, token));
            }
            catch
            {
                continue;
            }

            var dir = string.IsNullOrWhiteSpace(fullPath) ? null : Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(dir))
                yield return dir;
        }
    }

    private static IEnumerable<string> TokenizeArguments(string arguments)
    {
        var i = 0;
        var length = arguments.Length;
        while (i < length)
        {
            while (i < length && char.IsWhiteSpace(arguments[i])) i++;
            if (i >= length) yield break;

            var quote = arguments[i] is '"' or '\'' ? arguments[i++] : '\0';
            var start = i;
            if (quote != '\0')
            {
                while (i < length && arguments[i] != quote) i++;
                yield return arguments[start..i];
                if (i < length) i++;
            }
            else
            {
                while (i < length && !char.IsWhiteSpace(arguments[i])) i++;
                yield return arguments[start..i];
            }
        }
    }

    private static bool DoesGitCheckoutMatchManifest(string checkoutDir, ScriptManifest manifest)
    {
        var (expectedSlugs, expectedRepoNames) = GetManifestRepoIdentifiers(manifest);

        if (expectedSlugs.Count > 0 || expectedRepoNames.Count > 0)
        {
            foreach (var remoteUrl in ReadGitRemoteUrls(checkoutDir))
            {
                if (!TryExtractRepoSlug(remoteUrl, out var fullSlug, out var repoName))
                    continue;

                if (expectedSlugs.Contains(fullSlug) || expectedRepoNames.Contains(repoName))
                    return true;
            }
        }

        // Fallback for local-only git clones with no matching remote: match pyappify.yml top-level name.
        var pyAppifyName = ReadPyAppifyName(checkoutDir);
        if (!string.IsNullOrWhiteSpace(pyAppifyName))
        {
            if (string.Equals(pyAppifyName, manifest.Id, StringComparison.OrdinalIgnoreCase))
                return true;

            if (!string.IsNullOrWhiteSpace(manifest.Executable))
            {
                var exeBaseName = Path.GetFileNameWithoutExtension(manifest.Executable.Trim());
                if (!string.IsNullOrWhiteSpace(exeBaseName) &&
                    string.Equals(pyAppifyName, exeBaseName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static (HashSet<string> FullSlugs, HashSet<string> RepoNames) GetManifestRepoIdentifiers(ScriptManifest manifest)
    {
        var slugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var repoNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddFromUrlOrSlug(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (TryExtractRepoSlug(value, out var fullSlug, out var repoName))
            {
                slugs.Add(fullSlug);
                repoNames.Add(repoName);
            }
        }

        foreach (var source in manifest.GetDownloadSources())
        {
            if (source.Type == DownloadSourceType.GitHubRelease)
                AddFromUrlOrSlug(source.Repo);
        }

        AddFromUrlOrSlug(manifest.HomepageUrl);
        return (slugs, repoNames);
    }

    private static IReadOnlyList<string> ReadGitRemoteUrls(string checkoutDir)
    {
        var configPath = ResolveGitConfigPath(checkoutDir);
        if (configPath is null || !File.Exists(configPath))
            return Array.Empty<string>();

        var urls = new List<string>();
        try
        {
            var inRemoteSection = false;
            foreach (var rawLine in File.ReadLines(configPath))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] is '#' or ';')
                    continue;

                if (line[0] == '[')
                {
                    inRemoteSection = line.StartsWith("[remote ", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inRemoteSection) continue;

                var eq = line.IndexOf('=');
                if (eq <= 0) continue;

                var key = line[..eq].Trim();
                if (!string.Equals(key, "url", StringComparison.OrdinalIgnoreCase))
                    continue;

                var value = line[(eq + 1)..].Trim();
                if (!string.IsNullOrWhiteSpace(value))
                    urls.Add(value);
            }
        }
        catch
        {
            // Ignore unreadable git config files.
        }

        return urls;
    }

    private static string? ResolveGitConfigPath(string checkoutDir)
    {
        var dotGit = Path.Combine(checkoutDir, ".git");
        if (Directory.Exists(dotGit))
            return Path.Combine(dotGit, "config");

        if (!File.Exists(dotGit))
            return null;

        try
        {
            // Worktrees and submodules store a "gitdir: <path>" pointer in .git.
            var firstLine = File.ReadLines(dotGit).FirstOrDefault()?.Trim();
            if (firstLine is null || !firstLine.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                return null;

            var rawGitDir = firstLine["gitdir:".Length..].Trim();
            if (string.IsNullOrWhiteSpace(rawGitDir))
                return null;

            var gitDir = Path.IsPathRooted(rawGitDir)
                ? rawGitDir
                : Path.GetFullPath(Path.Combine(checkoutDir, rawGitDir));

            var commonDirFile = Path.Combine(gitDir, "commondir");
            if (File.Exists(commonDirFile))
            {
                var rawCommon = File.ReadAllText(commonDirFile).Trim();
                if (!string.IsNullOrWhiteSpace(rawCommon))
                {
                    var commonDir = Path.IsPathRooted(rawCommon)
                        ? rawCommon
                        : Path.GetFullPath(Path.Combine(gitDir, rawCommon));
                    var commonConfig = Path.Combine(commonDir, "config");
                    if (File.Exists(commonConfig))
                        return commonConfig;
                }
            }

            return Path.Combine(gitDir, "config");
        }
        catch
        {
            return null;
        }
    }

    private static bool TryExtractRepoSlug(string rawUrlOrSlug, out string fullSlug, out string repoName)
    {
        fullSlug = string.Empty;
        repoName = string.Empty;

        var value = rawUrlOrSlug.Trim();
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var queryOrHash = value.IndexOfAny(['?', '#']);
        if (queryOrHash >= 0)
            value = value[..queryOrHash];

        value = value.TrimEnd('/', '\\');
        if (value.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            value = value[..^4];

        // Normalize SCP-style SSH URLs (e.g. git@github.com:owner/repo).
        if (!value.Contains("://", StringComparison.Ordinal))
        {
            var at = value.IndexOf('@');
            var colon = at >= 0 ? value.IndexOf(':', at + 1) : -1;
            if (colon > 0)
                value = value[(colon + 1)..];
        }
        else if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            value = uri.AbsolutePath;
        }

        var segments = value.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
            return false;

        var owner = segments[^2];
        var repo = segments[^1];
        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo))
            return false;

        fullSlug = $"{owner}/{repo}";
        repoName = repo;
        return true;
    }

    private static string? ReadPyAppifyName(string checkoutDir)
    {
        var ymlPath = Path.Combine(checkoutDir, GitCheckoutService.PyAppifyYml);
        if (!File.Exists(ymlPath))
            return null;

        try
        {
            foreach (var rawLine in File.ReadLines(ymlPath))
            {
                if (rawLine.Length == 0 || char.IsWhiteSpace(rawLine[0]))
                    continue;

                var line = rawLine.Trim();
                if (!line.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
                    continue;

                var value = line["name:".Length..].Trim();
                var commentIdx = value.IndexOf(" #", StringComparison.Ordinal);
                if (commentIdx >= 0)
                    value = value[..commentIdx].Trim();

                if (value.Length >= 2 &&
                    ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
                {
                    value = value[1..^1];
                }

                return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
        }
        catch
        {
            // Ignore unreadable pyappify.yml files.
        }

        return null;
    }

    private static string? TryMatchShortcut(
        ScriptManifest manifest,
        IReadOnlyList<string> exeNames,
        ShortcutInfo shortcut)
    {
        var targetFileName = string.IsNullOrWhiteSpace(shortcut.TargetPath)
            ? null
            : Path.GetFileName(shortcut.TargetPath);

        var targetMatchesExe = targetFileName is not null &&
            exeNames.Any(name => string.Equals(name, targetFileName, StringComparison.OrdinalIgnoreCase));

        var argsMentionExe = !string.IsNullOrWhiteSpace(shortcut.Arguments) &&
            exeNames.Any(name => shortcut.Arguments.Contains(name, StringComparison.OrdinalIgnoreCase));

        // 1. If the shortcut target itself matches the manifest executable (or queue executable),
        //    validate the target's folder (or its direct subfolder) via ManifestService.
        if (targetMatchesExe && !string.IsNullOrWhiteSpace(shortcut.TargetPath))
        {
            var targetDir = Path.GetDirectoryName(shortcut.TargetPath);
            if (!string.IsNullOrWhiteSpace(targetDir))
            {
                var matched = ManifestService.FindLocalInstallDirectory(manifest, targetDir);
                if (matched is not null) return matched;
            }
        }

        // 2. If the shortcut runs a wrapper (e.g. cmd.exe /c ok-ww.cmd) or sets a working directory
        //    pointing to the project's install folder, check WorkingDirectory directly.
        if (!string.IsNullOrWhiteSpace(shortcut.WorkingDirectory) &&
            (targetMatchesExe || argsMentionExe ||
             manifest.GetExecutableCandidates().Any(exe => File.Exists(Path.Combine(shortcut.WorkingDirectory, exe)))))
        {
            var matched = ManifestService.FindLocalInstallDirectory(manifest, shortcut.WorkingDirectory);
            if (matched is not null) return matched;
        }

        return null;
    }

    private static IReadOnlyList<string> GetManifestExecutableNames(ScriptManifest manifest)
    {
        var names = new List<string>(2 + manifest.AlternateExecutables.Count);
        foreach (var candidate in manifest.GetExecutableCandidates())
        {
            var fileName = Path.GetFileName(candidate.Trim());
            if (!string.IsNullOrWhiteSpace(fileName) &&
                !names.Contains(fileName, StringComparer.OrdinalIgnoreCase))
            {
                names.Add(fileName);
            }
        }

        if (!string.IsNullOrWhiteSpace(manifest.QueueExecutable))
        {
            var queueFileName = Path.GetFileName(manifest.QueueExecutable.Trim());
            if (!string.IsNullOrWhiteSpace(queueFileName) &&
                !names.Contains(queueFileName, StringComparer.OrdinalIgnoreCase))
            {
                names.Add(queueFileName);
            }
        }

        return names;
    }

    private static IEnumerable<string> EnumerateLnkFilesSafe(
        string directory,
        bool recursive,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory)) yield break;

        var pending = new Stack<string>();
        pending.Push(directory);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current, "*.lnk", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
            }

            if (!recursive) continue;

            try
            {
                foreach (var sub in Directory.EnumerateDirectories(current))
                {
                    pending.Push(sub);
                }
            }
            catch
            {
                // Ignore inaccessible subdirectories.
            }
        }
    }
}
