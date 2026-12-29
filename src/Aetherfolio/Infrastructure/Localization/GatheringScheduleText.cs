using System.Globalization;

using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

/// <summary>详情与材料来源复制共用格式；仅在显示/导出时构造短文本，不另存全量时段字符串。</summary>
public static class GatheringScheduleText
{
    public static string Format(GatheringSchedule schedule, TextLocalizer text)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(text);
        if (schedule.Kind == GatheringScheduleKind.Unknown)
            return text.T("info.gatheringTimeUnknown");
        if (schedule.Kind == GatheringScheduleKind.NoTimeRestriction)
            return text.T("info.gatheringTimeUnrestricted");
        return text.T(schedule.Kind == GatheringScheduleKind.Ephemeral
            ? "info.gatheringTimeEphemeral" : "info.gatheringTimeTimed", new
            {
                times = Times(schedule, text, false)
            });
    }

    /// <summary>列表表头已标ET；整点省略:00。多来源保留首组限时时段，并明确还有其他组，不能合并成统一开放时间。</summary>
    public static (string Text, bool Restricted) Summary(IReadOnlyList<ItemGatheringSource> sources, TextLocalizer text)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(text);
        var schedules = new HashSet<(GatheringScheduleKind Kind, GatheringTimeWindow? First,
            GatheringTimeWindow? Second, GatheringTimeWindow? Third)>();
        GatheringSchedule? primary = null;
        foreach (var source in sources)
        {
            var schedule = source.Schedule;
            GatheringTimeWindow? At(int index) => index < schedule.Windows.Count ? schedule.Windows[index] : null;
            if (!schedules.Add((schedule.Kind, At(0), At(1), At(2))))
                continue;
            if (primary is null || primary.Kind == GatheringScheduleKind.Unknown
                || primary.Kind == GatheringScheduleKind.NoTimeRestriction
                    && schedule.Kind is GatheringScheduleKind.Timed or GatheringScheduleKind.Ephemeral)
                primary = schedule;
        }
        primary ??= GatheringSchedule.Unknown;
        var restricted = primary.Kind is GatheringScheduleKind.Timed or GatheringScheduleKind.Ephemeral;
        var value = restricted ? Times(primary, text, true) : text.T(primary.Kind == GatheringScheduleKind.Unknown
            ? "gatheringNotebook.timeUnknown" : "gatheringNotebook.timeUnrestricted");
        if (schedules.Count > 1)
            value = text.T("gatheringNotebook.timeAdditional", new
            {
                times = value,
                count = schedules.Count - 1
            });
        return (value, restricted);
    }

    /// <summary>表头搜索同时接受列表可见摘要与旧版持久化的时段键。</summary>
    public static string SummarySearchText(IReadOnlyList<ItemGatheringSource> sources, TextLocalizer text,
        string compatibilityValue)
    {
        ArgumentNullException.ThrowIfNull(compatibilityValue);
        var summary = Summary(sources, text).Text;
        // The visible summary uses an en dash. Keep an ASCII-dash alias so a normal
        // keyboard query such as `10-12` matches without requiring the typographic glyph.
        var asciiDashSummary = summary.Replace('–', '-').Replace('—', '-');
        var searchText = string.Equals(summary, asciiDashSummary, StringComparison.Ordinal)
            ? summary : summary + " " + asciiDashSummary;
        return compatibilityValue.Length == 0 ? searchText : searchText + " " + compatibilityValue;
    }

    public static string FilterText(IReadOnlyList<ItemGatheringSource> sources, TextLocalizer text)
        => SummarySearchText(sources, text, StableFilterKey(sources));

    public static string StableFilterKey(IReadOnlyList<ItemGatheringSource> sources)
        => string.Join("|", sources.Select(source => source.Schedule.Kind + ":" +
            string.Join(",", source.Schedule.Windows.Select(window => window.StartMinute.ToString("D4", CultureInfo.InvariantCulture)
                + "/" + window.DurationMinutes.ToString(CultureInfo.InvariantCulture))))
            .Order(StringComparer.Ordinal));

    private static string Times(GatheringSchedule schedule, TextLocalizer text, bool compact)
    {
        var times = string.Join(" / ", schedule.Windows.Select(window =>
        {
            if (window.DurationMinutes == 1440)
                return text.T("info.gatheringTimeAllDay");
            var end = window.StartMinute + window.DurationMinutes;
            return text.T(end > 1440 ? "info.gatheringTimeNextDay" : "info.gatheringTimeRange", new
            {
                start = Clock(window.StartMinute, compact),
                end = Clock(end == 1440 ? 1440 : window.EndMinute, compact)
            });
        }));
        return times;
    }

    private static string Clock(int minute, bool compact) => (minute / 60).ToString("00", CultureInfo.InvariantCulture)
        + (compact && minute % 60 == 0 ? "" : ":" + (minute % 60).ToString("00", CultureInfo.InvariantCulture));
}
