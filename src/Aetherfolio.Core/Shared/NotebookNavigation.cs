namespace Aetherfolio.Core;

public enum NotebookKind
{
    Crafting, Gathering
}
public enum GatheringCompletion
{
    Unknown, Incomplete, Complete, NotTracked
}

/// <summary>Accumulates one complete progress read before its result is published.</summary>
public sealed class GatheringCompletionAccumulator
{
    private readonly GatheringCompletion[] values;
    private int nextIndex;

    public GatheringCompletionAccumulator(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        values = new GatheringCompletion[count];
    }

    public int Count => values.Length;
    public bool IsComplete => nextIndex == values.Length;

    public void Set(int index, GatheringCompletion value)
    {
        if (index != nextIndex || index >= values.Length || !Enum.IsDefined(value))
            throw new InvalidOperationException("Gathering progress must be accumulated in order.");
        values[index] = value;
        nextIndex++;
    }

    public IReadOnlyList<GatheringCompletion> Complete()
    {
        if (!IsComplete)
            throw new InvalidOperationException("Gathering progress is incomplete.");
        return Array.AsReadOnly((GatheringCompletion[])values.Clone());
    }
}

public enum NotebookBlockReason
{
    None, NotApplicable, Loading, IndexFailed, Unavailable, Incompatible, LoggedOut,
    Transition, Paused, Crafting, Gathering, Occupied, Combat, Casting, NotActivatable, Failed
}

[Flags]
public enum NotebookActivity
{
    None = 0, Crafting = 1, Gathering = 2, Occupied = 4, Combat = 8, Casting = 16, Transition = 32
}

public static class NotebookNavigation
{
    // 仅制作中的制作笔记已知会冲突。其他活动交给游戏Agent资格检查。
    public static NotebookBlockReason BlockedBy(NotebookKind kind, NotebookActivity activity)
        => (activity & NotebookActivity.Transition) != 0 ? NotebookBlockReason.Transition
        : kind == NotebookKind.Crafting && (activity & NotebookActivity.Crafting) != 0 ? NotebookBlockReason.Crafting
        : NotebookBlockReason.None;
}

/// <summary>8KiB 目录成员位图与独立的采集记录资格，不表示解锁、实时出现或玩家当前可以采集。</summary>
public sealed class GatheringNotebookIndex
{
    private readonly byte[] entries = new byte[8192];
    private readonly record struct Entry(ushort Id, bool? Recordable);
    private readonly Dictionary<uint, Entry[]> itemEntries = [];
    public bool HasRecordableEntries
    {
        get;
    }

    public GatheringNotebookIndex(IEnumerable<uint> itemIds)
    {
        foreach (var id in itemIds)
            if (id is > 0 and <= ushort.MaxValue)
                entries[id >> 3] |= (byte)(1 << (int)(id & 7));
    }

    public GatheringNotebookIndex(IEnumerable<(uint ItemId, ushort GatheringItemId)> values,
        Func<ushort, bool?>? recordable = null)
    {
        foreach (var (itemId, gatheringItemId) in values)
        {
            if (itemId is 0 or > ushort.MaxValue || gatheringItemId == 0)
                continue;
            entries[itemId >> 3] |= (byte)(1 << (int)(itemId & 7));
            var entry = new Entry(gatheringItemId, recordable?.Invoke(gatheringItemId));
            if (entry.Recordable == true)
                HasRecordableEntries = true;
            itemEntries[itemId] = itemEntries.TryGetValue(itemId, out var current)
                ? current.Append(entry).Distinct().OrderBy(x => x.Id).ToArray()
                : [entry];
        }
    }
    public bool Contains(uint itemId) => itemId is > 0 and <= ushort.MaxValue
        && (entries[itemId >> 3] & (1 << (int)(itemId & 7))) != 0;
    public IReadOnlyList<ushort> Entries(uint itemId)
        => itemEntries.GetValueOrDefault(itemId)?.Select(x => x.Id).ToArray() ?? [];

    // 目录成员不等于可记录。仅对可记录的 GatheringItem 查询角色进度；没有查询时只发布静态结论。
    public GatheringCompletion Completion(uint itemId, Func<ushort, bool>? gathered = null)
    {
        if (!itemEntries.TryGetValue(itemId, out var rows))
            return GatheringCompletion.Unknown;
        var result = GatheringCompletion.NotTracked;
        foreach (var entry in rows)
        {
            if (entry.Recordable == false)
                continue;
            if (entry.Recordable is null || gathered is null)
                result = GatheringCompletion.Unknown;
            else if (gathered(entry.Id))
                return GatheringCompletion.Complete;
            else if (result != GatheringCompletion.Unknown)
                result = GatheringCompletion.Incomplete;
        }
        return result;
    }
    public IEnumerable<uint> ItemIds => itemEntries.Keys.Order();
}
