using Aetherfolio.Core;

using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

/// <summary>只读静态Excel表；数据缺失或未核实的编码返回未知，不推断全天可采。</summary>
internal static class GatheringScheduleReader
{
    public static GatheringSchedule Read(ExcelModule excel, uint pointId)
    {
        if (pointId == 0 || !excel.GetSheet<GatheringPointTransient>().TryGetRow(pointId, out var row))
            return GatheringSchedule.Unknown;
        if (row.GatheringRarePopTimeTable.RowId == 0)
            return Decode(row.EphemeralStartTime, row.EphemeralEndTime, 0, [], []);
        if (!row.GatheringRarePopTimeTable.IsValid)
            return GatheringSchedule.Unknown;
        var rare = row.GatheringRarePopTimeTable.Value;
        return Decode(row.EphemeralStartTime, row.EphemeralEndTime, rare.RowId,
            rare.StartTime.ToArray(), rare.Duration.ToArray());
    }

    internal static GatheringSchedule Decode(ushort ephemeralStart, ushort ephemeralEnd, uint rareId,
        IReadOnlyList<ushort> starts, IReadOnlyList<ushort> durations)
    {
        // 两个字段都为65535才表示没有限时刷新时段；单边缺失不能当作普通节点。
        if (ephemeralStart != ushort.MaxValue || ephemeralEnd != ushort.MaxValue)
        {
            if (rareId != 0 || !TryClock(ephemeralStart, false, out var start)
                || !TryClock(ephemeralEnd, true, out var end))
                return GatheringSchedule.Unknown;
            // 已核实的时段数据将 0→0 解释为全天；其他相同时刻的语义未核实。
            if (start == end && start != 0)
                return GatheringSchedule.Unknown;
            var duration = end > start ? end - start : 1440 - start + end;
            return GatheringSchedule.Create(GatheringScheduleKind.Ephemeral, [new(start, duration)]);
        }
        if (rareId == 0)
            return GatheringSchedule.NoTimeRestriction;
        if (starts.Count != 3 || durations.Count != 3)
            return GatheringSchedule.Unknown;
        var windows = new List<GatheringTimeWindow>(3);
        for (var i = 0; i < 3; i++)
        {
            if (starts[i] == ushort.MaxValue && durations[i] == 0)
                continue;
            if (!TryClock(starts[i], false, out var start))
                return GatheringSchedule.Unknown;
            // 已核实的非零 Duration 编码 160/300 分别对应 120/180 分钟；不能把它们按标准时钟直接解码。
            // 新增编码须另行核实。
            var duration = durations[i] switch
            {
                160 => 120,
                300 => 180,
                _ => 0
            };
            if (duration == 0)
                return GatheringSchedule.Unknown;
            windows.Add(new(start, duration));
        }
        return windows.Count == 0 ? GatheringSchedule.Unknown : GatheringSchedule.Create(GatheringScheduleKind.Timed, windows);
    }

    private static bool TryClock(ushort raw, bool allowEndOfDay, out int minute)
    {
        minute = 0;
        if (allowEndOfDay && raw == 2400)
        {
            minute = 1440;
            return true;
        }
        if (raw / 100 >= 24 || raw % 100 >= 60)
            return false;
        minute = raw / 100 * 60 + raw % 100;
        return true;
    }
}
