using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class RunHistoryStoreTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly AppPaths _paths;
    private readonly RunHistoryStoreService _store;

    public RunHistoryStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerHistoryTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _paths = new AppPaths(_tempRoot);
        _paths.EnsureDirectoriesExist();
        _store = new RunHistoryStoreService(_paths);
    }

    [Fact]
    public async Task AddAndLoad_RetainsOnlyLast7Days_OrderedNewestFirst()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.FromHours(8));

        var expired = new RunHistoryEntry
        {
            Id = "old",
            IsQueueRun = true,
            StartedAt = now.AddDays(-8),
            EndedAt = now.AddDays(-8).AddMinutes(10),
            Outcome = RunHistoryOutcome.Succeeded,
            Summary = "old run"
        };
        var recent1 = new RunHistoryEntry
        {
            Id = "recent-1",
            IsQueueRun = false,
            StartedAt = now.AddDays(-2),
            EndedAt = now.AddDays(-2).AddMinutes(5),
            Outcome = RunHistoryOutcome.Succeeded,
            Summary = "recent 1"
        };
        var recent2 = new RunHistoryEntry
        {
            Id = "recent-2",
            IsQueueRun = true,
            StartedAt = now.AddHours(-1),
            EndedAt = now.AddMinutes(-20),
            Outcome = RunHistoryOutcome.PartialFailed,
            Summary = "recent 2"
        };

        await _store.AddAsync(expired, now.AddDays(-8));
        await _store.AddAsync(recent1, now.AddDays(-2));
        await _store.AddAsync(recent2, now);

        var loaded = _store.Load(now);

        Assert.Equal(new[] { "recent-2", "recent-1" }, loaded.Select(e => e.Id));
    }

    [Fact]
    public void Summarize_ComputesOutcomeAndSummaryForQueueAndSingleRuns()
    {
        var t0 = DateTimeOffset.Now;
        var items = new[]
        {
            new RunHistoryItem { ScriptId = "m7a", ScriptName = "M7A", Status = RunHistoryItemStatus.Succeeded, IssueCount = 2, StartedAt = t0, EndedAt = t0.AddMinutes(5) },
            new RunHistoryItem { ScriptId = "okww", ScriptName = "OK-WW", Status = RunHistoryItemStatus.Failed, ExitCode = 1, ErrorMessage = "boom", StartedAt = t0.AddMinutes(5), EndedAt = t0.AddMinutes(6) }
        };

        var (outcome, summary) = RunHistoryStoreService.Summarize(isQueueRun: true, wasCancelled: false, items);

        Assert.Equal(RunHistoryOutcome.PartialFailed, outcome);
        Assert.Contains("共 2 项", summary);
        Assert.Contains("1 成功", summary);
        Assert.Contains("1 失败", summary);
        Assert.Contains("发现 2 个问题", summary);

        var (singleOutcome, singleSummary) = RunHistoryStoreService.Summarize(isQueueRun: false, wasCancelled: false, new[] { items[0] });
        Assert.Equal(RunHistoryOutcome.Succeeded, singleOutcome);
        Assert.Contains("发现 2 个问题", singleSummary);
    }

    [Fact]
    public async Task Load_DiscoversLegacyReportFolders_WithoutDuplicatingStoredEntries()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.FromHours(8));
        var reportsRoot = RunMonitor.ReportsRoot(_paths);

        var legacyDir = Path.Combine(reportsRoot, "m7a-20261202-112718");
        Directory.CreateDirectory(legacyDir);
        var legacyHtml = Path.Combine(legacyDir, "report.html");
        File.WriteAllText(legacyHtml, "<html><h1>三月七小助手</h1><dt>运行位置</dt><dd>子会话</dd><dt>退出码</dt><dd>0</dd><article class=\"issue\"></article></html>");

        var indexedDir = Path.Combine(reportsRoot, "okww-20261202-113445");
        Directory.CreateDirectory(indexedDir);
        var indexedHtml = Path.Combine(indexedDir, "report.html");
        File.WriteAllText(indexedHtml, "<html><h1>OK-WW</h1></html>");

        await _store.AddAsync(new RunHistoryEntry
        {
            Id = "queue-1",
            IsQueueRun = true,
            StartedAt = now.AddMinutes(-30),
            EndedAt = now.AddMinutes(-10),
            Outcome = RunHistoryOutcome.Succeeded,
            Summary = "共 1 项 · 1 成功",
            Items = new List<RunHistoryItem>
            {
                new() { ScriptId = "okww", ScriptName = "OK-WW", ReportPath = indexedHtml, Status = RunHistoryItemStatus.Succeeded }
            }
        }, now);

        var loaded = _store.Load(now);

        Assert.Equal(2, loaded.Count);
        Assert.Contains(loaded, e => e.Id == "queue-1");
        var legacy = Assert.Single(loaded, e => e.Id == "legacy-m7a-20261202-112718");
        Assert.Equal("三月七小助手", legacy.Items[0].ScriptName);
        Assert.Equal("子会话", legacy.Items[0].TargetName);
        Assert.Equal(1, legacy.Items[0].IssueCount);
    }

    [Fact]
    public void DailyResetSchedule_RollsOverAtConfiguredLocalHour()
    {
        var offset = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 2, 12, 0, 0));
        var beforeReset = new DateTimeOffset(2026, 12, 2, 4, 59, 59, offset);
        var atReset = new DateTimeOffset(2026, 12, 2, 5, 0, 0, offset);
        var afternoon = new DateTimeOffset(2026, 12, 2, 14, 0, 0, offset);

        Assert.Equal(new DateOnly(2026, 12, 1), DailyResetSchedule.GetLogicalDate(beforeReset, resetHour: 5));
        Assert.Equal(new DateOnly(2026, 12, 2), DailyResetSchedule.GetLogicalDate(atReset, resetHour: 5));
        Assert.Equal(new DateOnly(2026, 12, 2), DailyResetSchedule.GetLogicalDate(afternoon, resetHour: 5));

        // Custom reset hour (4 AM): 04:59 belongs to Dec 2.
        Assert.Equal(new DateOnly(2026, 12, 2), DailyResetSchedule.GetLogicalDate(beforeReset, resetHour: 4));
        Assert.Equal(new DateOnly(2026, 12, 1), DailyResetSchedule.GetLogicalDate(new DateTimeOffset(2026, 12, 2, 3, 59, 59, offset), resetHour: 4));
    }

    [Fact]
    public void DailyResetSchedule_GetLatestItemPerScriptForDay_PicksLatestWithinCurrentDayOnly()
    {
        var offset = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 2, 12, 0, 0));
        var today = new DateOnly(2026, 12, 2);

        var entries = new[]
        {
            // Yesterday (03:02 AM with 5 AM reset -> Dec 1)
            new RunHistoryEntry
            {
                StartedAt = new DateTimeOffset(2026, 12, 2, 3, 2, 0, offset),
                Items = new List<RunHistoryItem>
                {
                    new()
                    {
                        ScriptId = "maa",
                        ScriptName = "MAA",
                        Status = RunHistoryItemStatus.Succeeded,
                        StartedAt = new DateTimeOffset(2026, 12, 2, 3, 2, 0, offset),
                        EndedAt = new DateTimeOffset(2026, 12, 2, 3, 5, 0, offset)
                    }
                }
            },
            // Today earlier (10:00 AM -> failed)
            new RunHistoryEntry
            {
                StartedAt = new DateTimeOffset(2026, 12, 2, 10, 0, 0, offset),
                Items = new List<RunHistoryItem>
                {
                    new()
                    {
                        ScriptId = "m7a",
                        ScriptName = "M7A",
                        Status = RunHistoryItemStatus.Failed,
                        StartedAt = new DateTimeOffset(2026, 12, 2, 10, 0, 0, offset),
                        EndedAt = new DateTimeOffset(2026, 12, 2, 10, 2, 0, offset)
                    }
                }
            },
            // Today later (11:30 AM -> succeeded)
            new RunHistoryEntry
            {
                StartedAt = new DateTimeOffset(2026, 12, 2, 11, 30, 0, offset),
                Items = new List<RunHistoryItem>
                {
                    new()
                    {
                        ScriptId = "m7a",
                        ScriptName = "M7A",
                        Status = RunHistoryItemStatus.Succeeded,
                        StartedAt = new DateTimeOffset(2026, 12, 2, 11, 30, 0, offset),
                        EndedAt = new DateTimeOffset(2026, 12, 2, 11, 35, 0, offset)
                    }
                }
            }
        };

        var latest = DailyResetSchedule.GetLatestItemPerScriptForDay(entries, today, resetHour: 5);

        Assert.Single(latest);
        Assert.False(latest.ContainsKey("maa"));
        Assert.Equal(RunHistoryItemStatus.Succeeded, latest["m7a"].Status);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
