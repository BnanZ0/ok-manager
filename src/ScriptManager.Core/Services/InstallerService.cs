using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using ScriptManager.Core.Models;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace ScriptManager.Core.Services;

public sealed class InstallerService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly LogHubService _logs;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    // SharpCompress caps LZMA/LZMA2 dictionaries at 64 MiB by default as a guard against untrusted input.
    // Packages come from the publishers configured in scripts/*.json (MirrorChyan ones are SHA-256
    // verified first), and 7-Zip "ultra" archives such as OK-WW's use a 64 MiB+ dictionary.
    private const long MaxLzmaDictionaryBytes = 1536L * 1024 * 1024;

    static InstallerService()
    {
        if (DictionarySizeLimits.Lzma < MaxLzmaDictionaryBytes)
            DictionarySizeLimits.Lzma = MaxLzmaDictionaryBytes;
        if (DictionarySizeLimits.Lzma2 < MaxLzmaDictionaryBytes)
            DictionarySizeLimits.Lzma2 = MaxLzmaDictionaryBytes;
    }

    public InstallerService(AppPaths paths, LogHubService logs, HttpClient? httpClient = null)
    {
        _paths = paths;
        _logs = logs;

        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _http = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(20)
            };
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OK-Manager", "1.0"));
            _ownsHttpClient = true;
        }
    }

    public async Task InstallAsync(
        ScriptManifest manifest,
        ReleaseInfo release,
        IProgress<InstallProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _paths.EnsureDirectoriesExist();
        var installDir = _paths.ResolveInstallDirectory(manifest);
        Directory.CreateDirectory(installDir);

        var downloadDir = Path.Combine(_paths.DownloadsDirectory, manifest.Id);
        Directory.CreateDirectory(downloadDir);
        var packagePath = Path.Combine(downloadDir, release.AssetName);

        // Log only the host: MirrorChyan download links carry a per-CDK token.
        var host = Uri.TryCreate(release.AssetDownloadUrl, UriKind.Absolute, out var uri) ? uri.Host : "?";
        _logs.LogInfo(manifest.Id, $"正在从 {host} 下载 {release.AssetName}...", "安装器");
        await DownloadFileAsync(release.AssetDownloadUrl, packagePath, release.AssetSizeBytes, progress, cancellationToken)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(release.Sha256))
        {
            progress?.Report(new InstallProgressReport("校验中", 70, Detail: "正在校验 SHA-256..."));
            var actual = await ComputeSha256Async(packagePath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actual, release.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(packagePath);
                throw new InvalidOperationException(
                    $"安装包 SHA-256 校验失败（期望 {release.Sha256}，实际 {actual}），已删除下载文件。");
            }
            _logs.LogInfo(manifest.Id, "安装包 SHA-256 校验通过。", "安装器");
        }

        await InstallLocalPackageAsync(manifest, packagePath, installDir, progress, cancellationToken)
            .ConfigureAwait(false);

        var exePath = _paths.ResolveExecutablePath(manifest);
        if (!File.Exists(exePath))
        {
            _logs.LogWarning(
                manifest.Id,
                $"安装已完成，但在配置路径「{exePath}」未找到可执行文件，请检查脚本配置。",
                "安装器");
        }
        else
        {
            _logs.LogInfo(manifest.Id, $"已将 {manifest.Name}（{release.TagName}）安装至 {installDir}。", "安装器");
        }

        progress?.Report(new InstallProgressReport("安装完成", 100, Detail: $"已安装 {release.TagName}"));

        try { File.Delete(packagePath); } catch { /* best effort: packages can be hundreds of MB */ }
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        var hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task InstallLocalPackageAsync(
        ScriptManifest manifest,
        string packagePath,
        string installDir,
        IProgress<InstallProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var installerType = ResolveInstallerType(manifest.Source.InstallerType, packagePath);
        _logs.LogInfo(manifest.Id, $"Installing '{Path.GetFileName(packagePath)}' using mode {installerType}...", "Installer");

        switch (installerType)
        {
            case InstallerType.Archive:
                await ExtractArchiveAsync(
                    packagePath,
                    installDir,
                    manifest.Source.StripTopLevelDirectory,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                // Some MirrorChyan archives wrap a standalone installer (e.g. BetterGI's Kachina
                // installer .exe) inside a .zip. When silentArgs is configured and the target
                // executable is not yet present, run the extracted installer and clean it up.
                if (!string.IsNullOrWhiteSpace(manifest.Source.SilentArgs) &&
                    !File.Exists(_paths.ResolveExecutablePath(manifest)))
                {
                    var candidateFileNames = manifest.GetExecutableCandidates()
                        .Select(Path.GetFileName)
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var wrappedInstaller = Directory.EnumerateFiles(installDir, "*.exe", SearchOption.TopDirectoryOnly)
                        .FirstOrDefault(f => !candidateFileNames.Contains(Path.GetFileName(f)));
                    if (wrappedInstaller is not null)
                    {
                        await RunHeadlessInstallerAsync(
                            manifest.Id,
                            wrappedInstaller,
                            BuildInstallerArgs(manifest.Source.SilentArgs, string.Empty, installDir, wrappedInstaller),
                            installDir,
                            progress,
                            cancellationToken).ConfigureAwait(false);
                        try { File.Delete(wrappedInstaller); } catch { }
                    }
                }
                break;

            case InstallerType.Msi:
                await RunHeadlessInstallerAsync(
                    manifest.Id,
                    "msiexec.exe",
                    BuildInstallerArgs(
                        manifest.Source.SilentArgs,
                        $"/i \"{packagePath}\" /qn /norestart TARGETDIR=\"{installDir}\"",
                        installDir,
                        packagePath),
                    installDir,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                break;

            case InstallerType.InnoSetup:
                await RunHeadlessInstallerAsync(
                    manifest.Id,
                    packagePath,
                    BuildInstallerArgs(
                        manifest.Source.SilentArgs,
                        "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=\"{installDir}\"",
                        installDir,
                        packagePath),
                    installDir,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                break;

            case InstallerType.Nsis:
                await RunHeadlessInstallerAsync(
                    manifest.Id,
                    packagePath,
                    BuildInstallerArgs(
                        manifest.Source.SilentArgs,
                        "/S /D={installDir}",
                        installDir,
                        packagePath),
                    installDir,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                break;

            case InstallerType.Executable:
                if (string.IsNullOrWhiteSpace(manifest.Source.SilentArgs) &&
                    manifest.GetExecutableCandidates().Any(exe =>
                        string.Equals(Path.GetFileName(packagePath), Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase)))
                {
                    Directory.CreateDirectory(installDir);
                    File.Copy(packagePath, Path.Combine(installDir, Path.GetFileName(packagePath)), overwrite: true);
                    progress?.Report(new InstallProgressReport("Copied", 95, Detail: Path.GetFileName(packagePath)));
                }
                else
                {
                    await RunHeadlessInstallerAsync(
                        manifest.Id,
                        packagePath,
                        BuildInstallerArgs(
                            manifest.Source.SilentArgs,
                            "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=\"{installDir}\"",
                            installDir,
                            packagePath),
                        installDir,
                        progress,
                        cancellationToken).ConfigureAwait(false);
                }
                break;

            default:
                throw new NotSupportedException($"Unsupported installer type: {installerType}");
        }
    }

    public static InstallerType ResolveInstallerType(InstallerType configured, string packagePath)
    {
        if (configured != InstallerType.Auto)
            return configured;

        var ext = Path.GetExtension(packagePath).ToLowerInvariant();
        return ext switch
        {
            ".zip" or ".7z" or ".tar" or ".gz" or ".rar" => InstallerType.Archive,
            ".msi" => InstallerType.Msi,
            ".exe" => InstallerType.Executable,
            _ => InstallerType.Archive
        };
    }

    public static string BuildInstallerArgs(string? customTemplate, string defaultTemplate, string installDir, string packagePath)
    {
        var template = string.IsNullOrWhiteSpace(customTemplate) ? defaultTemplate : customTemplate;
        return template
            .Replace("{installDir}", installDir, StringComparison.OrdinalIgnoreCase)
            .Replace("{packagePath}", packagePath, StringComparison.OrdinalIgnoreCase);
    }

    private async Task DownloadFileAsync(
        string url,
        string destinationPath,
        long expectedSize,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? expectedSize;
        var tempPath = destinationPath + ".part";

        try
        {
            await using (var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var targetStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                int read;
                var lastReported = DateTimeOffset.MinValue;

                while ((read = await sourceStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await targetStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    totalRead += read;

                    var now = DateTimeOffset.UtcNow;
                    if ((now - lastReported).TotalMilliseconds >= 120)
                    {
                        lastReported = now;
                        var pct = totalBytes > 0 ? Math.Clamp((double)totalRead / totalBytes * 70.0, 0, 70) : 35;
                        progress?.Report(new InstallProgressReport(
                            "下载中",
                            pct,
                            totalRead,
                            totalBytes,
                            FormatTransfer(totalRead, totalBytes)));
                    }
                }
            }
        }
        catch
        {
            // Cancelled or failed: don't leave a partial download behind.
            try { File.Delete(tempPath); } catch { }
            throw;
        }

        File.Move(tempPath, destinationPath, overwrite: true);
        progress?.Report(new InstallProgressReport("下载完成", 70, expectedSize, expectedSize, Path.GetFileName(destinationPath)));
    }

    public static Task ExtractArchiveAsync(
        string archivePath,
        string destinationDirectory,
        bool stripTopLevelDirectory,
        IProgress<InstallProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            Directory.CreateDirectory(destinationDirectory);
            var ext = Path.GetExtension(archivePath).ToLowerInvariant();
            if (ext == ".zip")
            {
                ExtractZip(archivePath, destinationDirectory, stripTopLevelDirectory, progress, cancellationToken);
            }
            else
            {
                ExtractWithSharpCompress(archivePath, destinationDirectory, stripTopLevelDirectory, progress, cancellationToken);
            }
        }, cancellationToken);
    }

    private static void ExtractZip(
        string archivePath,
        string destinationDirectory,
        bool stripTopLevelDirectory,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var fileEntries = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .ToList();

        var commonPrefix = stripTopLevelDirectory
            ? DetectSingleRootPrefix(fileEntries.Select(e => e.FullName))
            : null;

        var destFull = Path.GetFullPath(destinationDirectory);
        for (var i = 0; i < fileEntries.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = fileEntries[i];
            var relativePath = StripPrefix(entry.FullName, commonPrefix);
            if (string.IsNullOrWhiteSpace(relativePath))
                continue;

            var targetPath = SafeCombine(destFull, relativePath);
            var targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetDir))
                Directory.CreateDirectory(targetDir);

            entry.ExtractToFile(targetPath, overwrite: true);

            if (i % 10 == 0 || i == fileEntries.Count - 1)
            {
                var pct = 70.0 + (double)(i + 1) / Math.Max(1, fileEntries.Count) * 28.0;
                progress?.Report(new InstallProgressReport("解压中", pct, Detail: $"{i + 1}/{fileEntries.Count} 个文件"));
            }
        }
    }

    private static void ExtractWithSharpCompress(
        string archivePath,
        string destinationDirectory,
        bool stripTopLevelDirectory,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        var entries = archive.Entries
            .Where(e => !e.IsDirectory && !string.IsNullOrWhiteSpace(e.Key))
            .ToList();

        var commonPrefix = stripTopLevelDirectory
            ? DetectSingleRootPrefix(entries.Select(e => e.Key!))
            : null;

        var destFull = Path.GetFullPath(destinationDirectory);
        var total = entries.Count;
        var done = 0;

        // Read entries sequentially: opening each entry on its own in a solid 7z archive makes
        // SharpCompress re-decompress the block from its start every time (quadratic; OK-WW's
        // ~97k-file archive would take hours).
        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            if (entry.IsDirectory || string.IsNullOrWhiteSpace(entry.Key))
                continue;

            var relativePath = StripPrefix(entry.Key, commonPrefix);
            if (string.IsNullOrWhiteSpace(relativePath))
                continue;

            var targetPath = SafeCombine(destFull, relativePath);
            var targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetDir))
                Directory.CreateDirectory(targetDir);

            using (var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                reader.WriteEntryTo(output);
            }

            done++;
            if (done % 200 == 0 || done == total)
            {
                var pct = 70.0 + (double)done / Math.Max(1, total) * 28.0;
                progress?.Report(new InstallProgressReport("解压中", pct, Detail: $"{done}/{total} 个文件"));
            }
        }
    }

    private async Task RunHeadlessInstallerAsync(
        string scriptId,
        string fileName,
        string arguments,
        string workingDirectory,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new InstallProgressReport("正在运行安装程序", 80, Detail: $"{Path.GetFileName(fileName)} {arguments}"));
        _logs.LogInfo(scriptId, $"执行静默安装程序: \"{fileName}\" {arguments}", "安装器");

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start installer '{fileName}'.");

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Installer exited with code {process.ExitCode}.");
        }

        progress?.Report(new InstallProgressReport("安装程序完成", 95));
    }

    private static string? DetectSingleRootPrefix(IEnumerable<string> entryPaths)
    {
        string? root = null;
        foreach (var raw in entryPaths)
        {
            var normalized = raw.Replace('\\', '/').TrimStart('/');
            var slashIndex = normalized.IndexOf('/');
            if (slashIndex <= 0)
            {
                return null;
            }

            var candidate = normalized[..(slashIndex + 1)];
            if (root is null)
            {
                root = candidate;
            }
            else if (!string.Equals(root, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return root;
    }

    private static string StripPrefix(string entryPath, string? prefix)
    {
        var normalized = entryPath.Replace('\\', '/').TrimStart('/');
        if (!string.IsNullOrEmpty(prefix) && normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[prefix.Length..];
        }

        return normalized.Replace('/', Path.DirectorySeparatorChar);
    }

    private static string SafeCombine(string destinationFull, string relativePath)
    {
        var combined = Path.GetFullPath(Path.Combine(destinationFull, relativePath));
        var rootWithSep = destinationFull.EndsWith(Path.DirectorySeparatorChar)
            ? destinationFull
            : destinationFull + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Blocked path traversal archive entry: '{relativePath}'.");
        }

        return combined;
    }

    private static string FormatTransfer(long current, long total)
    {
        static string FormatBytes(long b)
        {
            if (b >= 1024 * 1024) return $"{b / (1024.0 * 1024.0):F1} MB";
            if (b >= 1024) return $"{b / 1024.0:F1} KB";
            return $"{b} B";
        }

        return total > 0 ? $"{FormatBytes(current)} / {FormatBytes(total)}" : FormatBytes(current);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}
