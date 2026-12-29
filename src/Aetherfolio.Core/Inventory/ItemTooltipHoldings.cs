namespace Aetherfolio.Core;

public sealed record ItemTooltipHolding(string Source, int Owner, long? Nq, long? Hq, bool ForSale = false, bool Estimated = false)
{
    public long? Total => Nq is null && Hq is null ? null : checked(Nq.GetValueOrDefault() + Hq.GetValueOrDefault());
}

/// <summary>
/// 按物品及持有者汇总已发布库存，页码与位置精度不参与分组。只在库存改变时构建，
/// 悬停只做物品键查询；不保留槽位、角色名称或原始容器。
/// </summary>
public sealed class ItemTooltipHoldingsIndex
{
    private readonly IReadOnlyDictionary<uint, ItemTooltipHolding[]> items;

    public ItemTooltipHoldingsIndex(IEnumerable<StorageContainer> storage, IReadOnlyList<int>? retainerOrder = null)
    {
        var ownerOrder = new InventoryOwnerOrder(retainerOrder ?? []);

        var totals = new Dictionary<(uint Item, string Source, int Owner, bool ForSale, bool Estimated), (long? Nq, long? Hq)>();
        var containers = new HashSet<(string Source, int Owner, uint Container)>();
        var slots = 0;
        foreach (var container in storage)
        {
            if (container.Quality is not (DataQuality.Fresh or DataQuality.Stale)
                || container.Source is not ("current" or "retainer" or "saddlebag" or "armory" or "equipped")
                || (container.Source == "retainer" ? container.Owner <= 0 : container.Owner != 0))
                continue;
            if (!containers.Add((container.Source, container.Owner, container.Container)))
                throw new InvalidDataException("Duplicate tooltip storage container.");
            foreach (var slot in container.Slots)
            {
                if (++slots > 10_000)
                    throw new InvalidDataException("Tooltip inventory exceeds the slot budget.");
                if (slot.Excluded || slot.Item is not { } item)
                    continue;
                var key = (item.ItemId, container.Source, container.Owner,
                    container.Source == "retainer" && container.Container == RetainerMarketSnapshot.ContainerId,
                    container.RosterListings.HasValue);
                var (nq, hq) = totals.GetValueOrDefault(key);
                if (item.IsHQ)
                    hq = checked(hq.GetValueOrDefault() + slot.Quantity);
                else
                    nq = checked(nq.GetValueOrDefault() + slot.Quantity);
                totals[key] = (nq, hq);
            }
        }
        items = totals.GroupBy(x => x.Key.Item).ToDictionary(x => x.Key,
            x => ownerOrder.Order(
                x.Select(y => new ItemTooltipHolding(y.Key.Source, y.Key.Owner, y.Value.Nq, y.Value.Hq, y.Key.ForSale, y.Key.Estimated)),
                y => y.Source, y => y.Owner).ThenBy(y => y.ForSale).ToArray());
    }

    public IReadOnlyList<ItemTooltipHolding> Read(uint itemId, InventorySnapshot inventory)
    {
        var rows = items.GetValueOrDefault(itemId) ?? [];
        var nq = inventory.GetCount(new(itemId)).Quantity;
        var hq = inventory.GetCount(new(itemId, true)).Quantity;
        if (nq is null && hq is null)
            return Array.AsReadOnly(rows);
        var current = rows.FirstOrDefault(x => x.Source == "current");
        var merged = new ItemTooltipHolding("current", 0, nq ?? current?.Nq, hq ?? current?.Hq);
        var otherSources = rows.Where(x => x.Source != "current").ToArray();
        if (merged.Total is 0)
            return Array.AsReadOnly(otherSources);
        return Array.AsReadOnly(new[] { merged }.Concat(rows.Where(x => x.Source != "current")).ToArray());
    }
}
