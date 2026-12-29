using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aetherfolio.Core;

/// <summary>名单只给出挂单数。估算沿用上次实读的统一货品和单堆数，不保存推测的格位。</summary>
public sealed record RetainerMarketRosterCount([property: JsonRequired] int Listings,
    ItemKey? EstimatedItem = null, long QuantityPerListing = 0);

/// <summary>现场完整20槽和名单摘要互斥。后者无真实格位，不能当成新的清单实读。</summary>
public sealed class RetainerMarketSnapshot
{
    public const uint ContainerId = 12002;
    public const int Capacity = 20;
    public ulong Token
    {
        get;
    }
    public DateTimeOffset CapturedAt
    {
        get;
    }
    public IReadOnlyList<StorageSlot> Slots
    {
        get;
    }
    public RetainerMarketRosterCount? RosterCount
    {
        get;
    }
    public int Listings
    {
        get;
    }

    public RetainerMarketSnapshot(ulong token, DateTimeOffset capturedAt, IEnumerable<StorageSlot> slots)
        : this(token, capturedAt, slots, null)
    {
    }

    internal RetainerMarketSnapshot(ulong token, DateTimeOffset capturedAt, IEnumerable<StorageSlot> slots,
        RetainerMarketRosterCount? summary)
    {
        var frozen = slots.ToArray();
        if (token == 0 || capturedAt == default || frozen.Any(x => x is null))
            throw new InvalidDataException("Invalid retainer market snapshot.");
        Token = token;
        CapturedAt = capturedAt;
        Slots = Array.AsReadOnly(frozen);
        if (summary is not null)
        {
            if (frozen.Length != 0 || summary.Listings is < 0 or > Capacity
                || (summary.EstimatedItem is { } item
                    ? item.ItemId == 0 || summary.Listings == 0 || summary.QuantityPerListing is <= 0 or > int.MaxValue
                    : summary.QuantityPerListing != 0))
                throw new InvalidDataException("Invalid retainer market summary.");
            RosterCount = summary;
            Listings = summary.Listings;
            return;
        }
        Array.Sort(frozen, (a, b) => a.Index.CompareTo(b.Index));
        if (frozen.Length != Capacity
            || !frozen.Select(x => x.Index).SequenceEqual(Enumerable.Range(0, Capacity))
            || frozen.Any(x => x.Excluded || x.Quantity < 0 || x.Item is { ItemId: 0 }
                || (x.Item is null ? x.Quantity != 0 : x.Quantity == 0)))
            throw new InvalidDataException("Invalid retainer market snapshot.");
        Listings = frozen.Count(x => x.Item.HasValue);
    }

    public static RetainerMarketSnapshot FromRoster(ulong token, DateTimeOffset at, int listings,
        RetainerMarketSnapshot? previous)
    {
        if (token == 0 || at == default || listings is < 0 or > Capacity || previous is not null && previous.Token != token)
            throw new InvalidDataException("Invalid retainer market count.");
        if (previous is not null && (previous.CapturedAt >= at || previous.Listings == listings))
            return previous;

        var summary = new RetainerMarketRosterCount(listings);
        if (listings > 0 && previous is { Listings: > 0 })
        {
            if (previous.RosterCount is { } basis)
                summary = basis with
                {
                    Listings = listings
                };
            else
            {
                var first = previous.Slots.First(x => x.Item.HasValue);
                if (first.Quantity <= int.MaxValue && previous.Slots.All(x => x.Item is null
                    || x.Item == first.Item && x.Quantity == first.Quantity))
                    summary = new(listings, first.Item, first.Quantity);
            }
        }
        return new(token, at, [], summary);
    }

    public bool SameContents(RetainerMarketSnapshot other) => Token == other.Token && RosterCount == other.RosterCount
        && Slots.SequenceEqual(other.Slots);

    public StorageContainer Present(int alias)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(alias);
        if (RosterCount is not { } summary)
            return new("retainer", alias, ContainerId, Capacity, DataQuality.Stale, true, SlotPositionKind.Storage, Slots);
        StorageSlot[] totals = summary.EstimatedItem is { } item
            ? [new(0, item, checked(summary.QuantityPerListing * summary.Listings))] : [];
        return new("retainer", alias, ContainerId, Capacity, DataQuality.Stale, false, SlotPositionKind.Unknown, totals)
        {
            RosterListings = summary.Listings
        };
    }
}

