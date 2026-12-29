using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

/// <summary>装备快照独立于背包采集；最多10位雇员，离开角色释放，失败不擦历史。</summary>
internal sealed class RetainerEquipmentSource(DiagnosticTrace trace, CharacterDataPartition partitions,
    Func<DateTimeOffset, RetainerEquipmentSnapshot?>? capture) : IDisposable
{
    private readonly Dictionary<ulong, RetainerEquipmentSnapshot> snapshots = [];
    private readonly InventoryCacheWriter<RetainerEquipmentCacheState> writer = new(trace, "inventory.retainer.equipment.cache");
    private RetainerEquipmentCacheStore? store;
    private RetainerEquipmentSnapshot? candidate;
    private RetainerCacheMembership? membership;
    private DateTimeOffset next, since, changedAt, dirtySince;
    private ulong token;
    private uint objectId;
    private bool dirty, writable;
    private string? error;
    public string Stage { get; private set; } = "waitingForContext";
    public int CachedOwners => snapshots.Count;
    public bool CacheWritable => writable && store is not null && !writer.HasFailed(store.FilePath);
    public bool CacheWriteFailed => store is { } target && writer.HasFailed(target.FilePath);
    public bool CacheWritePending => dirty || store is { } target && writer.Find(target.FilePath) is not null;
    public RetainerCacheFailure? CacheLoadFailure
    {
        get; private set;
    }
    public bool CacheRecoveredOnLoad
    {
        get; private set;
    }
    public RetainerEquipmentSnapshot? Find(ulong owner) => snapshots.GetValueOrDefault(owner);
    public void RetainOwners(RetainerRosterSnapshot roster, DateTimeOffset now)
    {
        var current = RetainerCacheMembership.Latest(membership, RetainerCacheMembership.FromRoster(roster))!;
        if (ReferenceEquals(current, membership))
            return;
        membership = current;
        var removed = snapshots.Keys.Where(x => !current.Includes(x)).ToArray();
        foreach (var owner in removed)
            snapshots.Remove(owner);
        if (candidate is not null && !current.Includes(candidate.Token))
            Suspend();
        if (!dirty)
            dirtySince = now;
        dirty = true;
        changedAt = now;
        if (removed.Length > 0)
            trace.Event("inventory.retainer.equipment.retired", $"owners={removed.Length}");
    }

    public void SwitchScope(ulong character)
    {
        Save();
        snapshots.Clear();
        Suspend();
        store = null;
        membership = null;
        dirty = writable = false;
        error = null;
        CacheLoadFailure = null;
        CacheRecoveredOnLoad = false;
        if (character == 0 || capture is null)
            return;
        try
        {
            store = partitions.OpenRetainerEquipment(character);
            var restored = writer.Find(store.FilePath) ?? store.LoadState();
            membership = restored?.Membership;
            foreach (var sample in restored?.Entries ?? [])
                snapshots.Add(sample.Token, sample);
            CacheRecoveredOnLoad = store.RecoveredOnLoad;
            if (CacheRecoveredOnLoad)
                trace.Event("inventory.retainer.equipment.cacheRecovered", "source=backup");
            writable = true;
            Stage = snapshots.Count == 0 ? "waitingForSample" : "restoredHistory";
            if (store.RequiresUpgrade)
            {
                dirty = true;
                dirtySince = changedAt = DateTimeOffset.UtcNow;
                trace.Event("inventory.retainer.equipment.cacheUpgradeQueued", $"owners={snapshots.Count};schema=2");
            }
        }
        catch (Exception ex)
        {
            CacheLoadFailure = store?.LastLoadFailure;
            writable = CacheLoadFailure?.RequiresReset == true;
            if (CacheLoadFailure is { } failure)
                trace.Event("inventory.retainer.equipment.cacheReadRejected",
                    $"reason={failure.Code};rebuild={failure.RequiresReset}");
            Fault(ex);
        }
    }
    public void Suspend()
    {
        candidate = null;
        token = 0;
        objectId = 0;
        next = since = default;
        Stage = "waitingForContext";
    }
    public void Refresh(DateTimeOffset now, RetainerObservation? context, Func<RetainerObservation?> verify)
    {
        if (capture is null || store is null || context is null || context.IsListOpen || context.ActiveToken == 0)
        {
            Suspend();
            return;
        }
        if (token != context.ActiveToken || objectId != context.ObjectId)
        {
            Suspend();
            token = context.ActiveToken;
            objectId = context.ObjectId;
        }
        if (now < next)
            return;
        next = now + TimeSpan.FromMilliseconds(500);
        try
        {
            var sample = capture(now);
            if (sample is null)
            {
                candidate = null;
                Stage = "readUnavailable";
                return;
            }
            var after = verify();
            if (sample.Token != token || membership?.Includes(sample.Token) == false || after is null || after.IsListOpen
                || after.ActiveToken != token || after.ObjectId != objectId || !context.Roster.SameContents(after.Roster)
                || after.Roster.Entries.FirstOrDefault(x => x.Token == token)?.Profession != sample.Profession
                || sample.CapturedAt > now || snapshots.TryGetValue(token, out var newer) && newer.CapturedAt > sample.CapturedAt)
            {
                candidate = null;
                Stage = "identityOrSampleChanged";
                return;
            }
            if (candidate is null || !candidate.SameContents(sample))
            {
                candidate = sample;
                since = now;
                Stage = "stabilizing";
                return;
            }
            if (now - since < TimeSpan.FromSeconds(2))
                return;
            next = now + TimeSpan.FromSeconds(2);
            if (snapshots.TryGetValue(token, out var old) && old.SameContents(sample)
                && now - old.CapturedAt < TimeSpan.FromMinutes(1))
            {
                Stage = "unchanged";
                return;
            }
            if (!snapshots.ContainsKey(token) && snapshots.Count >= 10)
            {
                Stage = "ownerLimit";
                return;
            }
            snapshots[token] = sample;
            if (!dirty)
                dirtySince = now;
            dirty = true;
            changedAt = now;
            error = null;
            Stage = "accepted";
            trace.Event("inventory.retainer.equipment.captured", $"equipped={sample.Slots.Count(x => x.Item is not null)};stats={sample.Gathering is not null}");
        }
        catch (Exception ex)
        {
            candidate = null;
            Fault(ex);
        }
    }
    public void Tick(DateTimeOffset now)
    {
        if (dirty && (now - changedAt >= TimeSpan.FromSeconds(2) || now - dirtySince >= TimeSpan.FromSeconds(10)))
            Save();
        writer.Tick(now);
    }
    public void ForgetCurrentCache()
    {
        if (store is not null)
            writer.Discard(store.FilePath);
        dirty = false;
        SwitchScope(0);
    }
    private void Save()
    {
        if (!dirty || !writable || store is null)
            return;
        var target = store;
        writer.Put(target.FilePath, new(changedAt, snapshots.Values.ToArray(), membership), target.Save);
        dirty = false;
    }
    private void Fault(Exception ex)
    {
        Stage = "error";
        if (error != ex.GetType().Name)
            trace.Fault("inventory.retainer.equipment", ex);
        error = ex.GetType().Name;
    }
    public void Dispose()
    {
        Save();
        writer.Dispose();
        snapshots.Clear();
        membership = null;
        store = null;
        Suspend();
    }
}
