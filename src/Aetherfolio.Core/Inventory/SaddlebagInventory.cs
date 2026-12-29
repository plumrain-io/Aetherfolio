using System.Text.Json;

namespace Aetherfolio.Core;

public enum SaddlebagGroup
{
    Normal, Premium
}
public enum SaddlebagCaptureState
{
    Unknown, Waiting, Stabilizing, Captured, Unavailable, Error, Recheck
}

/// <summary>普通与额外鞍囊各是独立的2×35格，不把四页当作同一排序向量。</summary>
public sealed class SaddlebagSnapshot
{
    public bool AfterClose
    {
        get;
    }
    public SaddlebagGroup Group
    {
        get;
    }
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
    public static uint FirstContainer(SaddlebagGroup group) => group switch
    {
        SaddlebagGroup.Normal => 4000,
        SaddlebagGroup.Premium => 4100,
        _ => throw new ArgumentOutOfRangeException(nameof(group))
    };
    public SaddlebagSnapshot(SaddlebagGroup group, DateTimeOffset capturedAt, IEnumerable<StorageContainer> containers,
        IEnumerable<InventorySlotAddress>? order = null, bool afterClose = false)
    {
        var first = FirstContainer(group);
        var frozen = containers.OrderBy(x => x.Container).ToArray();
        if (capturedAt == default || frozen.Length != 2 || frozen[0].Container != first || frozen[1].Container != first + 1
            || frozen.Any(x => x.Source != "saddlebag" || x.Owner != 0 || x.Capacity != 35 || !x.IsComplete
                || x.PositionKind != SlotPositionKind.Storage || x.Slots.Count != 35
                || x.Slots.Any(s => s.Item is null && s.Quantity != 0)))
            throw new InvalidDataException("Invalid saddlebag snapshot.");
        AfterClose = afterClose;
        Group = group;
        CapturedAt = capturedAt;
        Containers = Array.AsReadOnly(frozen.Select(x => new StorageContainer("saddlebag", 0, x.Container, 35,
            DataQuality.Stale, true, SlotPositionKind.Storage, x.Slots)).ToArray());
        var mapping = order?.ToArray();
        if (mapping is not null && (mapping.Length != 70 || mapping.Any(x => x.Page is < 0 or > 1 || x.Slot is < 0 or > 34)
            || mapping.Distinct().Count() != 70))
            throw new InvalidDataException("Invalid saddlebag order.");
        Order = mapping is null ? null : Array.AsReadOnly(mapping);
    }
    public bool SameContents(SaddlebagSnapshot other) => Group == other.Group
        && Containers.Zip(other.Containers).All(x => x.First.Slots.SequenceEqual(x.Second.Slots))
        && (Order is null ? other.Order is null : other.Order is not null && Order.SequenceEqual(other.Order));
    public IReadOnlyList<StorageContainer> Present() => Order is null ? Containers : Array.AsReadOnly(
        Enumerable.Range(0, 2).Select(page => new StorageContainer("saddlebag", 0, FirstContainer(Group) + (uint)page,
            35, DataQuality.Stale, true, SlotPositionKind.Display, Enumerable.Range(0, 35).Select(slot =>
            {
                var source = Order[page * 35 + slot];
                return Containers[source.Page].Slots[source.Slot] with
                {
                    Index = slot
                };
            }))).ToArray());
}

public sealed class SaddlebagCaptureGate
{
    private SaddlebagSnapshot? candidate;
    private DateTimeOffset since;
    public void Reset()
    {
        candidate = null;
        since = default;
    }
    public bool Accept(SaddlebagSnapshot sample)
    {
        if (candidate is null || !candidate.SameContents(sample))
        {
            candidate = sample;
            since = sample.CapturedAt;
            return false;
        }
        if (sample.CapturedAt - since < TimeSpan.FromSeconds(2))
            return false;
        candidate = sample;
        return true;
    }
}

/// <summary>按组采样时间合并，未加载额外组不能擦除旧记录或生成已知零。</summary>
public sealed class SaddlebagCacheStore(string path, string scope)
{
    private readonly InventoryCacheFile file = new(path, scope);
    public string FilePath => file.FilePath;
    public bool CanRebuildAfterLoadFailure => file.CanRebuildAfterLoadFailure;
    public bool RecoveredOnLoad => file.RecoveredOnLoad;
    public IReadOnlyList<SaddlebagSnapshot> Load() => file.Load(Read) ?? [];
    public void Save(IReadOnlyList<SaddlebagSnapshot> samples)
    {
        Validate(samples);
        file.Save(Document(samples), json =>
        {
            var merged = Read(json).Concat(samples).GroupBy(x => x.Group)
                .Select(x => x.OrderByDescending(s => s.CapturedAt).First()).OrderBy(x => x.Group).ToArray();
            return Document(merged);
        });
    }
    private CacheDocument Document(IReadOnlyList<SaddlebagSnapshot> samples) => new(1, scope,
        samples.Select(x => new CacheEntry(x.Group, x.CapturedAt, x.Containers.Select(c => new CacheContainer(c.Container,
            c.Slots.ToArray())).ToArray(), x.Order?.ToArray())).ToArray());
    private SaddlebagSnapshot[] Read(JsonElement json)
    {
        var document = json.Deserialize<CacheDocument>(InventoryCacheFile.Options);
        if (document is null || document.Schema != 1 || document.Scope != scope || document.Entries is null
            || document.Entries.Any(x => x is null || !Enum.IsDefined(x.Group) || x.Containers is null || x.Containers.Any(c => c is null
                || c.Slots is null || c.Slots.Any(s => s is null))))
            throw new InvalidDataException("Invalid saddlebag cache.");
        var samples = document.Entries.Select(x => new SaddlebagSnapshot(x.Group, x.CapturedAt,
            x.Containers.Select(c => new StorageContainer("saddlebag", 0, c.Container, 35, DataQuality.Stale,
                true, SlotPositionKind.Storage, c.Slots)), x.Order)).ToArray();
        Validate(samples);
        return samples;
    }
    private static void Validate(IReadOnlyList<SaddlebagSnapshot> samples)
    {
        if (samples.Count > 2 || samples.Select(x => x.Group).Distinct().Count() != samples.Count)
            throw new InvalidDataException("Duplicate saddlebag groups.");
    }
    private sealed record CacheDocument(int Schema, string Scope, CacheEntry[] Entries);
    private sealed record CacheEntry(SaddlebagGroup Group, DateTimeOffset CapturedAt, CacheContainer[] Containers, InventorySlotAddress[]? Order);
    private sealed record CacheContainer(uint Container, StorageSlot[] Slots);
}
