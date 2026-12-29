namespace Aetherfolio.Core;

/// <summary>同一库存事实的容量投影，与物品筛选、标签、优化规则和分页无关。</summary>
public static class InventoryCapacity
{
    internal static InventoryStorageKey? StorageKey(StorageContainer c) => c.Source switch
    {
        "current" when c.Owner == 0 && c.Container <= 3 => new("current"),
        "retainer" when c.Owner > 0 && (c.Container is >= 10000 and <= 10006 or 12999) => new("retainer", c.Owner),
        "saddlebag" when c.Owner == 0 && c.Container is 4000 or 4001 => new("saddlebag"),
        "saddlebag" when c.Owner == 0 && c.Container is 4100 or 4101 => new("saddlebag", Extra: true),
        _ => null,
    };
    internal static IEnumerable<(InventoryStorageKey Store, StorageLocation Location, StorageLocation? Raw)> PlanningStacks(
        IEnumerable<StorageContainer> storage)
    {
        foreach (var c in storage)
        {
            if (StorageKey(c) is not { } store || c.Quality is not (DataQuality.Fresh or DataQuality.Stale))
                continue;
            foreach (var slot in c.Slots)
            {
                if (slot.Item is not { } item || slot.Excluded)
                    continue;
                var location = new StorageLocation(c.Source, c.Owner, c.Container, slot.Index, slot.Quantity, item, c.Quality, c.PositionKind);
                StorageLocation? raw = null;
                if (c.IsComplete && c.Quality == DataQuality.Fresh && ValidCapacity(c))
                {
                    if (c.PositionKind == SlotPositionKind.Storage)
                        raw = location;
                    else if (store.Source == "current" && c.PositionKind == SlotPositionKind.Display && slot.RawBagSlot is { } address)
                        raw = location with
                        {
                            Container = (uint)address.Page,
                            Slot = address.Slot,
                            PositionKind = SlotPositionKind.Storage
                        };
                }
                yield return (store, location, raw);
            }
        }
    }

    /// <summary>普通仓投影不含在售、装备、时间等无关事实；同量换格和可信度变化仍失效。</summary>
    public static bool SamePlanningFacts(IReadOnlyList<StorageContainer> before, IReadOnlyList<StorageContainer> after)
    {
        if (ReferenceEquals(before, after))
            return true;
        return before.Where(c => StorageKey(c) != null).SequenceEqual(
            after.Where(c => StorageKey(c) != null), new PlanningComparer());
    }

    private sealed class PlanningComparer : IEqualityComparer<StorageContainer>
    {
        public bool Equals(StorageContainer? x, StorageContainer? y) => ReferenceEquals(x, y)
            || x != null && y != null && x.Source == y.Source && x.Owner == y.Owner && x.Container == y.Container
            && x.Capacity == y.Capacity && x.PositionKind == y.PositionKind && x.IsComplete == y.IsComplete
            && x.Quality == y.Quality && x.Slots.SequenceEqual(y.Slots);
        public int GetHashCode(StorageContainer value) => HashCode.Combine(value.Source, value.Owner, value.Container);
    }

    internal static bool MatchesSource(InventoryStorageKey key, InventorySourceFilter filter) => filter switch
    {
        InventorySourceFilter.All => true,
        InventorySourceFilter.Current => key.Source == "current",
        InventorySourceFilter.Retainers => key.Source == "retainer",
        InventorySourceFilter.Saddlebags => key.Source == "saddlebag",
        _ => false,
    };
    internal static bool ValidCapacity(StorageContainer c) => c.Source switch
    {
        "current" or "saddlebag" => c.Capacity == 35 && c.PositionKind is SlotPositionKind.Storage or SlotPositionKind.Display,
        "retainer" when c.Container == 12999 => c.Capacity == 175 && c.PositionKind == SlotPositionKind.Unknown,
        "retainer" => c.PositionKind switch
        {
            SlotPositionKind.Storage => c.Capacity == 25,
            SlotPositionKind.Display => c.Capacity == 35 && c.Container <= 10004,
            _ => false,
        },
        _ => false,
    };
    public static IReadOnlyList<StorageUsage> Calculate(IEnumerable<StorageContainer> storage,
        IEnumerable<int> retainerOwners, CancellationToken token = default)
    {
        var orderedOwners = retainerOwners.Where(x => x > 0).Distinct().ToArray();
        var ownerOrder = new InventoryOwnerOrder(orderedOwners);
        var all = storage.ToArray();
        if (all.Select(x => (x.Source, x.Owner, x.Container)).Distinct().Count() != all.Length)
            throw new InvalidDataException("Duplicate storage container.");
        var selected = all.Where(c => StorageKey(c) is not null).ToArray();
        if (selected.Any(c => !ValidCapacity(c) || !Enum.IsDefined(c.Quality)
            || c.Slots.Any(s => s.Item is null && s.Quantity > 0 && !s.Excluded)))
            throw new InvalidDataException("Invalid storage layout.");
        var grouped = selected.GroupBy(c => StorageKey(c)!.Value).ToDictionary(g => g.Key, g => g.ToArray());
        var keys = ownerOrder.Order(
            new[] { new InventoryStorageKey("current"), new("saddlebag") }
                .Concat(orderedOwners.Select(x => new InventoryStorageKey("retainer", x)))
                .Concat(grouped.Keys).Distinct(),
            k => k.Source, k => k.Owner).ThenBy(k => k.Extra).ToArray();
        var usage = new List<StorageUsage>();
        foreach (var key in keys)
        {
            token.ThrowIfCancellationRequested();
            var containers = grouped.GetValueOrDefault(key) ?? [];
            var capacity = key.Source == "current" ? 140 : key.Source == "retainer" ? 175 : 70;
            var occupied = 0;
            var empty = 0;
            var readable = containers.Where(c => c.Quality is DataQuality.Fresh or DataQuality.Stale).ToArray();
            var positioned = readable.Where(c => c.PositionKind != SlotPositionKind.Unknown).ToArray();
            // 数量摘要的175行是查询记录，不能当真实格位或与位置快照重复计数。
            if (containers.Any(c => c.Container == 12999) && containers.Length != 1
                || containers.Select(c => c.PositionKind).Distinct().Count() > 1)
                throw new InvalidDataException("Mixed storage layouts.");
            if (positioned.Sum(c => c.Capacity) > capacity)
                throw new InvalidDataException("Invalid storage capacity.");
            foreach (var c in positioned)
                foreach (var slot in c.Layout())
                {
                    token.ThrowIfCancellationRequested();
                    if (slot is { Item: not null } || slot?.Excluded == true)
                        occupied++;
                    else if (slot is not null)
                        empty++;
                }
            usage.Add(new(key, capacity, occupied, empty, capacity - occupied - empty,
                positioned.Length == 0 ? containers.Any(c => c.Quality == DataQuality.Unavailable) ? DataQuality.Unavailable : DataQuality.Unknown : positioned.All(c => c.Quality == DataQuality.Fresh) ? DataQuality.Fresh : DataQuality.Stale));
        }
        return Array.AsReadOnly(usage.ToArray());
    }
}
