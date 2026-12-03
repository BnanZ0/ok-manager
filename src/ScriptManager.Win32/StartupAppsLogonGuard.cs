using Microsoft.Win32;

namespace ScriptManager.Win32;

/// <summary>
/// Temporarily stops Windows startup apps (Run keys, Startup folders and the logon tasks the user selected)
/// while a child session logs on, so they neither run twice nor raise UAC prompts there. The settings are
/// account/machine-wide, so every original value is backed up first; RestorePending puts them back after a crash.
/// Backups live in HKLM: the elevated app replays them, so unelevated programs must not be able to write them.
/// </summary>
public sealed class StartupAppsLogonGuard : IDisposable
{
    /// <summary>Explorer was observed starting startup apps up to ~2 minutes after the child session connected.</summary>
    public static readonly TimeSpan HoldDuration = TimeSpan.FromMinutes(3);

    public const string DefaultBackupPath = @"Software\OK-Manager\StartupGuard";
    private const string PolicyPath = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    private const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    private static readonly object Gate = new();
    private readonly string _backupPath;
    private readonly RegistryHive _backupHive;
    private readonly ILogonTaskStore _tasks;
    private readonly List<string> _failedTasks = new();
    private readonly System.Threading.Timer _timer;
    private int _disposed;

    public sealed record Override(RegistryHive Hive, string Path, string Name, object Value);

    /// <summary>Selected tasks that could not be disabled.</summary>
    public IReadOnlyList<string> FailedTasks => _failedTasks;

    /// <param name="taskPaths">Logon tasks to disable; the caller must already have checked they are eligible.</param>
    public StartupAppsLogonGuard(IEnumerable<string> taskPaths)
        : this(null, DefaultBackupPath, HoldDuration, RegistryHive.LocalMachine, taskPaths, new LogonTaskService())
    {
    }

