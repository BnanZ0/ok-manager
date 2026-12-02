using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Detects whether games referenced by catalog manifests (<see cref="ScriptManifest.GameWindow"/>)
/// are installed on the local Windows system.
/// </summary>
public sealed partial class GameDiscoveryService
{
    private const string UninstallSubKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string AppCompatStorePath = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store";
    private const string MuiCachePath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
    private const string DirectXUserGpuPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const int MaxLauncherSubdirDepth = 3;

    [GeneratedRegex(@"([A-Za-z]:[/\\](?:[^/\\:*?""<>|\r\n]+[/\\])*[^/\\:*?""<>|\r\n]+\.(?:exe|cmd|bat|lnk|msi))(?:,\d+)?", RegexOptions.IgnoreCase)]
    private static partial Regex ExePathRegex();

    /// <summary>
    /// Returns the set of normalized game process names (e.g. "starrail", "yuanshen", "client-win64-shipping")
    /// detected as installed on the system.
    /// </summary>
    public IReadOnlySet<string> DiscoverInstalledGames(
        IReadOnlyList<ScriptManifest> catalog,
        IReadOnlyList<ShortcutInfo>? shortcuts = null,
        CancellationToken cancellationToken = default)
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in catalog)
        {
            var process = GameWindowSpec.NormalizeProcessOrNull(manifest.GameWindow?.Process);
            if (process is not null)
                wanted.Add(process);
        }

        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0 || !OperatingSystem.IsWindows())
            return found;

        // 1. Currently running processes (fastest, catches active games immediately).
        DetectFromRunningProcesses(wanted, found);
        if (found.Count == wanted.Count) return found;

        cancellationToken.ThrowIfCancellationRequested();

        // 2. Windows execution / GPU / MUI caches (fast registry read + File.Exists verification).
        DetectFromWindowsExecutionCaches(wanted, found);
        if (found.Count == wanted.Count) return found;

        cancellationToken.ThrowIfCancellationRequested();

        // 3. Shortcuts already scanned from Desktop / Start Menu / Taskbar.
        if (shortcuts is { Count: > 0 })
        {
            DetectFromShortcuts(wanted, found, shortcuts, cancellationToken);
            if (found.Count == wanted.Count) return found;
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 4. Windows Uninstall registry entries (for installed games that have never been launched yet).
        DetectFromUninstallRegistry(wanted, found, cancellationToken);

        return found;
    }

    private static void DetectFromRunningProcesses(HashSet<string> wanted, HashSet<string> found)
    {
        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    var name = GameWindowSpec.NormalizeProcessOrNull(proc.ProcessName);
                    if (name is not null && wanted.Contains(name))
                        found.Add(name);
                }
                catch
                {
                    // Ignore inaccessible process.
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
            // Ignore process enumeration failures.
        }
    }

    [SupportedOSPlatform("windows")]
    private static void DetectFromWindowsExecutionCaches(HashSet<string> wanted, HashSet<string> found)
    {
        ScanRegistryValueNamesForExecutables(AppCompatStorePath, wanted, found, stripMuiSuffix: false);
        if (found.Count == wanted.Count) return;

        ScanRegistryValueNamesForExecutables(DirectXUserGpuPath, wanted, found, stripMuiSuffix: false);
        if (found.Count == wanted.Count) return;

        ScanRegistryValueNamesForExecutables(MuiCachePath, wanted, found, stripMuiSuffix: true);
    }

    [SupportedOSPlatform("windows")]
    private static void ScanRegistryValueNamesForExecutables(
        string subKeyPath,
        HashSet<string> wanted,
        HashSet<string> found,
        bool stripMuiSuffix)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKeyPath);
            if (key is null) return;

            foreach (var rawName in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(rawName)) continue;
                var candidate = rawName;
                if (stripMuiSuffix)
                {
                    var exeIdx = candidate.IndexOf(".exe.", StringComparison.OrdinalIgnoreCase);
                    if (exeIdx > 0)
                        candidate = candidate[..(exeIdx + 4)];
                }

                if (!candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (candidate.Length < 4 || candidate[1] != ':') continue;

                var normalized = GameWindowSpec.NormalizeProcessOrNull(candidate);
                if (normalized is null || !wanted.Contains(normalized) || found.Contains(normalized))
                    continue;

                if (File.Exists(candidate))
                    found.Add(normalized);
            }
        }
        catch
        {
            // Ignore registry access failures.
        }
    }

    public static void DetectFromShortcuts(
        HashSet<string> wanted,
        HashSet<string> found,
        IReadOnlyList<ShortcutInfo> shortcuts,
        CancellationToken cancellationToken = default)
    {
        var searchedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var shortcut in shortcuts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (found.Count == wanted.Count) return;

            if (!string.IsNullOrWhiteSpace(shortcut.TargetPath))
            {
                var targetNorm = GameWindowSpec.NormalizeProcessOrNull(shortcut.TargetPath);
                if (targetNorm is not null && wanted.Contains(targetNorm) && !found.Contains(targetNorm) &&
                    File.Exists(shortcut.TargetPath))
                {
                    found.Add(targetNorm);
                    if (found.Count == wanted.Count) return;
                }

                var targetDir = Path.GetDirectoryName(shortcut.TargetPath);
                if (!string.IsNullOrWhiteSpace(targetDir) && searchedDirs.Add(targetDir))
                {
                    SearchDirectoryShallow(targetDir, wanted, found, MaxLauncherSubdirDepth, cancellationToken);
                }
            }

            if (!string.IsNullOrWhiteSpace(shortcut.WorkingDirectory) && searchedDirs.Add(shortcut.WorkingDirectory))
            {
                SearchDirectoryShallow(shortcut.WorkingDirectory, wanted, found, MaxLauncherSubdirDepth, cancellationToken);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void DetectFromUninstallRegistry(
        HashSet<string> wanted,
        HashSet<string> found,
        CancellationToken cancellationToken)
    {
        var searchedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scopes = new (RegistryHive Hive, RegistryView View)[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Registry64),
            (RegistryHive.CurrentUser, RegistryView.Registry32),
        };

        foreach (var (hive, view) in scopes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (found.Count == wanted.Count) return;

            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstallKey = baseKey.OpenSubKey(UninstallSubKeyPath);
                if (uninstallKey is null) continue;

                foreach (var subKeyName in uninstallKey.GetSubKeyNames())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (found.Count == wanted.Count) return;

                    try
                    {
                        using var entry = uninstallKey.OpenSubKey(subKeyName);
                        if (entry is null) continue;

                        foreach (var dir in ExtractCandidateDirectories(entry))
                        {
                            if (!searchedDirs.Add(dir)) continue;
                            SearchDirectoryShallow(dir, wanted, found, MaxLauncherSubdirDepth, cancellationToken);
                            if (found.Count == wanted.Count) return;
                        }
                    }
                    catch
                    {
                        // Ignore unreadable subkey.
                    }
                }
            }
            catch
            {
                // Ignore inaccessible hive.
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> ExtractCandidateDirectories(RegistryKey entry)
    {
        var installLocation = entry.GetValue("InstallLocation") as string;
        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            var trimmed = installLocation.Trim().Trim('"');
            if (Directory.Exists(trimmed))
                yield return trimmed;
        }

        foreach (var valueName in new[] { "DisplayIcon", "UninstallString" })
        {
            var raw = entry.GetValue(valueName) as string;
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var match = ExePathRegex().Match(raw);
            if (!match.Success) continue;

            var dir = Path.GetDirectoryName(match.Groups[1].Value);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                yield return dir;
        }
    }

    public static void SearchDirectoryShallow(
        string rootDir,
        HashSet<string> wanted,
        HashSet<string> found,
        int maxDepth,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
            return;

        string fullRoot;
        try { fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return; }

        if (IsTooBroadToScan(fullRoot))
            return;

        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((fullRoot, 0));

        while (queue.Count > 0 && found.Count < wanted.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (dir, depth) = queue.Dequeue();

            foreach (var process in wanted)
            {
                if (found.Contains(process)) continue;
                try
                {
                    if (File.Exists(Path.Combine(dir, process + ".exe")))
                        found.Add(process);
                }
                catch
                {
                    // Ignore invalid path.
                }
            }

            if (depth >= maxDepth || found.Count == wanted.Count)
                continue;

            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (string.IsNullOrEmpty(name) || name.StartsWith('.')) continue;
                    queue.Enqueue((sub, depth + 1));
                }
            }
            catch
            {
                // Ignore inaccessible subdirectories.
            }
        }
    }

    private static bool IsTooBroadToScan(string fullPath)
    {
        // Never recursively walk drive roots or top-level OS/Program Files folders.
        var root = Path.GetPathRoot(fullPath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase))
            return true;

        var specialFolders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };

        foreach (var special in specialFolders)
        {
            if (string.IsNullOrWhiteSpace(special)) continue;
            var trimmed = special.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(fullPath, trimmed, StringComparison.OrdinalIgnoreCase))
                return true;
            // Also skip anything under C:\Windows.
            if (special == specialFolders[0] &&
                fullPath.StartsWith(trimmed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}

/// <summary>
/// Orders available catalog projects in the "Add Project" picker:
/// 1. Projects whose game is detected on the system and does not yet have an installed app (top)
/// 2. Projects whose game is not detected / unspecified and does not yet have an installed app (middle)
/// 3. Projects whose game already has an installed app (end)
/// Within each tier, the original catalog order is preserved.
/// </summary>
public static class CatalogProjectOrdering
{
    public sealed record OrderedCatalogProject(
        ScriptManifest Manifest,
        bool IsGameDetected,
        bool GameAlreadyHasApp);

    public static IReadOnlyList<OrderedCatalogProject> Order(
        IReadOnlyList<ScriptManifest> availableManifests,
        IReadOnlySet<string> detectedGameProcesses,
        IReadOnlySet<string> gamesWithInstalledApp)
    {
        return availableManifests
            .Select((manifest, index) =>
            {
                var gameKey = GameWindowSpec.NormalizeProcessOrNull(manifest.GameWindow?.Process);
                var hasApp = gameKey is not null && gamesWithInstalledApp.Contains(gameKey);
                var detected = gameKey is not null && detectedGameProcesses.Contains(gameKey);
                var tier = hasApp ? 2 : detected ? 0 : 1;
                return (Entry: new OrderedCatalogProject(manifest, detected, hasApp), Tier: tier, Index: index);
            })
            .OrderBy(x => x.Tier)
            .ThenBy(x => x.Index)
            .Select(x => x.Entry)
            .ToList();
    }
}
