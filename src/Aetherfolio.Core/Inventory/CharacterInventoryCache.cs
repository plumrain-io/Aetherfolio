using System.Text.Json;

namespace Aetherfolio.Core;

/// <summary>当前角色的完整原始主包与水晶及经验证的显示排序；落盘恢复只能作为历史。</summary>
public sealed class CharacterInventorySample
{
    public DateTimeOffset CapturedAt
    {
        get;
    }
    public IReadOnlyList<StorageContainer> Containers
    {
        get;
    }
    public IReadOnlyList<InventorySlotAddress>? Order
    {
        get;
    }
    private readonly IReadOnlyDictionary<ItemKey, long> counts;
    public CharacterInventorySample(DateTimeOffset capturedAt, IEnumerable<StorageContainer> containers,
        IEnumerable<InventorySlotAddress>? order = null)
    {
        var frozen = containers.OrderBy(x => x.Container).ToArray();
        if (capturedAt == default || frozen.Length != 5 || !frozen.Select(x => x.Container).SequenceEqual([0u, 1u, 2u, 3u, 2001u])
            || frozen.Any(x => x.Source != "current" || x.Owner != 0 || !x.IsComplete || x.PositionKind != SlotPositionKind.Storage
                || x.Capacity != (x.Container == 2001 ? 18 : 35) || x.Slots.Count != x.Capacity
                || x.Slots.Any(s => s.Item is null && s.Quantity != 0)))
            throw new InvalidDataException("Invalid character inventory sample.");
        var mapping = order?.ToArray();
        if (mapping is not null && (mapping.Length != 140 || mapping.Any(x => x.Page is < 0 or > 3 || x.Slot is < 0 or > 34)
            || mapping.Distinct().Count() != 140))
            throw new InvalidDataException("Invalid character inventory order.");
        CapturedAt = capturedAt;
        Containers = Array.AsReadOnly(frozen.Select(x => new StorageContainer("current", 0, x.Container, x.Capacity,
            DataQuality.Stale, true, SlotPositionKind.Storage, x.Slots)).ToArray());
        Order = mapping is null ? null : Array.AsReadOnly(mapping);
        try
        {
            counts = Containers.SelectMany(x => x.Locations).GroupBy(x => x.Item).ToDictionary(x => x.Key, x => checked(x.Sum(s => s.Quantity)));
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("Invalid character inventory quantities.", ex);
        }
    }
    public bool SameContents(CharacterInventorySample other) => Containers.Zip(other.Containers).All(x => x.First.Slots.SequenceEqual(x.Second.Slots))
        && (Order is null ? other.Order is null : other.Order is not null && Order.SequenceEqual(other.Order));

    public IReadOnlyList<StorageContainer> Present()
    {
        var bags = Order is null ? Containers.Take(4) : InventoryDisplayOrder.Map(Containers.Take(4).ToArray(), Order);
        return Array.AsReadOnly(bags.Append(new("current", 0, 2001, 18, DataQuality.Stale, true,
            SlotPositionKind.Display, Containers[^1].Slots)).ToArray());
    }
    public InventorySnapshot HistoricalCounts() => new("current.bags+crystals", "current", DataQuality.Stale,
        counts, true, CapturedAt);
}

public sealed class CharacterInventoryCacheStore(string path, string scope)
{
    private readonly InventoryCacheFile file = new(path, scope);
    public string FilePath => file.FilePath;
    public bool CanRebuildAfterLoadFailure => file.CanRebuildAfterLoadFailure;
    public bool RecoveredOnLoad => file.RecoveredOnLoad;
    public CharacterInventorySample? Load() => file.Load(Read);
    private CharacterInventorySample Read(JsonElement root)
    {
        var document = root.Deserialize<CacheDocument>(InventoryCacheFile.Options);
        if (document is null || document.Schema != 1 || document.Scope != scope || document.Containers is null
            || document.Containers.Any(x => x is null || x.Slots is null || x.Slots.Any(s => s is null)))
            throw new InvalidDataException("Invalid character inventory cache scope or schema.");
        return new CharacterInventorySample(document.CapturedAt, document.Containers.Select(x => new StorageContainer("current", 0,
            x.Container, x.Container == 2001 ? 18 : 35, DataQuality.Stale, true, SlotPositionKind.Storage, x.Slots)), document.Order);
    }
    public void Save(CharacterInventorySample sample) => file.Save(Document(sample), root =>
    {
        var existing = Read(root);
        return Document(existing.CapturedAt > sample.CapturedAt ? existing : sample);
    });
    private CacheDocument Document(CharacterInventorySample sample) => new(1, scope, sample.CapturedAt,
        sample.Containers.Select(x => new CacheContainer(x.Container, x.Slots.ToArray())).ToArray(), sample.Order?.ToArray());
    private sealed record CacheDocument(int Schema, string Scope, DateTimeOffset CapturedAt, CacheContainer[] Containers, InventorySlotAddress[]? Order);
    private sealed record CacheContainer(uint Container, StorageSlot[] Slots);
}
