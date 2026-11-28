namespace ScriptManager.Core.Services;

/// <summary>Deletes a project's install folder and its cached downloads.</summary>
public static class UninstallService
{
    /// <summary>
    /// Returns why <paramref name="directory"/> must not be deleted, or null when it is safe:
    /// never a drive root, a well-known system or user folder, or a folder containing OK-Manager itself.
    /// </summary>
    public static string? GetUnsafeReason(string directory, AppPaths paths)
    {
        var full = Normalize(directory);
        if (Path.GetPathRoot(full) is { } root && string.Equals(Normalize(root), full, StringComparison.OrdinalIgnoreCase))
            return "不能删除磁盘根目录。";

        var protectedFolders = new[]
        {
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData
        };
        foreach (var folder in protectedFolders)
        {
            var path = Environment.GetFolderPath(folder);
            if (!string.IsNullOrEmpty(path) && string.Equals(Normalize(path), full, StringComparison.OrdinalIgnoreCase))
                return $"不能删除系统文件夹「{full}」。";
        }

        var appDir = Normalize(paths.BaseDirectory);
        if (IsSameOrParent(full, appDir))
            return "该文件夹包含 OK-Manager 本身，不能删除。";

        if (string.Equals(full, Normalize(paths.InstalledRootDirectory), StringComparison.OrdinalIgnoreCase))
            return "不能删除整个安装根目录。";

        return null;
    }

    public static Task DeleteDirectoryAsync(string directory, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            if (!Directory.Exists(directory)) return;

            // Clear read-only attributes so Directory.Delete does not fail on them.
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }

            Directory.Delete(directory, recursive: true);
        }, cancellationToken);

    private static string Normalize(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsSameOrParent(string candidateParent, string path)
    {
        var parent = candidateParent + Path.DirectorySeparatorChar;
        return string.Equals(candidateParent, path, StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }
}
