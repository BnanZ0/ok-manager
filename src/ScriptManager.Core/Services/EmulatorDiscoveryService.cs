using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Auto-discovers installed Android emulators from Windows Uninstall registry entries,
/// following the discovery strategy from AUTO-MAS (registry_uninstall + side-exe resolution).
/// </summary>
public sealed partial class EmulatorDiscoveryService
{
    private const string UninstallSubKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private sealed record EmulatorBrandDefinition(
        EmulatorType Type,
        string BrandName,
        string[] Executables,
        string[] RegistryDisplayKeywords,
        int MaxParentLevels);

    private static readonly EmulatorBrandDefinition[] Brands =
    [
        new(
            EmulatorType.MuMu,
            "MuMu模拟器",
            ["MuMuManager.exe", "MuMuPlayer.exe"],
            ["MuMu Player", "MuMuPlayer", "Netease MuMu", "MuMu模拟器", "YXArkNights", "YXReverse1999"],
            2),
        new(
            EmulatorType.LDPlayer,
            "雷电模拟器",
            ["ldconsole.exe", "dnconsole.exe", "LDPlayer.exe", "dnplayer.exe"],
            ["LDPlayer", "雷电模拟器", "leidian", "XuanZhi LDPlayer"],
            2),
        new(
            EmulatorType.Nox,
            "夜神模拟器",
            ["MultiPlayerManager.exe", "Nox.exe", "NoxVMHandle.exe"],
            ["NoxPlayer", "Nox APP Player", "BigNox"],
            2),
        new(
            EmulatorType.MEmu,
            "逍遥模拟器",
            ["MEmuConsole.exe", "MEmu.exe", "MemuManager.exe"],
            ["MEmu", "Microvirt", "逍遥", "逍遥模拟器"],
            3),
        new(
            EmulatorType.BlueStacks,
            "BlueStacks",
            ["HD-MultiInstanceManager.exe", "HD-Player.exe", "BlueStacks.exe"],
            ["BlueStacks", "BlueStacks_nxt", "BlueStacks X"],
            2),
    ];

    private static readonly string[][] MuMuRelativeExecutablePatterns =
    [
        ["MuMuManager.exe"],
        ["nx_main", "MuMuManager.exe"],
        ["shell", "MuMuManager.exe"],
    ];

    [GeneratedRegex(@"([A-Za-z]:[/\\](?:[^/\\:*?""<>|\r\n]+[/\\])*[^/\\:*?""<>|\r\n]+\.(?:exe|cmd|bat|lnk|msi))(?:,\d+)?", RegexOptions.IgnoreCase)]
    private static partial Regex CmdlinePathWithExtRegex();

    [GeneratedRegex(@",\d+\s*$")]
    private static partial Regex IconIndexSuffixRegex();

    [GeneratedRegex(@"^\s*""([^""]+)""")]
    private static partial Regex LeadingQuotedPathRegex();

    [GeneratedRegex(@"^[A-Za-z]:[/\\]")]
    private static partial Regex DrivePrefixRegex();

    public IReadOnlyList<DetectedEmulator> DiscoverInstalled()
    {
        if (!OperatingSystem.IsWindows())
            return [];

        return DiscoverFromWindowsRegistry();
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<DetectedEmulator> DiscoverFromWindowsRegistry()
    {
        var pathsByType = CollectUninstallPathsByType();
        var results = new List<DetectedEmulator>();
        var seenManagers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var brand in Brands)
        {
            if (!pathsByType.TryGetValue(brand.Type, out var candidates))
                continue;

            foreach (var rawPath in candidates)
            {
                var managerPath = ResolveCandidateToManagerExe(rawPath, brand);
                if (string.IsNullOrWhiteSpace(managerPath))
                    continue;

                var fullPath = Path.GetFullPath(managerPath);
                if (!seenManagers.Add(fullPath))
                    continue;

                results.Add(new DetectedEmulator(
                    Id: fullPath.ToLowerInvariant(),
                    Type: brand.Type,
                    BrandName: brand.BrandName,
                    ManagerPath: fullPath));
            }
        }

        return results;
    }

    [SupportedOSPlatform("windows")]
    private static Dictionary<EmulatorType, List<string>> CollectUninstallPathsByType()
    {
        var acc = new Dictionary<EmulatorType, List<string>>();
        var views = new[] { RegistryView.Registry64, RegistryView.Registry32 };

        foreach (var view in views)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var uninstallKey = baseKey.OpenSubKey(UninstallSubKeyPath);
                if (uninstallKey is null) continue;

                foreach (var subKeyName in uninstallKey.GetSubKeyNames())
                {
                    try
                    {
                        using var subKey = uninstallKey.OpenSubKey(subKeyName);
                        if (subKey is null) continue;

                        if (subKey.GetValue("DisplayName") is not string displayName ||
                            string.IsNullOrWhiteSpace(displayName))
                            continue;

                        List<EmulatorType>? matched = null;
                        foreach (var brand in Brands)
                        {
                            if (MatchesDisplayKeywords(displayName, brand.RegistryDisplayKeywords))
                            {
                                matched ??= [];
                                matched.Add(brand.Type);
                            }
                        }

                        if (matched is null) continue;

                        var extracted = ReadUninstallCandidatePaths(subKey);
                        if (extracted.Count == 0) continue;

                        foreach (var type in matched)
                        {
                            if (!acc.TryGetValue(type, out var list))
                            {
                                list = [];
                                acc[type] = list;
                            }
                            foreach (var path in extracted)
                            {
                                if (!list.Contains(path, StringComparer.OrdinalIgnoreCase))
                                    list.Add(path);
                            }
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible subkeys.
                    }
                }
            }
            catch
            {
                // Ignore inaccessible registry views.
            }
        }

