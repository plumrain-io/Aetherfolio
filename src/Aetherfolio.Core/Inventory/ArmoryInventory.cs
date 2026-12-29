namespace Aetherfolio.Core;

/// <summary>当前角色兵装库。独立于主包容量、材料快照及身上装备；不含已废弃的腰带页。</summary>
public static class ArmoryInventory
{
    public static ReadOnlySpan<uint> Containers => [3500, 3200, 3201, 3202, 3203, 3205, 3206, 3207, 3208, 3209, 3300, 3400];
    public const int MaximumSlots = 9 * 35 + 2 * 50 + 26;

    public static int Capacity(uint container) => container switch
    {
        3500 or 3300 => 50,
        3400 => 26,
        >= 3200 and <= 3203 or >= 3205 and <= 3209 => 35,
        _ => 0
    };

    public static bool IsPage(StorageContainer page)
        => page.Source == "armory" && page.Owner == 0 && Capacity(page.Container) == page.Capacity
            && page.PositionKind is SlotPositionKind.Storage or SlotPositionKind.Display;

    // 一个部位就是一个容器。排序不完整时原样保留存储格，不能压缩空位或跨部位取格。
    public static StorageContainer Present(StorageContainer page, IReadOnlyList<InventorySlotAddress>? order)
    {
        if (!IsPage(page) || page.PositionKind != SlotPositionKind.Storage || !page.IsComplete
            || page.Slots.Count != page.Capacity || order?.Count != page.Capacity)
            return page;

        Span<bool> seen = stackalloc bool[page.Capacity];
        seen.Clear();
        var cells = new StorageSlot[page.Capacity];
        for (var i = 0; i < cells.Length; i++)
        {
            var address = order[i];
            if (address.Page != 0 || (uint)address.Slot >= page.Capacity || seen[address.Slot])
                return page;
            seen[address.Slot] = true;
            var raw = page.Slots[address.Slot];
            cells[i] = raw with
            {
                Index = i,
                RawArmorySlot = raw.Item.HasValue ? address.Slot : null
            };
        }
        return new(page.Source, page.Owner, page.Container, page.Capacity, page.Quality, true, SlotPositionKind.Display, cells);
    }

    public static bool IsCompleteFresh(IEnumerable<StorageContainer> storage)
    {
        var pages = new HashSet<uint>();
        foreach (var page in storage)
        {
            if (page.Source != "armory" || page.Owner != 0)
                continue;
            if (page.Quality != DataQuality.Fresh || !page.IsComplete || !IsPage(page)
                || !pages.Add(page.Container))
                return false;
        }
        return pages.Count == Containers.Length;
    }
}
