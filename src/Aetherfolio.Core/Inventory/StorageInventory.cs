namespace Aetherfolio.Core;

public enum InventorySourceFilter
{
    Current, Retainers, All, Saddlebags, Armory, Equipped
}
public enum SlotPositionKind
{
    Storage, Display, Unknown
}
public sealed record StorageSlot(int Index, ItemKey? Item, long Quantity, bool Excluded = false)
{
    // 仅完整置换可附带原始背包地址；不持久化显示投影。
    internal InventorySlotAddress? RawBagSlot
    {
        get; init;
    }
    // 仅兵装库显示序投影使用，不作为主包的规划或提取地址。
    internal int? RawArmorySlot
    {
        get; init;
    }
}
public sealed record StorageLocation(string Source, int Owner, uint Container, int Slot, long Quantity,
    ItemKey Item, DataQuality Quality, SlotPositionKind PositionKind)
{
    internal int? RawArmorySlot
    {
        get; init;
    }
    public bool IsMarketEstimate => Source == "retainer" && Container == RetainerMarketSnapshot.ContainerId
        && PositionKind == SlotPositionKind.Unknown;
}

/// <summary>已知槽位与未知空洞分开。缓存缺行不能证明空格；过滤始终保留原始索引。</summary>
public sealed class StorageContainer
{
    public string Source
    {
        get;
    }
    public int Owner
    {
        get;
    }
    public uint Container
    {
        get;
    }
    public int Capacity
    {
        get;
    }
    public DataQuality Quality
    {
        get;
    }
    public bool IsComplete
    {
        get;
    }
    public SlotPositionKind PositionKind
    {
        get;
    }
    public IReadOnlyList<StorageSlot> Slots
    {
        get;
    }
    public int OccupiedSlots
    {
        get;
    }
    // 仅雇员名单提供的挂单数。它可以独立存在，不代表读到了任何槽位或道具。
    public int? RosterListings
    {
        get; init;
    }
    public StorageContainer(string source, int owner, uint container, int capacity, DataQuality quality,
        bool complete, SlotPositionKind positionKind, IEnumerable<StorageSlot> slots)
    {
        var frozen = slots.ToArray();
        if (capacity is < 1 or > 175 || frozen.Any(x => x.Index < 0 || x.Index >= capacity || x.Quantity < 0
            || x.Item is { ItemId: 0 } || x.Item.HasValue && x.Quantity == 0)
            || frozen.Select(x => x.Index).Distinct().Count() != frozen.Length)
            throw new InvalidDataException("Invalid storage slots.");
        Source = source;
        Owner = owner;
        Container = container;
        Capacity = capacity;
        Quality = quality;
        IsComplete = complete;
        PositionKind = positionKind;
        OccupiedSlots = frozen.Count(x => x.Item.HasValue);
        Slots = Array.AsReadOnly(frozen.OrderBy(x => x.Index).ToArray());
    }
    public IReadOnlyList<StorageSlot?> Layout()
    {
        // 构造时已按格号排序、去重校验并冻结；满页无需每帧再为每个部位复制一份数组。
        if (Slots.Count == Capacity)
            return Slots;
        var cells = new StorageSlot?[Capacity];
        foreach (var slot in Slots)
            cells[slot.Index] = slot;
        // 只有完整扫描中的缺格才可补为空；缓存未知格继续使用 null。
        if (IsComplete)
            for (var i = 0; i < cells.Length; i++)
                cells[i] ??= new(i, null, 0);
        return Array.AsReadOnly(cells);
    }
    public IEnumerable<StorageLocation> Locations => Slots.Where(x => x.Item.HasValue && !x.Excluded)
        .Select(x => new StorageLocation(Source, Owner, Container, x.Index, x.Quantity, x.Item!.Value, Quality, PositionKind)
        {
            RawArmorySlot = x.RawArmorySlot
        });
}
