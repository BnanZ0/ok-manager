using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Persists run history (queue runs and standalone runs) to <c>logs/reports/history.json</c>
/// with 7-day retention matching <see cref="RunMonitor.MaxReportAge"/>, and discovers any legacy
/// standalone <c>report.html</c> folders from the past 7 days that are not yet in history.json.
/// </summary>
public sealed partial class RunHistoryStoreService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly AppPaths _paths;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public RunHistoryStoreService(AppPaths paths)
    {
        _paths = paths;
    }

    public string HistoryFilePath => Path.Combine(RunMonitor.ReportsRoot(_paths), "history.json");

    /// <summary>
    /// Loads runs within <paramref name="maxAge"/> (default 7 days), newest first.
    /// Also includes unindexed <c>report.html</c> folders within the retention window.
    /// </summary>
    public IReadOnlyList<RunHistoryEntry> Load(DateTimeOffset? now = null, TimeSpan? maxAge = null)
    {
        var current = now ?? DateTimeOffset.Now;
        var cutoff = current - (maxAge ?? RunMonitor.MaxReportAge);

        var entries = ReadStoredEntries()
            .Where(e => e.StartedAt >= cutoff)
            .ToList();

        var knownReportPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            foreach (var item in entry.Items)
            {
                if (!string.IsNullOrWhiteSpace(item.ReportPath))
                    knownReportPaths.Add(Path.GetFullPath(item.ReportPath));
            }
        }

        foreach (var legacy in DiscoverLegacyReports(cutoff, knownReportPaths))
        {
            entries.Add(legacy);
        }

        return entries
            .OrderByDescending(e => e.StartedAt)
            .ToList();
    }

    /// <summary>
    /// Appends a new run entry, prunes entries older than 7 days, and saves atomically.
    /// </summary>
    public async Task AddAsync(RunHistoryEntry entry, DateTimeOffset? now = null, TimeSpan? maxAge = null)
    {
        var current = now ?? DateTimeOffset.Now;
        var cutoff = current - (maxAge ?? RunMonitor.MaxReportAge);

        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var entries = ReadStoredEntries()
                .Where(e => e.StartedAt >= cutoff)
                .ToList();

            entries.RemoveAll(e => string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            entries.Insert(0, entry);
            entries = entries.OrderByDescending(e => e.StartedAt).ToList();

            WriteStoredEntries(entries);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    /// <summary>
    /// Prunes entries older than <paramref name="maxAge"/> (default 7 days) from <c>history.json</c>.
    /// </summary>
    public void PruneExpired(DateTimeOffset? now = null, TimeSpan? maxAge = null)
    {
        var current = now ?? DateTimeOffset.Now;
        var cutoff = current - (maxAge ?? RunMonitor.MaxReportAge);

        if (!File.Exists(HistoryFilePath))
            return;

        _ioLock.Wait();
        try
        {
            var entries = ReadStoredEntries();
            var kept = entries.Where(e => e.StartedAt >= cutoff).OrderByDescending(e => e.StartedAt).ToList();
            if (kept.Count != entries.Count)
            {
                WriteStoredEntries(kept);
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    /// <summary>Computes outcome and human-readable summary for a run from its items.</summary>
    public static (RunHistoryOutcome Outcome, string Summary) Summarize(
        bool isQueueRun,
        bool wasCancelled,
        IReadOnlyList<RunHistoryItem> items)
    {
        var succeeded = items.Count(i => i.Status == RunHistoryItemStatus.Succeeded);
        var failed = items.Count(i => i.Status == RunHistoryItemStatus.Failed);
        var cancelled = items.Count(i => i.Status == RunHistoryItemStatus.Cancelled);
        var totalIssues = items.Sum(i => i.IssueCount);

        RunHistoryOutcome outcome;
        if (wasCancelled && failed == 0)
            outcome = RunHistoryOutcome.Cancelled;
        else if (failed > 0 && succeeded > 0)
            outcome = RunHistoryOutcome.PartialFailed;
        else if (failed > 0)
            outcome = RunHistoryOutcome.Failed;
        else if (cancelled > 0)
            outcome = RunHistoryOutcome.Cancelled;
        else
            outcome = RunHistoryOutcome.Succeeded;

        if (!isQueueRun && items.Count == 1)
        {
            var item = items[0];
            var baseText = item.Status switch
            {
                RunHistoryItemStatus.Succeeded => totalIssues > 0 ? $"已完成，发现 {totalIssues} 个问题" : "已完成，未发现问题",
                RunHistoryItemStatus.Cancelled => "已手动停止",
                _ => string.IsNullOrWhiteSpace(item.ErrorMessage) ? $"执行失败（退出码 {item.ExitCode}）" : item.ErrorMessage
            };
            return (outcome, baseText);
        }

        var parts = new List<string> { $"共 {items.Count} 项" };
        if (succeeded > 0) parts.Add($"{succeeded} 成功");
        if (failed > 0) parts.Add($"{failed} 失败");
        if (cancelled > 0) parts.Add($"{cancelled} 已取消");
        if (totalIssues > 0) parts.Add($"发现 {totalIssues} 个问题");
        return (outcome, string.Join(" · ", parts));
    }

    private List<RunHistoryEntry> ReadStoredEntries()
    {
        if (!File.Exists(HistoryFilePath))
            return new List<RunHistoryEntry>();

        try
        {
            var json = File.ReadAllText(HistoryFilePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<List<RunHistoryEntry>>(json, JsonOptions) ?? new List<RunHistoryEntry>();
        }
        catch
        {
            return new List<RunHistoryEntry>();
        }
    }

    private void WriteStoredEntries(List<RunHistoryEntry> entries)
    {
        var dir = Path.GetDirectoryName(HistoryFilePath)!;
        Directory.CreateDirectory(dir);
        var temp = HistoryFilePath + ".tmp";
        var json = JsonSerializer.Serialize(entries, JsonOptions);
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        File.Move(temp, HistoryFilePath, overwrite: true);
    }

    private IEnumerable<RunHistoryEntry> DiscoverLegacyReports(DateTimeOffset cutoff, HashSet<string> knownReportPaths)
    {
        var root = RunMonitor.ReportsRoot(_paths);
        if (!Directory.Exists(root))
            yield break;

        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var reportPath = Path.Combine(dir, "report.html");
            if (!File.Exists(reportPath))
                continue;

            var fullReportPath = Path.GetFullPath(reportPath);
            if (knownReportPaths.Contains(fullReportPath))
                continue;

            var entry = TryParseLegacyReport(dir, fullReportPath, cutoff);
            if (entry is not null)
                yield return entry;
        }
    }

    private static RunHistoryEntry? TryParseLegacyReport(string dir, string reportPath, DateTimeOffset cutoff)
    {
        var folderName = Path.GetFileName(dir);
        if (string.IsNullOrWhiteSpace(folderName) || folderName.Length <= 16)
            return null;

        if (!DateTimeOffset.TryParseExact(
                folderName[^15..],
                "yyyyMMdd-HHmmss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out var startedAt))
        {
            return null;
        }

        if (startedAt < cutoff)
            return null;

        var scriptId = folderName[..^16];
        var scriptName = scriptId;
        var endedAt = new DateTimeOffset(File.GetLastWriteTime(reportPath));
        if (endedAt < startedAt) endedAt = startedAt;
        var targetName = "主桌面";
        var exitCode = 0;
        var status = RunHistoryItemStatus.Succeeded;
        var issueCount = 0;

        try
        {
            var html = File.ReadAllText(reportPath, Encoding.UTF8);

            var h1 = H1Regex().Match(html);
            if (h1.Success)
                scriptName = WebUtility.HtmlDecode(h1.Groups[1].Value.Trim());

            var endMatch = MetaFieldRegex("结束").Match(html);
            if (endMatch.Success && DateTimeOffset.TryParseExact(
                    endMatch.Groups[1].Value.Trim(),
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal,
                    out var parsedEnd))
            {
                endedAt = parsedEnd;
            }

            var modeMatch = MetaFieldRegex("运行位置").Match(html);
            if (modeMatch.Success)
                targetName = WebUtility.HtmlDecode(modeMatch.Groups[1].Value.Trim());

            var codeMatch = MetaFieldRegex("退出码").Match(html);
            if (codeMatch.Success && int.TryParse(codeMatch.Groups[1].Value.Trim(), out var parsedCode))
                exitCode = parsedCode;

            issueCount = IssueArticleRegex().Matches(html).Count;

            if (html.Contains("已手动停止", StringComparison.Ordinal))
                status = RunHistoryItemStatus.Cancelled;
            else if (html.Contains("运行失败", StringComparison.Ordinal) || exitCode != 0)
                status = RunHistoryItemStatus.Failed;
        }
        catch
        {
            // Keep folder-derived fallback metadata.
        }

        var item = new RunHistoryItem
        {
            ScriptId = scriptId,
            ScriptName = scriptName,
            TargetName = targetName,
            StartedAt = startedAt,
            EndedAt = endedAt,
            Status = status,
            ExitCode = exitCode,
            IssueCount = issueCount,
            ReportPath = reportPath
        };

        var (outcome, summary) = Summarize(isQueueRun: false, wasCancelled: status == RunHistoryItemStatus.Cancelled, new[] { item });
        return new RunHistoryEntry
        {
            Id = "legacy-" + folderName,
            IsQueueRun = false,
            StartedAt = startedAt,
            EndedAt = endedAt,
            Outcome = outcome,
            Summary = summary,
            Items = new List<RunHistoryItem> { item }
        };
    }

    private static Regex MetaFieldRegex(string label) =>
        new($@"<dt>{Regex.Escape(label)}</dt><dd>([^<]*)</dd>", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"<h1>([^<]+)</h1>", RegexOptions.CultureInvariant)]
    private static partial Regex H1Regex();

    [GeneratedRegex(@"<article class=""issue"">", RegexOptions.CultureInvariant)]
    private static partial Regex IssueArticleRegex();
}
