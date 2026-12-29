namespace Aetherfolio.Core;

public enum GatheringScheduleKind
{
    Unknown, NoTimeRestriction, Timed, Ephemeral
}

/// <summary>艾欧泽亚日内分钟；结束时刻可能跨午夜。只表示静态时段，不表示节点当前可采。</summary>
public readonly record struct GatheringTimeWindow(int StartMinute, int DurationMinutes)
{
    public int EndMinute => (StartMinute + DurationMinutes) % 1440;
    public bool IsValid => StartMinute is >= 0 and < 1440 && DurationMinutes is > 0 and <= 1440;
}

/// <summary>每个节点共享的不可变时段，最多三段；随物品知识索引释放，不持有Lumina行或原生对象。</summary>
public sealed class GatheringSchedule
{
    public static GatheringSchedule Unknown { get; } = new(GatheringScheduleKind.Unknown, []);
    public static GatheringSchedule NoTimeRestriction { get; } = new(GatheringScheduleKind.NoTimeRestriction, []);
    public GatheringScheduleKind Kind
    {
        get;
    }
    public IReadOnlyList<GatheringTimeWindow> Windows
    {
        get;
    }

    private GatheringSchedule(GatheringScheduleKind kind, GatheringTimeWindow[] windows)
    {
        Kind = kind;
        Windows = Array.AsReadOnly(windows);
    }

    public static GatheringSchedule Create(GatheringScheduleKind kind, IReadOnlyList<GatheringTimeWindow> windows)
    {
        if (kind is not (GatheringScheduleKind.Timed or GatheringScheduleKind.Ephemeral)
            || windows.Count is < 1 or > 3 || (kind == GatheringScheduleKind.Ephemeral && windows.Count != 1)
            || windows.Any(x => !x.IsValid))
            throw new InvalidDataException("Invalid gathering schedule.");
        return new(kind, windows.Distinct().OrderBy(x => x.StartMinute).ToArray());
    }
}
