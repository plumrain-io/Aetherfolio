using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

/// <summary>出售列表独立接收和落盘；背包未加载/数量未更新不能抹掉挂单。</summary>
internal sealed class RetainerMarketSource(DiagnosticTrace trace, CharacterDataPartition partitions,
    Func<DateTimeOffset, RetainerMarketSnapshot?>? capture) : IDisposable
{
    private readonly InventoryCacheWriter<RetainerMarketCacheState> writer = new(trace, "inventory.retainer.market.cache");
    private readonly Dictionary<ulong, RetainerMarketSnapshot> snapshots = [];
    private RetainerMarketCacheStore? store;
    private RetainerCacheMembership? membership;
    private RetainerObservation? listCandidate;
    private DateTimeOffset nextListCheck, lastActiveVisit;
    // 实读时已经证实落后的名单值，在返回名单的这一轮不能反向覆盖真实清单。
    private readonly Dictionary<ulong, int> laggingCounts = [];
    private ulong token;
    private uint objectId;
    private DateTimeOffset nextSample, dirtySince, lastChange;
    private bool dirty, writable, listingObserved;
    private string? lastError;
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
    public long Revision
    {
        get; private set;
    }
    public DateTimeOffset? CapturedAt(ulong owner) => snapshots.GetValueOrDefault(owner)?.CapturedAt;
    public IEnumerable<ulong> Tokens => snapshots.Keys;
    public IEnumerable<StorageContainer> Present(IReadOnlyDictionary<ulong, int> aliases, IEnumerable<ulong> visible)
        => visible.Where(x => aliases.ContainsKey(x) && snapshots.ContainsKey(x)).Select(x => snapshots[x].Present(aliases[x]));

    /// <summary>由库存来源在完整名单跨帧确认后调用，不根据瞬时访问上下文推断解雇。</summary>
    public void RetainOwners(RetainerRosterSnapshot roster, DateTimeOffset now)
    {
        var observed = RetainerCacheMembership.FromRoster(roster);
        var current = RetainerCacheMembership.Latest(membership, observed)!;
        if (ReferenceEquals(current, membership))
            return;
        membership = current;

        var retired = snapshots.Keys.Where(owner => !current.Includes(owner)).ToArray();
        foreach (var owner in retired)
        {
            snapshots.Remove(owner);
            laggingCounts.Remove(owner);
        }
        if (token != 0 && !current.Includes(token))
            Suspend();

        if (!dirty)
            dirtySince = now;
        dirty = true;
        lastChange = now;
        if (retired.Length > 0)
        {
            Revision++;
            trace.Event("inventory.retainer.market.retired", $"owners={retired.Length}");
        }
    }

    public void SwitchScope(ulong owner)
    {
        QueueSave();
        store = null;
        membership = null;
        snapshots.Clear();
        laggingCounts.Clear();
        lastActiveVisit = default;
        Suspend();
        writable = false;
        dirty = false;
        lastError = null;
        CacheLoadFailure = null;
        CacheRecoveredOnLoad = false;
        Revision++;
        if (owner == 0 || capture is null)
            return;
        try
        {
            store = partitions.OpenRetainerMarket(owner);
            var restored = writer.Find(store.FilePath) ?? store.LoadState();
            membership = restored?.Membership;
            foreach (var sample in restored?.Entries ?? [])
                snapshots.Add(sample.Token, sample);
            CacheRecoveredOnLoad = store.RecoveredOnLoad;
            if (CacheRecoveredOnLoad)
                trace.Event("inventory.retainer.market.cacheRecovered", "source=backup");
            writable = true;
            Stage = snapshots.Count == 0 ? "waitingForSample" : "restoredHistory";
            if (store.RequiresUpgrade)
            {
                dirty = true;
                dirtySince = lastChange = DateTimeOffset.UtcNow;
            }
        }
        catch (Exception ex)
        {
            // 可重建损坏允许下一次真实采样接管；未来schema、作用域和维护代次保持保护。
            CacheLoadFailure = store?.LastLoadFailure;
            writable = CacheLoadFailure?.RequiresReset == true;
            if (CacheLoadFailure is { } failure)
                trace.Event("inventory.retainer.market.cacheReadRejected", $"reason={failure.Code};rebuild={failure.RequiresReset}");
            Fault("load", ex);
        }
    }
    public void Suspend()
    {
        listCandidate = null;
        nextListCheck = default;
        ResetListing();
        Stage = "waitingForContext";
    }
    private void ResetListing()
    {
        token = 0;
        objectId = 0;
        nextSample = default;
        listingObserved = false;
    }
    public void MarkPending(DateTimeOffset now)
    {
        // 全局事件只提前重读，不能反复顺延，也不能用事件本身推断挂单已变化。
        var deadline = now + TimeSpan.FromMilliseconds(100);
        if (nextSample > deadline)
            nextSample = deadline;
    }
    public void Refresh(DateTimeOffset now, RetainerObservation? context, Func<RetainerObservation?> verifyContext,
        bool force = false)
    {
        if (capture is null || store is null || context is null)
        {
            Suspend();
            return;
        }
        // 切回名单时活动 ID 可能提前一帧消失；不能据这一帧就解除实读保护。
        // 未返回名单而结束交互时，沿用雇员读取的五秒收尾界限，避免污染下一次访问。
        if (listCandidate is null && now - lastActiveVisit >= TimeSpan.FromSeconds(5))
            laggingCounts.Clear();
        if (context.IsListOpen)
        {
            ResetListing();
            RefreshList(now, context);
            return;
        }
        if (listCandidate is not null)
            laggingCounts.Clear();
        listCandidate = null;
        if (context.ActiveToken == 0)
        {
            Suspend();
            return;
        }
        lastActiveVisit = now;
        if (token != context.ActiveToken || objectId != context.ObjectId)
        {
            listingObserved = false;
            token = context.ActiveToken;
            objectId = context.ObjectId;
            nextSample = default;
        }
        if (!force && now < nextSample)
            return;
        nextSample = now + TimeSpan.FromMilliseconds(250);
        try
        {
            var sample = capture(now);
            if (sample is null)
            {
                listingObserved = false;
                Stage = "readUnavailable";
                return;
            }
            var after = verifyContext();
            if (sample.RosterCount is not null || sample.Token != token || membership?.Includes(sample.Token) == false || after is null || after.IsListOpen
                || after.ActiveToken != token || after.ObjectId != objectId || !context.Roster.SameContents(after.Roster)
                || !context.Roster.Entries.Any(x => x.Token == sample.Token)
                || sample.CapturedAt > now || snapshots.TryGetValue(token, out var latest) && sample.CapturedAt < latest.CapturedAt)
            {
                listingObserved = false;
                Stage = "identityOrSampleChanged";
                return;
            }
            // Reader已核对可见出售列表、完整20槽双读、逐条物品/品质/数量及归属。
            // 数量不等待格位稳定期，短暂访问也应接收；落盘仍由既有防抖单独处理。
            if (after.MarketCounts?.TryGetValue(token, out var count) == true && count != sample.Listings)
                laggingCounts[token] = count;
            else
                laggingCounts.Remove(token);
            var opened = !listingObserved;
            listingObserved = true;
            if (!opened && snapshots.TryGetValue(token, out var old) && old.SameContents(sample)
                && now - old.CapturedAt < TimeSpan.FromMinutes(1))
            {
                Stage = "unchanged";
                return;
            }
            if (!snapshots.ContainsKey(token) && snapshots.Count == 10)
                throw new InvalidDataException("Retainer market owner limit exceeded.");
            snapshots[token] = sample;
            Changed(now);
            lastError = null;
            Stage = "accepted";
            trace.Event("inventory.retainer.market.captured", $"rows={sample.Slots.Count(x => x.Item is not null)}");
        }
        catch (Exception ex)
        {
            listingObserved = false;
            Fault("capture", ex);
        }
    }
    private void RefreshList(DateTimeOffset now, RetainerObservation context)
    {
        // 不用关窗后留在管理器内的计数。只接受同一次可见名单中跨帧、按身份一致的值。
        if (context.ActiveToken != 0 || context.MarketCounts is null || context.Roster.CapturedAt > now)
        {
            listCandidate = null;
            Stage = "rosterUnavailable";
            return;
        }
        var previous = listCandidate;
        if (previous is not null && now < nextListCheck)
            return;
        listCandidate = context;
        nextListCheck = now + TimeSpan.FromMilliseconds(150);
        Stage = "rosterStabilizing";
        if (previous?.MarketCounts is not { } before || !previous.Roster.SameContents(context.Roster)
            || previous.Roster.CapturedAt >= context.Roster.CapturedAt)
            return;
        var changed = 0;
        foreach (var entry in context.Roster.Entries)
        {
            var owner = entry.Token;
            if (membership?.Includes(owner) == false || !context.MarketCounts.TryGetValue(owner, out var count)
                || count is < 0 or > RetainerMarketSnapshot.Capacity || !before.TryGetValue(owner, out var last)
                || last != count || laggingCounts.TryGetValue(owner, out var lagging) && count == lagging)
                continue;
            laggingCounts.Remove(owner);
            var old = snapshots.GetValueOrDefault(owner);
            if (old is null && snapshots.Count == 10)
                continue;
            var sample = RetainerMarketSnapshot.FromRoster(owner, context.Roster.CapturedAt, count, old);
            if (ReferenceEquals(old, sample))
                continue;
            snapshots[owner] = sample;
            changed++;
        }
        Stage = changed == 0 ? "rosterUnchanged" : "rosterUpdated";
        if (changed > 0)
        {
            Changed(now);
            trace.Event("inventory.retainer.market.roster", $"changed={changed}");
        }
    }

    private void Changed(DateTimeOffset now)
    {
        Revision++;
        if (!dirty)
            dirtySince = now;
        dirty = true;
        lastChange = now;
    }

    public void Tick(DateTimeOffset now)
    {
        if (dirty && (now - lastChange >= TimeSpan.FromSeconds(2) || now - dirtySince >= TimeSpan.FromSeconds(10)))
            QueueSave();
        writer.Tick(now);
    }
    public void ForgetCurrentCache()
    {
        if (store is not null)
            writer.Discard(store.FilePath);
        dirty = false;
        SwitchScope(0);
    }
    private void QueueSave()
    {
        if (!dirty || !writable || store is null)
            return;
        var target = store;
        writer.Put(target.FilePath, new(snapshots.Values.ToArray(), membership), target.Save);
        dirty = false;
    }
    private void Fault(string stage, Exception ex)
    {
        Stage = "error";
        if (lastError != stage + ex.GetType().Name)
            trace.Fault("inventory.retainer.market." + stage, ex);
        lastError = stage + ex.GetType().Name;
    }
    public void Dispose()
    {
        QueueSave();
        writer.Dispose();
        snapshots.Clear();
        laggingCounts.Clear();
        membership = null;
        store = null;
        Suspend();
    }
}
