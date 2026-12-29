namespace Aetherfolio.Core;

public readonly record struct InventorySlotAddress(int Page, int Slot);

/// <summary>向量下标是显示次序，Page/Slot 指向原始存储；必须是完整置换，不能猜空格位置。</summary>
public static class InventoryDisplayOrder
{
    public static IReadOnlyList<StorageContainer> Map(IReadOnlyList<StorageContainer> bags,
        IReadOnlyList<InventorySlotAddress> order)
    {
        if (bags.Count != 4 || order.Count != 140 || bags.Select(x => x.Container).Distinct().Count() != 4
            || bags.Any(x => x.Source != "current" || x.Owner != 0 || x.Container > 3 || x.Capacity != 35
                || !x.IsComplete || x.PositionKind != SlotPositionKind.Storage || x.Slots.Count != 35
                || x.Quality is not (DataQuality.Fresh or DataQuality.Stale))
            || order.Any(x => x.Page is < 0 or > 3 || x.Slot is < 0 or > 34)
            || order.Distinct().Count() != 140)
            throw new InvalidDataException("Invalid inventory display permutation.");
        var sources = bags.OrderBy(x => x.Container).Select(x => x.Layout()).ToArray();
        var quality = bags.All(x => x.Quality == DataQuality.Fresh) ? DataQuality.Fresh : DataQuality.Stale;
        return Array.AsReadOnly(Enumerable.Range(0, 4).Select(page => new StorageContainer("current", 0, (uint)page, 35,
            quality, true, SlotPositionKind.Display, Enumerable.Range(0, 35).Select(slot =>
            {
                var address = order[page * 35 + slot];
                return sources[address.Page][address.Slot]! with
                {
                    Index = slot,
                    RawBagSlot = sources[address.Page][address.Slot]!.Item.HasValue ? address : null
                };
            }))).ToArray());
    }
}