/// <summary>只保存当前角色最多10位雇员的200槽；沿用原子替换、备份、未来schema和清缓存代次保护。</summary>
public sealed record RetainerMarketCacheState(IReadOnlyList<RetainerMarketSnapshot> Entries,
    RetainerCacheMembership? Membership = null);

public sealed class RetainerMarketCacheStore(string path, string scope)
{
    private readonly InventoryCacheFile file = new(path, scope, 3);
    public string FilePath => file.FilePath;
    public RetainerCacheFailure? LastLoadFailure
    {
        get; private set;
    }
    public bool RecoveredOnLoad => file.RecoveredOnLoad;
    public bool RequiresUpgrade
    {
        get; private set;
    }
    public IReadOnlyList<RetainerMarketSnapshot> Load() => LoadState()?.Entries ?? [];
    public RetainerMarketCacheState? LoadState()
    {
        RequiresUpgrade = false;
        LastLoadFailure = null;
        try
        {
            return file.Load(Read);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or UnsupportedSchemaVersionException or InvalidOperationException)
        {
            LastLoadFailure = RetainerCacheStore.Classify(ex);
            throw;
        }
    }
    public void Save(IReadOnlyList<RetainerMarketSnapshot> snapshots) => Save(new RetainerMarketCacheState(snapshots));

    public void Save(RetainerMarketCacheState state)
    {
        Validate(state.Entries);
        var initial = new RetainerMarketCacheState(
            state.Entries.Where(x => state.Membership?.Includes(x.Token) != false).ToArray(), state.Membership);
        file.Save(Document(initial), json =>
        {
            var existing = Read(json);
            var membership = RetainerCacheMembership.Latest(existing.Membership, state.Membership);
            var merged = existing.Entries.Where(x => membership?.Includes(x.Token) != false).ToDictionary(x => x.Token);
            foreach (var sample in state.Entries.Where(x => membership?.Includes(x.Token) != false))
                if (!merged.TryGetValue(sample.Token, out var old) || sample.CapturedAt >= old.CapturedAt)
                    merged[sample.Token] = sample;
            Validate(merged.Values.ToArray());
            return Document(new(merged.Values.OrderBy(x => x.Token).ToArray(), membership));
        });
        RequiresUpgrade = false;
    }
    private CacheDocument Document(RetainerMarketCacheState state) => new(3, scope,
        state.Entries.Select(x => new CacheEntry(x.Token, x.CapturedAt, x.Slots.ToArray(), x.RosterCount)).ToArray(), state.Membership);
    private RetainerMarketCacheState Read(JsonElement json)
    {
        var document = json.Deserialize<CacheDocument>(InventoryCacheFile.Options);
        if (document is null || document.Schema is not (1 or 2 or 3) || document.Scope != scope)
            throw new InvalidDataException("Invalid retainer market metadata.");
        if (document.Entries is null || document.Entries.Length > 10
            || document.Entries.Any(x => x is null || x.Slots is null || x.Slots.Any(s => s is null)
                || document.Schema < 3 && x.RosterCount is not null))
            throw new InvalidDataException("Invalid retainer market entries.");
        var result = document.Entries.Select(x => new RetainerMarketSnapshot(x.Token, x.CapturedAt, x.Slots, x.RosterCount)).ToArray();
        Validate(result);
        if (result.Any(x => document.Membership?.Includes(x.Token) == false))
            throw new InvalidDataException("Retainer listing is outside the confirmed roster.");
        RequiresUpgrade |= document.Schema < 3;
        return new(Array.AsReadOnly(result), document.Membership);
    }
    private static void Validate(IReadOnlyList<RetainerMarketSnapshot> snapshots)
    {
        if (snapshots.Count > 10 || snapshots.Select(x => x.Token).Distinct().Count() != snapshots.Count)
            throw new InvalidDataException("Invalid retainer market owners.");
    }
    private sealed record CacheDocument(int Schema, string Scope, CacheEntry[] Entries, RetainerCacheMembership? Membership = null);
    private sealed record CacheEntry(ulong Token, DateTimeOffset CapturedAt, StorageSlot[] Slots,
        RetainerMarketRosterCount? RosterCount = null);
}
