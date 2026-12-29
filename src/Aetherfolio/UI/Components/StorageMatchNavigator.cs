using Aetherfolio.Core;

namespace Aetherfolio.UI;

internal readonly record struct StorageMatchTarget(string Source, int Owner, ItemKey Item, uint? Container = null, int? Slot = null,
    int? PreviewIndex = null, SlotPositionKind PositionKind = SlotPositionKind.Display);

/// <summary>只导航可见储物处内的命中；示意图标使用独立索引，不冒充真实格位。</summary>
internal sealed class StorageMatchNavigator
{
    public IReadOnlyList<StorageMatchTarget> Targets { get; private set; } = [];
    public int Index { get; private set; } = -1;
    public StorageMatchTarget? Pending
    {
        get; private set;
    }
    public StorageMatchTarget? Current => Index >= 0 && Index < Targets.Count ? Targets[Index] : null;

    public static bool CanLocate(StorageLocation location)
        => location.Source == "armory"
            ? location.Owner == 0 && (uint)location.Slot < ArmoryInventory.Capacity(location.Container)
                && location.PositionKind is SlotPositionKind.Display or SlotPositionKind.Storage
            : location.PositionKind == SlotPositionKind.Display;

    // 绘制与匹配共用五列布局，值为游戏原始槽号。null 仅用于首行留白，不是装备槽。
    public static IReadOnlyList<int?> EquippedGrid
    {
        get;
    } = Array.AsReadOnly<int?>(
    [
        0, 1, 13, null, null, // 主手、副手、灵魂水晶
        2, 3, 4, 6, 7,        // 头、身、手、腿、脚（跳过废弃腰带）
        8, 9, 10, 11, 12      // 耳、颈、腕、右戒指、左戒指
    ]);

    private static IEnumerable<StorageSlot> EquippedSlots(StorageContainer equipment)
    {
        var cells = equipment.Layout();
        foreach (var index in EquippedGrid)
            if (index is { } slot && slot < cells.Count && cells[slot] is { } cell)
                yield return cell;
    }

    // 使用快照中的部位顺序，真实存储格不混入示意导航。
    public static IEnumerable<StorageContainer> Pages(IEnumerable<StorageContainer> containers)
        => containers.Where(x => x.Source == "armory" ? ArmoryInventory.IsPage(x)
            : x.PositionKind == SlotPositionKind.Display && x.Container is not (2001 or 12001 or 12002));

    public void Update(IEnumerable<StorageContainer> containers, IReadOnlySet<ItemKey> matching,
        IReadOnlyDictionary<(string Source, int Owner), StorageIllustrativeGroup> previews)
    {
        var prior = Current;
        var result = new List<StorageMatchTarget>();
        foreach (var owner in containers.GroupBy(x => (x.Source, x.Owner)))
        {
            foreach (var bag in Pages(owner))
                AddSlots(bag, bag.Source == "equipped" ? EquippedSlots(bag) : bag.Slots);
            foreach (var market in owner.Where(x => x.Container == RetainerMarketSnapshot.ContainerId && !x.RosterListings.HasValue))
                AddSlots(market, market.Slots);
            if (previews.TryGetValue(owner.Key, out var group))
                for (var i = 0; i < group.Cells.Count; i++)
                    if (matching.Contains(group.Cells[i].Item))
                        result.Add(new(group.Source, group.Owner, group.Cells[i].Item, PreviewIndex: i));
            foreach (var crystals in owner.Where(x => x.PositionKind == SlotPositionKind.Display && x.Container is 2001 or 12001))
                AddSlots(crystals, crystals.Slots.OrderBy(x => x.Index % 6 * 3 + x.Index / 6));
        }
        Targets = result.AsReadOnly();
        Index = prior is { } previous ? result.IndexOf(previous) : -1;
        if (Pending is { } pending && !result.Contains(pending))
            Pending = null;

        void AddSlots(StorageContainer bag, IEnumerable<StorageSlot> slots)
        {
            foreach (var slot in slots)
                if (!slot.Excluded && slot.Item is { } item && matching.Contains(item))
                    result.Add(new(bag.Source, bag.Owner, item, bag.Container, slot.Index, PositionKind: bag.PositionKind));
        }
    }

    public void Move(int direction)
    {
        if (Targets.Count == 0)
            return;
        Index = Index < 0 ? direction < 0 ? Targets.Count - 1 : 0
            : (Index + (direction < 0 ? Targets.Count - 1 : 1)) % Targets.Count;
        Pending = Current;
    }

    public void Locate()
    {
        if (Targets.Count == 0)
            return;
        if (Index < 0)
            Index = 0;
        Pending = Current;
    }

    public bool Consume(StorageMatchTarget target)
    {
        if (Pending != target)
            return false;
        Pending = null;
        return true;
    }

    public void Reset()
    {
        Targets = [];
        Index = -1;
        Pending = null;
    }
}
