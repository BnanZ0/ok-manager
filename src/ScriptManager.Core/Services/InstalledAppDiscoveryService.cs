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
    string ShortcutPath);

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
            if (exeNames.Count == 0) continue;

            foreach (var shortcut in shortcuts)
            {
                var installDir = TryMatchShortcut(manifest, exeNames, shortcut);
                if (installDir is null) continue;

                matchedIds.Add(manifest.Id);
                detected.Add(new DetectedInstalledApp(manifest.Id, installDir, shortcut.ShortcutPath));
                break;
            }
        }

        return detected;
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
            (targetMatchesExe || argsMentionExe || File.Exists(Path.Combine(shortcut.WorkingDirectory, manifest.Executable))))
        {
            var matched = ManifestService.FindLocalInstallDirectory(manifest, shortcut.WorkingDirectory);
            if (matched is not null) return matched;
        }

        return null;
    }

    private static IReadOnlyList<string> GetManifestExecutableNames(ScriptManifest manifest)
    {
        var names = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(manifest.Executable))
        {
            var fileName = Path.GetFileName(manifest.Executable.Trim());
            if (!string.IsNullOrWhiteSpace(fileName)) names.Add(fileName);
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
