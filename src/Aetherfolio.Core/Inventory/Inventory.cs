namespace Aetherfolio.Core;

public readonly record struct ItemKey(uint ItemId, bool IsHQ = false)
{
    public override string ToString() => IsHQ ? $"{ItemId}:HQ" : $"{ItemId}:NQ";
}

public enum DataQuality
{
    Fresh, Stale, Unavailable, Unknown
}

public sealed record InventoryCount
{
    public long? Quantity
    {
        get;
    }
    public DataQuality Quality
    {
        get;
    }
    public DateTimeOffset? ObservedAt
    {
        get;
    }
    public string? Detail
    {
        get;
    }

    public InventoryCount(long? quantity, DataQuality quality, DateTimeOffset? observedAt = null, string? detail = null)
    {
        if (!Enum.IsDefined(quality))
            throw new ArgumentOutOfRangeException(nameof(quality));
        if (quantity < 0)
            throw new ArgumentOutOfRangeException(nameof(quantity));
        if (quality == DataQuality.Fresh && quantity is null)
            throw new ArgumentException("Fresh inventory must have a known quantity.", nameof(quantity));
        // 读取失败不能带着旧数字伪装成当前库存；历史数量只在 Stale 中展示。
        if (quality is DataQuality.Unavailable or DataQuality.Unknown && quantity is not null)
            throw new ArgumentException("Unknown or unavailable inventory cannot have a quantity.", nameof(quantity));
        Quantity = quantity;
        Quality = quality;
        ObservedAt = observedAt;
        Detail = detail;
    }
}

public sealed class InventorySnapshot
{
    private readonly IReadOnlyDictionary<ItemKey, long> counts;
    public string SourceId
    {
        get;
    }
    public string OwnerLabel
    {
        get;
    }
    public DateTimeOffset? CapturedAt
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

    public InventorySnapshot(string sourceId, string ownerLabel, DataQuality quality,
        IReadOnlyDictionary<ItemKey, long>? counts = null, bool isComplete = false,
        DateTimeOffset? capturedAt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        if (!Enum.IsDefined(quality))
            throw new ArgumentOutOfRangeException(nameof(quality));
        if (counts?.Any(x => x.Value < 0) == true)
            throw new ArgumentOutOfRangeException(nameof(counts));
        SourceId = sourceId;
        OwnerLabel = ownerLabel;
        Quality = quality;
        IsComplete = isComplete;
        CapturedAt = capturedAt;
        this.counts = counts is null ? new Dictionary<ItemKey, long>() : new Dictionary<ItemKey, long>(counts);
        CoreTrace.Verbose(6000, $"inventory.snapshot.created; quality={quality}; rows={this.counts.Count}; complete={isComplete}");
    }

    public bool HasSameFreshCounts(IReadOnlyDictionary<ItemKey, long> next) =>
        Quality == DataQuality.Fresh && IsComplete && counts.Count == next.Count
        && counts.All(row => next.TryGetValue(row.Key, out var value) && value == row.Value);

    public InventoryCount GetCount(ItemKey item)
    {
        if (Quality is DataQuality.Unknown or DataQuality.Unavailable)
            return new(null, Quality, CapturedAt);
        if (counts.TryGetValue(item, out var quantity))
            return new(quantity, Quality, CapturedAt);
        // 只有当前完整Fresh扫描能证明“没找到”就是零；历史/部分扫描缺行仍然未知。
        return IsComplete && Quality == DataQuality.Fresh ? new(0, Quality, CapturedAt) : new(null, DataQuality.Unknown, CapturedAt);
    }
}