        return acc;
    }

    [SupportedOSPlatform("windows")]
    private static List<string> ReadUninstallCandidatePaths(RegistryKey subKey)
    {
        var paths = new List<string>();
        foreach (var valueName in new[] { "UninstallString", "DisplayIcon", "InstallLocation" })
        {
            if (subKey.GetValue(valueName) is string raw && !string.IsNullOrWhiteSpace(raw))
            {
                var extracted = valueName == "InstallLocation"
                    ? raw.Trim().Trim('"', '\'')
                    : ExtractPathFromCommand(raw);
                if (!string.IsNullOrWhiteSpace(extracted) &&
                    !paths.Contains(extracted, StringComparer.OrdinalIgnoreCase))
                {
                    paths.Add(extracted);
                }
            }
        }
        return paths;
    }

    public static bool MatchesDisplayKeywords(string displayName, IEnumerable<string> keywords)
    {
        foreach (var kw in keywords)
        {
            if (!string.IsNullOrEmpty(kw) &&
                displayName.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static string NormalizeFsPathCandidate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var s = raw.Trim().Trim('"', '\'');
        if (s.Length == 0)
            return string.Empty;

        if (s.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            var rest = s[4..];
            if (rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
                rest = @"\\" + rest[4..].TrimStart('\\');
            s = rest;
        }

        if (s.StartsWith(@"\\?\", StringComparison.Ordinal) && s.Length >= 7 && s[5] == ':')
        {
            s = s[4..];
        }

        const string systemRootPrefix = @"\SystemRoot";
        if (s.StartsWith(systemRootPrefix, StringComparison.OrdinalIgnoreCase) &&
            (s.Length == systemRootPrefix.Length || s[systemRootPrefix.Length] is '\\' or '/'))
        {
            var root = (Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows").TrimEnd('\\', '/');
            s = root + s[systemRootPrefix.Length..];
        }

        return s.Trim();
    }

    public static string ExtractPathFromCommand(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var s = value.Trim();

        var quoted = LeadingQuotedPathRegex().Match(s);
        if (quoted.Success)
            return StripIconIndexSuffix(quoted.Groups[1].Value.Trim());

        var extMatch = CmdlinePathWithExtRegex().Match(s);
        if (extMatch.Success)
            return StripIconIndexSuffix(extMatch.Groups[1].Value.Trim());

        var merged = MergeUnquotedPathTokens(s);
        if (!string.IsNullOrEmpty(merged))
            return merged;

        var spaceIdx = s.IndexOf(' ');
        var token = spaceIdx >= 0 ? s[..spaceIdx] : s;
        return StripIconIndexSuffix(token.Trim());
    }

    private static string StripIconIndexSuffix(string path) =>
        IconIndexSuffixRegex().Replace(path, string.Empty).Trim();

    private static string MergeUnquotedPathTokens(string s)
    {
        var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !DrivePrefixRegex().IsMatch(parts[0]))
            return string.Empty;

        var candidate = StripIconIndexSuffix(parts[0]);
        if (File.Exists(candidate))
            return candidate;

        for (var i = 1; i < parts.Length; i++)
        {
            if (parts[i].StartsWith('/') || parts[i].StartsWith('-'))
                break;

            var trial = StripIconIndexSuffix($"{candidate} {parts[i]}");
            if (File.Exists(trial))
                return trial;

            candidate = $"{candidate} {parts[i]}";
        }

        var final = StripIconIndexSuffix(candidate);
        return File.Exists(final) ? final : string.Empty;
    }

    private static string? ResolveCandidateToManagerExe(string rawPath, EmulatorBrandDefinition brand)
    {
        var normalized = NormalizeFsPathCandidate(rawPath);
        if (string.IsNullOrWhiteSpace(normalized))
            return null;

        var isFile = File.Exists(normalized);
        var isDir = !isFile && Directory.Exists(normalized);
        if (!isFile && !isDir)
            return null;

        var primaryNames = brand.Type == EmulatorType.LDPlayer
            ? new[] { "ldconsole.exe", "dnconsole.exe" }
            : new[] { brand.Executables[0] };

        if (isFile)
        {
            var fileName = Path.GetFileName(normalized);
            if (primaryNames.Any(p => string.Equals(fileName, p, StringComparison.OrdinalIgnoreCase)))
                return normalized;
        }

        var baseDir = isFile ? Path.GetDirectoryName(normalized) : normalized;
        if (string.IsNullOrWhiteSpace(baseDir))
            return null;

        if (brand.Type == EmulatorType.MuMu)
            return FindMuMuManagerFromBase(baseDir);

        return FindManagerExeNearBase(baseDir, primaryNames, brand.MaxParentLevels);
    }

    public static string? ResolveManagerExe(string candidatePath, EmulatorType type)
    {
        var brand = Brands.First(b => b.Type == type);
        return ResolveCandidateToManagerExe(candidatePath, brand);
    }

    private static string? FindMuMuManagerFromBase(string baseDir)
    {
        var candidateBases = new List<string> { baseDir };
        var current = baseDir;
        for (var i = 0; i < 2; i++)
        {
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            candidateBases.Add(parent);
            current = parent;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in candidateBases)
        {
            foreach (var pattern in MuMuRelativeExecutablePatterns)
            {
                var candidate = Path.Combine([dir, .. pattern]);
                if (!seen.Add(candidate))
                    continue;
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    private static string? FindManagerExeNearBase(string baseDir, string[] primaryNames, int maxParentLevels)
    {
        var current = baseDir;
        for (var level = 0; level <= maxParentLevels; level++)
        {
            foreach (var name in primaryNames)
            {
                var candidate = Path.Combine(current, name);
                if (File.Exists(candidate))
                    return candidate;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = parent;
        }

        return null;
    }
}