    /// <param name="overrides">Null = the Windows startup settings, read after pending backups are restored.</param>
    public StartupAppsLogonGuard(
        IEnumerable<Override>? overrides,
        string backupPath,
        TimeSpan hold,
        RegistryHive backupHive,
        IEnumerable<string> taskPaths,
        ILogonTaskStore tasks)
    {
        _backupPath = backupPath;
        _backupHive = backupHive;
        _tasks = tasks;
        lock (Gate)
        {
            RestorePending(backupPath, backupHive, tasks);
            foreach (var item in overrides ?? BuildDefaultOverrides())
                TryApply(item);
            foreach (var path in taskPaths)
                TryDisableTask(path);
        }
        _timer = new System.Threading.Timer(_ => Dispose(), null, hold, System.Threading.Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _timer?.Dispose();
        RestorePending(_backupPath, _backupHive, _tasks);
    }

    /// <summary>
    /// Restores every backed-up value and task. Values changed by someone else in the meantime are left alone.
    /// Returns false when something could not be restored; its backup is kept for the next attempt.
    /// </summary>
    public static bool RestorePending(
        string backupPath = DefaultBackupPath,
        RegistryHive backupHive = RegistryHive.LocalMachine,
        ILogonTaskStore? tasks = null)
    {
        var restored = true;
        lock (Gate)
        {
            try
            {
                using var backupRoot = RegistryKey.OpenBaseKey(backupHive, RegistryView.Default);
                using var backups = backupRoot.OpenSubKey(backupPath, writable: true);
                if (backups is null) return true;

                foreach (var id in backups.GetSubKeyNames())
                {
                    try
                    {
                        using (var backup = backups.OpenSubKey(id))
                        {
                            if (backup is null) continue;
                            RestoreOne(backup, tasks);
                        }
                        backups.DeleteSubKeyTree(id, throwOnMissingSubKey: false);
                    }
                    catch
                    {
                        restored = false; // Keep this backup so the next start can retry.
                    }
                }
            }
            catch
            {
                restored = false;
            }
        }
        return restored;
    }

    private static void RestoreOne(RegistryKey backup, ILogonTaskStore? tasks)
    {
        if (backup.GetValue("Task") is string taskPath)
        {
            tasks ??= new LogonTaskService();
            if (tasks.IsEnabled(taskPath) == false)
                tasks.SetEnabled(taskPath, true);
            return;
        }

        if (backup.GetValue("Path") is not string path ||
            backup.GetValue("Name") is not string name ||
            !Enum.TryParse<RegistryHive>(backup.GetValue("Hive") as string, out var hive))
            return; // Incomplete backup: written before the override was applied, so nothing to undo.

        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        using var key = root.OpenSubKey(path, writable: true);
        if (key is null || !SameValue(key.GetValue(name), backup.GetValue("Applied")))
            return;

        if (backup.GetValue("Previous") is { } previous)
            key.SetValue(name, previous, backup.GetValueKind("Previous"));
        else
            key.DeleteValue(name, throwOnMissingValue: false);
    }

    private void TryDisableTask(string path)
    {
        try
        {
            if (_tasks.IsEnabled(path) != true) return;
            using (var backup = CreateBackup())
                backup.SetValue("Task", path);
            _tasks.SetEnabled(path, false);
        }
        catch
        {
            _failedTasks.Add(path);
        }
    }

    private RegistryKey CreateBackup()
    {
        using var root = RegistryKey.OpenBaseKey(_backupHive, RegistryView.Default);
        return root.CreateSubKey($@"{_backupPath}\{Guid.NewGuid():N}");
    }

    private void TryApply(Override item)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(item.Hive, RegistryView.Default);
            using var key = root.CreateSubKey(item.Path);
            var previous = key.GetValue(item.Name);
            if (SameValue(previous, item.Value)) return;

            // The backup must be complete before the setting changes, or a crash could leave it behind.
            using (var backup = CreateBackup())
            {
                if (previous is not null)
                    backup.SetValue("Previous", previous, key.GetValueKind(item.Name));
                backup.SetValue("Applied", item.Value, KindOf(item.Value));
                backup.SetValue("Path", item.Path);
                backup.SetValue("Name", item.Name);
                backup.SetValue("Hive", item.Hive.ToString());
            }

            key.SetValue(item.Name, item.Value, KindOf(item.Value));
        }
        catch
        {
            // Best effort (e.g. HKLM while not elevated).
        }
    }

    private static RegistryValueKind KindOf(object value)
        => value is byte[] ? RegistryValueKind.Binary : RegistryValueKind.DWord;

    private static bool SameValue(object? a, object? b)
        => a is byte[] x && b is byte[] y ? x.AsSpan().SequenceEqual(y) : Equals(a, b);

    private static List<Override> BuildDefaultOverrides()
    {
        var overrides = new List<Override>
        {
            new(RegistryHive.CurrentUser, PolicyPath, "DisableCurrentUserRun", 1),
            new(RegistryHive.LocalMachine, PolicyPath, "DisableLocalMachineRun", 1)
        };
        AddStartupFolder(overrides, RegistryHive.CurrentUser, Environment.SpecialFolder.Startup);
        AddStartupFolder(overrides, RegistryHive.LocalMachine, Environment.SpecialFolder.CommonStartup);
        return overrides;
    }

    /// <summary>No policy covers the Startup folders, so mark each entry disabled the way Task Manager does.</summary>
    private static void AddStartupFolder(List<Override> overrides, RegistryHive hive, Environment.SpecialFolder folder)
    {
        try
        {
            var directory = Environment.GetFolderPath(folder);
            if (!Directory.Exists(directory)) return;

            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var approved = root.OpenSubKey(ApprovedPath);
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var name = Path.GetFileName(file);
                if (string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                // An odd first byte means the user already disabled this entry.
                if (approved?.GetValue(name) is byte[] { Length: > 0 } state && (state[0] & 1) == 1) continue;

                var disabled = new byte[12];
                disabled[0] = 3;
                BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(disabled, 4);
                overrides.Add(new Override(hive, ApprovedPath, name, disabled));
            }
        }
        catch
        {
            // Best effort.
        }
    }
}
