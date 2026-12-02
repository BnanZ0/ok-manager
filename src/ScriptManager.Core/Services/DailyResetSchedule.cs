using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Maps local timestamps into logical "game days" that roll over at a configurable local hour
/// (default 05:00 PC time), used for grouping run reports by day and deriving today's last run
/// status for each project.
/// </summary>
public static class DailyResetSchedule
{
    public const int DefaultResetHour = 5;

    public static int NormalizeResetHour(int hour) => Math.Clamp(hour, 0, 23);

    /// <summary>
    /// Returns the logical date of <paramref name="timestamp"/> in PC local time when a new day
    /// begins at <paramref name="resetHour"/>:00.
    /// </summary>
    public static DateOnly GetLogicalDate(DateTimeOffset timestamp, int resetHour = DefaultResetHour)
    {
        var hour = NormalizeResetHour(resetHour);
        var shifted = timestamp.ToLocalTime().DateTime.AddHours(-hour);
        return DateOnly.FromDateTime(shifted);
    }

    public static string FormatResetHour(int resetHour) => $"{NormalizeResetHour(resetHour):D2}:00";

    public static string FormatDayHeader(DateOnly logicalDate, DateOnly currentLogicalDate)
    {
        var dow = logicalDate.DayOfWeek switch
        {
            DayOfWeek.Monday => "周一",
            DayOfWeek.Tuesday => "周二",
            DayOfWeek.Wednesday => "周三",
            DayOfWeek.Thursday => "周四",
            DayOfWeek.Friday => "周五",
            DayOfWeek.Saturday => "周六",
            DayOfWeek.Sunday => "周日",
            _ => string.Empty
        };

        var datePart = $"{logicalDate:yyyy-MM-dd} ({dow})";
        if (logicalDate == currentLogicalDate)
            return $"今天 · {datePart}";
        if (logicalDate == currentLogicalDate.AddDays(-1))
            return $"昨天 · {datePart}";
        return datePart;
    }

    /// <summary>
    /// Finds the latest recorded <see cref="RunHistoryItem"/> per script within <paramref name="logicalDate"/>.
    /// </summary>
    public static Dictionary<string, RunHistoryItem> GetLatestItemPerScriptForDay(
        IEnumerable<RunHistoryEntry> entries,
        DateOnly logicalDate,
        int resetHour = DefaultResetHour)
    {
        var latest = new Dictionary<string, RunHistoryItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            foreach (var item in entry.Items)
            {
                if (string.IsNullOrWhiteSpace(item.ScriptId))
                    continue;

                var itemTime = item.StartedAt != default ? item.StartedAt : entry.StartedAt;
                if (GetLogicalDate(itemTime, resetHour) != logicalDate)
                    continue;

                if (!latest.TryGetValue(item.ScriptId, out var existing) ||
                    IsNewer(item, existing))
                {
                    latest[item.ScriptId] = item;
                }
            }
        }

        return latest;
    }

    private static bool IsNewer(RunHistoryItem candidate, RunHistoryItem existing)
    {
        var cmpEnd = candidate.EndedAt.CompareTo(existing.EndedAt);
        if (cmpEnd != 0) return cmpEnd > 0;
        return candidate.StartedAt.CompareTo(existing.StartedAt) > 0;
    }
}
