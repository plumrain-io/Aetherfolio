using System.Text.Json;

namespace Aetherfolio.Core;

public sealed record RetainerMateria(ushort Id, byte Grade);
public sealed record RetainerEquipmentSlot(int Slot, ItemKey? Item, IReadOnlyList<RetainerMateria> Materia);

/// <summary>实际装备实例的历史快照。数量、出售和装备分别采集；不把装备并入可用背包数量。</summary>
public sealed class RetainerEquipmentSnapshot
{
    public const uint ContainerId = 11000;
    public const int Capacity = 14;
    public ulong Token
    {
        get;
    }
    public DateTimeOffset CapturedAt
    {
        get;
    }
    public RetainerProfession Profession
    {
        get;
    }
    public IReadOnlyList<RetainerEquipmentSlot> Slots
    {
        get;
    }
    public int? AverageItemLevel
    {
        get;
    }
    public int? Gathering
    {
        get;
    }
    public int? Perception
    {
        get;
    }

    public RetainerEquipmentSnapshot(ulong token, DateTimeOffset capturedAt, RetainerProfession profession,
        IReadOnlyList<RetainerEquipmentSlot> slots, int? averageItemLevel = null, int? gathering = null, int? perception = null)
    {
        if (slots is null || slots.Any(x => x is null) || profession is null)
            throw new InvalidDataException("Invalid retainer equipment fields.");
        var frozen = slots.OrderBy(x => x.Slot).ToArray();
        if (token == 0 || capturedAt == default || !profession.IsValid || frozen.Length != Capacity
            || !frozen.Select(x => x.Slot).SequenceEqual(Enumerable.Range(0, Capacity))
            || frozen.Any(x => x.Item is { ItemId: 0 } || x.Materia is null || x.Materia.Count != 5
                || x.Materia.Any(m => m is null || m.Id == 0 && m.Grade != 0 || m.Grade > 31)
                || x.Item is null && x.Materia.Any(m => m.Id != 0))
            || averageItemLevel is < 0 or > 10000 || gathering is < 0 or > 100000 || perception is < 0 or > 100000)
            throw new InvalidDataException("Invalid retainer equipment.");
        Token = token;
        CapturedAt = capturedAt;
        Profession = profession;
        Slots = Array.AsReadOnly(frozen.Select(x => x with { Materia = Array.AsReadOnly(x.Materia.ToArray()) }).ToArray());
        AverageItemLevel = averageItemLevel;
        Gathering = gathering;
        Perception = perception;
    }

    public bool SameContents(RetainerEquipmentSnapshot other)
        => Token == other.Token && Profession == other.Profession && AverageItemLevel == other.AverageItemLevel
            && Gathering == other.Gathering && Perception == other.Perception
            && Slots.Zip(other.Slots).All(x => x.First.Slot == x.Second.Slot && x.First.Item == x.Second.Item
                && x.First.Materia.SequenceEqual(x.Second.Materia));
}

/// <summary>装备按各自采样时间合并，成员增减只由独立确认的完整名单决定。</summary>
public sealed record RetainerEquipmentCacheState(DateTimeOffset UpdatedAt, IReadOnlyList<RetainerEquipmentSnapshot> Entries,
    RetainerCacheMembership? Membership = null);

public sealed class RetainerEquipmentCacheStore(string path, string scope)
{
    private readonly InventoryCacheFile file = new(path, scope, 2);
    public string FilePath => file.FilePath;
    public bool CanRebuildAfterLoadFailure => file.CanRebuildAfterLoadFailure;
    public bool RecoveredOnLoad => file.RecoveredOnLoad;
    public bool RequiresUpgrade
    {
        get; private set;
    }
    public RetainerCacheFailure? LastLoadFailure
    {
        get; private set;
    }
    public RetainerEquipmentCacheState? LoadState()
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
    public IReadOnlyList<RetainerEquipmentSnapshot> Load() => LoadState()?.Entries ?? [];
    public void Save(RetainerEquipmentSnapshot[] samples)
        => Save(new RetainerEquipmentCacheState(samples.Length == 0 ? DateTimeOffset.UtcNow : samples.Max(x => x.CapturedAt), samples));

    public void Save(RetainerEquipmentCacheState state)
    {
        Validate(state);
        var initial = state with
        {
            Entries = state.Entries.Where(x => state.Membership?.Includes(x.Token) != false).ToArray()
        };
        file.Save(Document(initial), json =>
        {
            var existing = Read(json);
            var membership = RetainerCacheMembership.Latest(existing.Membership, state.Membership);
            var merged = existing.Entries.Where(x => membership?.Includes(x.Token) != false).ToDictionary(x => x.Token);
            foreach (var sample in state.Entries.Where(x => membership?.Includes(x.Token) != false))
                if (!merged.TryGetValue(sample.Token, out var old) || sample.CapturedAt >= old.CapturedAt)
                    merged[sample.Token] = sample;

            var updatedAt = state.UpdatedAt > existing.UpdatedAt ? state.UpdatedAt : existing.UpdatedAt;
            var result = new RetainerEquipmentCacheState(updatedAt, merged.Values.OrderBy(x => x.Token).ToArray(), membership);
            Validate(result);
            return Document(result);
        });
        RequiresUpgrade = false;
    }
    private CacheDocument Document(RetainerEquipmentCacheState state)
        => new(2, scope, state.UpdatedAt, state.Entries.ToArray(), state.Membership);
    private RetainerEquipmentCacheState Read(JsonElement json)
    {
        var document = json.Deserialize<CacheDocument>(InventoryCacheFile.Options);
        if (document is null || document.Schema is not (1 or 2) || document.Scope != scope || document.Entries is null)
            throw new InvalidDataException("Invalid retainer equipment cache.");
        var state = new RetainerEquipmentCacheState(document.UpdatedAt, Array.AsReadOnly(document.Entries), document.Membership);
        Validate(state);
        if (state.Entries.Any(x => state.Membership?.Includes(x.Token) == false))
            throw new InvalidDataException("Retainer equipment is outside the confirmed roster.");
        RequiresUpgrade |= document.Schema == 1;
        return state;
    }
    private static void Validate(RetainerEquipmentCacheState state)
    {
        var samples = state.Entries;
        if (state.UpdatedAt == default || samples is null || samples.Count > 10 || samples.Any(x => x is null)
            || samples.Any(x => x.CapturedAt > state.UpdatedAt) || samples.Select(x => x.Token).Distinct().Count() != samples.Count)
            throw new InvalidDataException("Invalid retainer equipment owners.");
    }
    private sealed record CacheDocument(int Schema, string Scope, DateTimeOffset UpdatedAt,
        RetainerEquipmentSnapshot[] Entries, RetainerCacheMembership? Membership = null);
}
