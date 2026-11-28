using System.Collections.Concurrent;
using System.Text;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed class LogHubService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly ConcurrentDictionary<string, object> _fileLocks = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public event Action<LogEntry>? EntryLogged;

    public LogHubService(AppPaths paths)
    {
        _paths = paths;
        _paths.EnsureDirectoriesExist();
    }

    public void Log(string scriptId, LogLevelKind level, string source, string message)
    {
        if (_disposed) return;

        var safeScriptId = string.IsNullOrWhiteSpace(scriptId) ? "system" : scriptId.Trim();
        var entry = new LogEntry(DateTimeOffset.UtcNow, safeScriptId, level, source, message);

        PersistEntry(entry);
        EntryLogged?.Invoke(entry);
    }

    public void LogInfo(string scriptId, string message, string source = "System")
        => Log(scriptId, LogLevelKind.Info, source, message);

    public void LogWarning(string scriptId, string message, string source = "System")
        => Log(scriptId, LogLevelKind.Warning, source, message);

    public void LogError(string scriptId, string message, string source = "System")
        => Log(scriptId, LogLevelKind.Error, source, message);

    public string GetLogFilePath(string scriptId, DateTimeOffset? date = null)
    {
        var day = (date ?? DateTimeOffset.Now).ToString("yyyyMMdd");
        var sanitized = SanitizeFileName(string.IsNullOrWhiteSpace(scriptId) ? "system" : scriptId);
        return Path.Combine(_paths.LogsDirectory, $"{sanitized}-{day}.log");
    }

    private void PersistEntry(LogEntry entry)
    {
        try
        {
            var path = GetLogFilePath(entry.ScriptId, entry.Timestamp);
            var gate = _fileLocks.GetOrAdd(path, _ => new object());
            lock (gate)
            {
                Directory.CreateDirectory(_paths.LogsDirectory);
                File.AppendAllText(path, entry.FormattedLine + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // Logging persistence failures must never crash script execution.
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(invalid.Contains(ch) ? '_' : ch);
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        _disposed = true;
    }
}
