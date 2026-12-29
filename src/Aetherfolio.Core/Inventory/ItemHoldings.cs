namespace Aetherfolio.Core;

public sealed record CachedOwnerHolding(int Owner, long KnownQuantity, bool Estimated = false);
public sealed record ItemHoldings(InventoryCount Current, long? RetainersKnownQuantity,
    IReadOnlyList<CachedOwnerHolding> Retainers)
{
    public long? EquippedKnownQuantity
    {
        get; init;
    }
    public long? ArmoryKnownQuantity
    {
        get; init;
    }
    public bool MarketEstimated => RetainerMarkets.Any(x => x.Estimated);
    public long? RetainerMarketKnownQuantity
    {
        get; init;
    }
    public IReadOnlyList<CachedOwnerHolding> RetainerMarkets { get; init; } = [];
    public long? SaddlebagKnownQuantity
    {
        get; init;
    }
    public long? NormalSaddlebagKnownQuantity
    {
        get; init;
    }
    public long? PremiumSaddlebagKnownQuantity
    {
        get; init;
    }
    /// <summary>当前角色快照与所属雇员缓存分开；历史已知数量不代表当前上下界，缺行永不补零。</summary>
    public static ItemHoldings Read(ItemKey item, InventorySnapshot snapshot, IEnumerable<StorageContainer> storage)
    {
        var containers = storage.Where(x => x.Source == "retainer" && x.Owner > 0
            || x.Owner == 0 && x.Source is "saddlebag" or "armory" or "equipped").ToArray();
        if (containers.Select(x => (x.Source, x.Owner, x.Container)).Distinct().Count() != containers.Length)
            throw new InvalidDataException("Duplicate storage container.");
        return FromLocations(snapshot.GetCount(item), containers.SelectMany(x => x.Locations).Where(x => x.Item == item),
            ArmoryInventory.IsCompleteFresh(containers), EquippedInventory.IsCompleteFresh(containers));
    }

    // 调用方已按ItemKey分组。浏览索引只遍历该物品的位置，不为目录每一行重扫所有容器。
    internal static ItemHoldings FromLocations(InventoryCount current, IEnumerable<StorageLocation> locations,
        bool armoryComplete, bool equippedComplete)
    {
        var knownLocations = locations.Where(x => x.Quality is DataQuality.Fresh or DataQuality.Stale).ToArray();
        // 目录多数物品没有持有位置，不为每个空行创建所有来源的筛选、分组和数组。
        if (knownLocations.Length == 0)
            return new(current, null, [])
            {
                EquippedKnownQuantity = equippedComplete ? 0L : null,
                ArmoryKnownQuantity = armoryComplete ? 0L : null
            };
        var owners = knownLocations.Where(x => x.Source == "retainer" && x.Owner > 0 && x.Container != RetainerMarketSnapshot.ContainerId)
            .GroupBy(x => x.Owner).OrderBy(x => x.Key)
            .Select(x => new CachedOwnerHolding(x.Key, x.Sum(y => y.Quantity))).ToArray();
        var market = knownLocations.Where(x => x.Source == "retainer" && x.Owner > 0 && x.Container == RetainerMarketSnapshot.ContainerId)
            .GroupBy(x => x.Owner).OrderBy(x => x.Key)
            .Select(x => new CachedOwnerHolding(x.Key, x.Sum(y => y.Quantity), x.Any(y => y.IsMarketEstimate))).ToArray();
        var saddle = knownLocations.Where(x => x.Source == "saddlebag" && x.Owner == 0).ToArray();
        long? Quantity(IEnumerable<StorageLocation> rows)
        {
            var values = rows.ToArray();
            return values.Length == 0 ? null : values.Sum(x => x.Quantity);
        }
        return new(current, owners.Length == 0 ? null : owners.Sum(x => x.KnownQuantity), Array.AsReadOnly(owners))
        {
            EquippedKnownQuantity = Quantity(knownLocations.Where(x => x.Source == "equipped" && x.Owner == 0))
                ?? (equippedComplete ? 0L : null),
            ArmoryKnownQuantity = Quantity(knownLocations.Where(x => x.Source == "armory" && x.Owner == 0))
                ?? (armoryComplete ? 0L : null),
            RetainerMarkets = Array.AsReadOnly(market),
            RetainerMarketKnownQuantity = market.Length == 0 ? null : market.Sum(x => x.KnownQuantity),
            SaddlebagKnownQuantity = Quantity(saddle),
            NormalSaddlebagKnownQuantity = Quantity(saddle.Where(x => x.Container is 4000 or 4001)),
            PremiumSaddlebagKnownQuantity = Quantity(saddle.Where(x => x.Container is 4100 or 4101))
        };
    }
}
