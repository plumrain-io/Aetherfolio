namespace Aetherfolio.Core;

/// <summary>雇员页分别呈现普通物品栏容量与在售记录，数量摘要不证明真实格位。</summary>
public sealed record RetainerInventorySummary(StorageUsage? Usage, bool QuantitiesRead, int? MarketListings)
{
    public static RetainerInventorySummary Create(int owner, IEnumerable<StorageContainer> containers,
        StorageUsage? usage)
    {
        var readable = containers.Where(c => c.Source == "retainer" && c.Owner == owner
            && c.Quality is DataQuality.Fresh or DataQuality.Stale).ToArray();
        var quantitiesRead = readable.Any(c => c.Container == 12999 && c.IsComplete);
        var market = readable.SingleOrDefault(c => c.Container == RetainerMarketSnapshot.ContainerId);
        // 完整空列表可以报告0；缺失或未覆盖的槽位不能推断为没有挂单。
        int? listings = market is { Capacity: RetainerMarketSnapshot.Capacity, PositionKind: not SlotPositionKind.Unknown }
            && (market.IsComplete || market.Slots.Count == market.Capacity)
            ? market.Slots.Count(s => s.Item is not null || s.Excluded) : null;
        return new(usage, quantitiesRead, listings ?? market?.RosterListings);
    }
}
