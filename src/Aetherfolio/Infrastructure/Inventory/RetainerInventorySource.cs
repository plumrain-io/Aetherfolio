using System.Diagnostics;

using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed record RetainerOwner(int Alias, string? Name, DateTimeOffset? InventoryCapturedAt,
    RetainerProfession? Profession = null, DateTimeOffset? PositionCapturedAt = null,
    DateTimeOffset? HistoricalPositionCapturedAt = null, DateTimeOffset? MarketCapturedAt = null);

/// <summary>本工具独立采集、分区持久化；不访问其他插件。主线程只消费不可变快照。</summary>
public sealed class RetainerInventorySource(DiagnosticTrace trace, CharacterDataPartition partitions,
    Func<DateTimeOffset, RetainerSnapshot?> capture, Func<DateTimeOffset, RetainerObservation?> observe,
    Func<DateTimeOffset, IReadOnlyList<RetainerRosterEntry>, IReadOnlyList<RetainerSnapshot>> readFinder,
    Func<DateTimeOffset, RetainerMarketSnapshot?>? readMarket = null,
    Func<DateTimeOffset, RetainerEquipmentSnapshot?>? readEquipment = null) : IDisposable
{
    private readonly RetainerMarketSource market = new(trace, partitions, readMarket);
    private readonly RetainerEquipmentSource equipment = new(trace, partitions, readEquipment);
    public RetainerEquipmentSnapshot? Equipment(int alias)
        => aliases.FirstOrDefault(x => x.Value == alias) is { Key: > 0 } owner ? equipment.Find(owner.Key) : null;
    private long marketRevision;
    private readonly RetainerCaptureGate gate = new();
    private readonly List<RetainerSnapshot> snapshots = [];
    private RetainerCacheStore? store;
    private RetainerRosterCacheStore? rosterStore;
    private RetainerRosterSnapshot? roster, rosterCandidate;
    private DateTimeOffset rosterSince;
    private readonly Dictionary<ulong, int> aliases = [];
    private ulong activeToken;
    private uint activeObject;
    private bool visitAccepted;
    private string? positionReason;
    private DateTimeOffset nextSample;
    private bool rosterWritable;
    private bool rosterConfirmed;
    private readonly Dictionary<ulong, RetainerSnapshot> finderCandidates = [], finderAccepted = [];
    private readonly HashSet<ulong> directQuantityOwners = [];
    private DateTimeOffset nextFinderRead, lastInteraction;
    private int stableIdleReads;
    private readonly HashSet<ulong> emptyRechecks = [];
    public int EmptyRechecks => emptyRechecks.Count;
    private static bool EmptyInventory(RetainerSnapshot snapshot) =>
        snapshot.Containers.Where(c => c.Container != 12001).All(c => !c.Locations.Any());
    private string? finderError;
    private string? finderStage;
    private bool writable;
    private bool dirty;
    private DateTimeOffset dirtySince, lastChange;
    private string? lastError;
    private readonly InventoryCacheWriter<RetainerInventoryCacheState> writer = new(trace, "inventory.retainer.cache");
    private RetainerCacheMembership? membership;
    private readonly InventoryCacheWriter<RetainerRosterSnapshot> rosterWriter = new(trace, "inventory.retainer.roster");
    public IReadOnlyList<StorageContainer> Containers { get; private set; } = [];
    public IReadOnlyList<RetainerOwner> Owners { get; private set; } = [];
    public InventoryOwnerOrder DisplayOrder { get; private set; } = new([]);
    public RetainerCaptureState State
    {
        get; private set;
    }
    public bool CacheWritable => writable && store is not null && !writer.HasFailed(store.FilePath);
    public bool RosterCacheWritable => rosterWritable && rosterStore is not null && !rosterWriter.HasFailed(rosterStore.FilePath);
    public RetainerCacheFailure? CacheLoadFailure
    {
        get; private set;
    }
    public bool CacheRecoveredOnLoad
    {
        get; private set;
    }
    public int CachedOwners => snapshots.Count;
    private ulong fullRefreshToken;
    private RetainerSnapshot? confirmedWithdrawalSample;
    private long positionReceiptRevision;
    public RetainerPositionReceipt? PositionReceipt
    {
        get; private set;
    }
    public bool CacheWritePending => dirty || store is not null && writer.IsPending(store.FilePath);
    public bool CacheWriteFailed => store is not null && writer.HasFailed(store.FilePath);

    /// <summary>显式遍历需更新本次采样时间；不越过身份、双读、稳定期或Finder对账。</summary>
    public void RequestFullRefreshVisit(ulong token)
    {
        fullRefreshToken = token;
        confirmedWithdrawalSample = null;
        PositionReceipt = null;
        gate.Reset();
        nextSample = default;
    }

    /// <summary>仅在本次已映射访问中，接收由控制器双向确认过的转移后现场样本。</summary>
    public bool RequestWithdrawalRecapture(RetainerSnapshot confirmed)
    {
        if (!CacheWritable || !confirmed.HasPositions || confirmed.Token != activeToken
            || PositionReceipt is not { Mapped: true } receipt || receipt.Token != activeToken
            || confirmed.CapturedAt < receipt.At)
            return false;
        RequestFullRefreshVisit(confirmed.Token);
        confirmedWithdrawalSample = confirmed;
        return true;
    }

    public void CancelFullRefreshVisit()
    {
        fullRefreshToken = 0;
        confirmedWithdrawalSample = null;
        PositionReceipt = null;
    }

    public void FlushFullRefresh() => QueueSave();
    public RetainerSnapshot? Snapshot(ulong token) => snapshots.FirstOrDefault(x => x.Token == token);
    // 别名按Token分配且在本角色会话内不复用；姓名会随新名单按Token更新。
    public ulong TokenFor(int alias) => aliases.FirstOrDefault(x => x.Value == alias).Key;
    public int AliasFor(ulong token) => aliases.GetValueOrDefault(token);
    public string? OwnerName(int alias) => Owners.FirstOrDefault(x => x.Alias == alias)?.Name;
    public IReadOnlyList<StorageContainer> HistoricalPositions(int alias)
    {
        var owner = Owners.FirstOrDefault(x => x.Alias == alias);
        if (owner is null)
            return [];
        var snapshot = snapshots.FirstOrDefault(x => aliases.GetValueOrDefault(x.Token) == alias);
        return snapshot?.HistoricalPositions?.Present(alias) ?? [];
    }
    public DateTimeOffset? CapturedAt => snapshots.Count == 0 ? null : snapshots.Max(x => x.CapturedAt);
    public DateTimeOffset? RosterCapturedAt => roster?.CapturedAt;
    public string PositionStage => positionReason ?? "none";
    public string FinderStage => finderStage ?? "none";
    public double LastCaptureMilliseconds
    {
        get; private set;
    }
    public double MaximumCaptureMilliseconds
    {
        get; private set;
    }
    public double LastFinderMilliseconds
    {
        get; private set;
    }
    public double MaximumFinderMilliseconds
    {
        get; private set;
    }
    public string MarketStage => market.Stage;
    public string EquipmentStage => equipment.Stage;
    public int MarketCachedOwners => market.CachedOwners;
    public int EquipmentCachedOwners => equipment.CachedOwners;
    public bool MarketCacheWritable => market.CacheWritable;
    public bool EquipmentCacheWritable => equipment.CacheWritable;
    public bool MarketCacheWritePending => market.CacheWritePending;
    public bool EquipmentCacheWritePending => equipment.CacheWritePending;
    public bool MarketCacheWriteFailed => market.CacheWriteFailed;
    public bool EquipmentCacheWriteFailed => equipment.CacheWriteFailed;
    public RetainerCacheFailure? MarketCacheLoadFailure => market.CacheLoadFailure;
    public RetainerCacheFailure? EquipmentCacheLoadFailure => equipment.CacheLoadFailure;
    public bool MarketCacheRecoveredOnLoad => market.CacheRecoveredOnLoad;
    public bool EquipmentCacheRecoveredOnLoad => equipment.CacheRecoveredOnLoad;

    public void ForgetCurrentCache()
    {
        if (store is not null)
            writer.Discard(store.FilePath);
        if (rosterStore is not null)
            rosterWriter.Discard(rosterStore.FilePath);
        market.ForgetCurrentCache();
        equipment.ForgetCurrentCache();
        dirty = false;
        SwitchScope(0);
    }

    public void SwitchScope(ulong currentCharacter)
    {
        CancelFullRefreshVisit();
        market.SwitchScope(currentCharacter);
        equipment.SwitchScope(currentCharacter);
        marketRevision = market.Revision;
        QueueSave();
        snapshots.Clear();
        aliases.Clear();
        Containers = [];
        Owners = [];
        DisplayOrder = new([]);
        store = null;
        membership = null;
        rosterStore = null;
        roster = rosterCandidate = null;
        rosterConfirmed = false;
        writable = rosterWritable = false;
        dirty = false;
        CacheLoadFailure = null;
        CacheRecoveredOnLoad = false;
        finderCandidates.Clear();
        finderAccepted.Clear();
        directQuantityOwners.Clear();
        nextFinderRead = lastInteraction = default;
        stableIdleReads = 0;
        emptyRechecks.Clear();
        finderError = null;
        finderStage = null;
        LastCaptureMilliseconds = MaximumCaptureMilliseconds = 0;
        LastFinderMilliseconds = MaximumFinderMilliseconds = 0;
        ResetVisit();
        positionReason = null;
        lastError = null;
        SetState(RetainerCaptureState.Unknown);
        if (currentCharacter == 0)
            return;
        try
        {
            store = partitions.OpenRetainers(currentCharacter);
            var pending = writer.Find(store.FilePath);
            if (pending is not null)
            {
                snapshots.AddRange(pending.Entries);
                membership = pending.Membership;
            }
            else
            {
                var restored = store.LoadState();
                snapshots.AddRange(restored?.Entries ?? []);
                membership = restored?.Membership;
                CacheRecoveredOnLoad = store.RecoveredOnLoad;
                if (CacheRecoveredOnLoad)
                    trace.Event("inventory.retainer.cacheRecovered", "source=backup");
            }
            writable = true;
            Rebuild();
            if (store.RequiresUpgrade)
            {
                // 恢复完成后排入既有后台写入器，不在Framework同步改盘；保留原始采样时间。
                dirty = true;
                dirtySince = lastChange = DateTimeOffset.UtcNow;
                trace.Event("inventory.retainer.cacheUpgradeQueued", $"owners={snapshots.Count};schema=3");
            }
            SetState(RetainerCaptureState.Waiting);
            trace.Event("inventory.retainer.cacheLoaded", $"owners={snapshots.Count};containers={Containers.Count};{PositionCounts()}");
        }
        catch (Exception ex)
        {
            CacheLoadFailure = store?.LastLoadFailure;
            // 主文件与备份都损坏时，保留“没有可恢复历史”的提示，但允许后续
            // 重新采到的新鲜快照写回同一路径。未来 schema、作用域或代次不匹配
            // 仍保持只读，不能被当前版本覆盖。
            if (CacheLoadFailure?.RequiresReset == true)
            {
                writable = true;
                trace.Event("inventory.retainer.cacheRebuildAvailable",
                    $"reason={CacheLoadFailure.Code}");
            }
            Fault("inventory.retainer.cacheLoad", ex, CacheLoadFailure?.Code.ToString() ?? "Unknown");
        }
        // 两份缓存分别保护，名单文件损坏/未来schema不能阻断已知库存恢复，反之亦然。
        try
        {
            rosterStore = partitions.OpenRetainerRoster(currentCharacter);
            roster = rosterWriter.Find(rosterStore.FilePath) ?? rosterStore.Load();
            rosterWritable = true;
            Rebuild();
            if (rosterStore.RecoveredOnLoad)
                trace.Event("inventory.retainer.rosterRecovered", "source=backup");
        }
        catch (Exception ex)
        {
            rosterWritable = rosterStore?.CanRebuildAfterLoadFailure == true;
            trace.Event("inventory.retainer.rosterReadRejected", $"rebuild={rosterWritable}");
            Fault("inventory.retainer.rosterLoad", ex);
        }
    }
    public void Suspend()
    {
        CancelFullRefreshVisit();
        market.Suspend();
        equipment.Suspend();
        PositionState("runtimeSuspended");
        ResetVisit();
        SetState(store is null ? RetainerCaptureState.Unknown : RetainerCaptureState.Unavailable);
    }
    private void ResetVisit()
    {
        EndVisit("contextUnavailable");
        gate.Reset();
        activeToken = 0;
        activeObject = 0;
        nextSample = default;
        rosterCandidate = null;
    }
    private void EndVisit(string reason)
    {
        if (activeToken != 0)
            trace.Event("inventory.retainer.visitEnded", $"updated={visitAccepted};reason={reason};positionStage={positionReason ?? "none"}");
        visitAccepted = false;
        confirmedWithdrawalSample = null;
    }
    private void PositionState(string reason)
    {
        if (positionReason == reason)
            return;
        positionReason = reason;
        trace.Event("inventory.retainer.position", $"reason={reason}");
    }
    private string PositionCounts() => $"quantityOnly={snapshots.Count(x => !x.HasPositions)};rawPositions={snapshots.Count(x => x.HasPositions && x.Order is null)};mappedPositions={snapshots.Count(x => x.Order is not null)}";
    public void MarkPending(DateTimeOffset now)
    {
        // InventoryChangedRaw 是全局事件，不能证明当前雇员的容器发生了变化。
        // 只缩短下一次重读的等待，不反复顺延，也不撤销已经接收的访问状态。
        // 完整容器双读和跨帧一致性负责识别真实变动；频繁事件不能饿死采集。
        stableIdleReads = 0;
        var deadline = now + TimeSpan.FromMilliseconds(250);
        if (nextSample > deadline)
            nextSample = deadline;
        if (nextFinderRead > deadline)
            nextFinderRead = deadline;
        market.MarkPending(now);
    }
    public void Refresh(DateTimeOffset now, bool force = false)
    {
        if (store is null)
            return;
        try
        {
            // 轻量身份观察不受背包250ms/2秒扫描间隔限制，每个Framework更新执行。
            var context = observe(now);
            if (context is not null)
            {
                ObserveRoster(context.Roster, now);
                // 管理器名单可以在关闭传唤铃后继续就绪；只有列表/活动访问才延长快速补采期。
                if (context.IsListOpen || context.ActiveToken != 0)
                {
                    if (now - lastInteraction >= TimeSpan.FromSeconds(5))
                        nextFinderRead = default;
                    lastInteraction = now;
                }
            }
            market.Refresh(now, context, () => observe(now), force);
            equipment.Refresh(now, context, () => observe(now));
            if (marketRevision != market.Revision)
            {
                marketRevision = market.Revision;
                Rebuild();
            }
            // observe 可能因为传唤铃刚关闭、UI 正在切换而暂时为空。
            // 只有已经观察到上下文并空闲至少五秒，才把后续 Finder 变化视为离开活动访问后的补采；
            // 活动访问刚丢失时仍保留 direct 数量优先级，避免旧缓存覆盖刚读到的当前容器。
            var allowUnobservedFinderChanges = context is null
                && lastInteraction != default
                && now - lastInteraction >= TimeSpan.FromSeconds(5);
            if (force || context?.ActiveToken != activeToken && context != null)
            {
                stableIdleReads = 0;
                nextFinderRead = default;
            }
            RefreshFinder(now, context?.Roster.Entries ?? roster?.Entries
                ?? snapshots.Select(x => new RetainerRosterEntry(x.Token, x.Name)).ToArray(), context?.ActiveToken,
                context is not null, allowUnobservedFinderChanges);
            if (context is null)
            {
                ResetVisit();
                PositionState("observationUnavailable");
                SetState(RetainerCaptureState.Waiting);
                return;
            }
            if (context.ActiveToken != activeToken || context.ObjectId != activeObject)
            {
                EndVisit("selectionChanged");
                gate.Reset();
                activeToken = context.ActiveToken;
                activeObject = context.ObjectId;
                nextSample = default;
                positionReason = null;
                trace.Event("inventory.retainer.visit", $"active={activeToken != 0}");
            }
            if (activeToken == 0)
            {
                gate.Reset();
                PositionState("noActiveVisit");
                SetState(RetainerCaptureState.Waiting);
                return;
            }
            if (!force && now < nextSample)
                return;
            nextSample = now + TimeSpan.FromMilliseconds(250);
            RetainerSnapshot? sample;
            var started = Stopwatch.GetTimestamp();
            try
            {
                sample = capture(now);
            }
            finally
            {
                LastCaptureMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                MaximumCaptureMilliseconds = Math.Max(MaximumCaptureMilliseconds, LastCaptureMilliseconds);
            }
            if (sample is null)
            {
                gate.Reset();
                PositionState("rawSampleUnavailable");
                SetState(RetainerCaptureState.Waiting);
                return;
            }
            var after = observe(now);
            if (sample.Token != activeToken || after is null || after.ActiveToken != activeToken || after.ObjectId != activeObject
                || !context.Roster.SameContents(after.Roster))
            {
                PositionState("identityChangedDuringRead");
                ResetVisit();
                SetState(RetainerCaptureState.Stabilizing);
                return;
            }
            // 每个受检活动样本都保持数量优先级，包括格位已知且数量未变的访问。
            // Finder可以确认它，但不能用仍滞后的数量覆盖本次活动容器。
            directQuantityOwners.Add(sample.Token);
            if (!gate.Accept(sample))
            {
                // 活动物品栏的整份样本已经完成双读、容器校验和雇员身份前后核对。
                // 这些门禁足以确认数量，但还不足以把可能正在排序的样本当成稳定格位。
                // 先发布数量快照，避免快速关闭雇员窗口时连数量也被稳定期一起丢掉；
                // 真实格位仍由两秒稳定期和 Finder 对账保护。
                if (EmptyInventory(sample))
                {
                    emptyRechecks.Add(sample.Token);
                    PositionState("emptyAwaitingStability");
                    SetState(RetainerCaptureState.Stabilizing);
                    return;
                }
                emptyRechecks.Remove(sample.Token);
                CaptureQuantityOnly(sample, now, "verifiedDirectSample");
                PositionState(sample.Order is null ? "rawSampleAwaitingStability" : "mappedSampleAwaitingStability");
                SetState(RetainerCaptureState.Stabilizing);
                return;
            }
            emptyRechecks.Remove(sample.Token);
            // 已受检的活动容器可以发布数量；格位仍需稳定的按雇员键数量对账。
            string? rejection = !finderAccepted.TryGetValue(sample.Token, out var known) ? "stableKeyedSampleMissing"
                : !known.SameQuantities(sample) ? "keyedQuantityMismatch"
                : !finderCandidates.TryGetValue(sample.Token, out var latest) || !known.SameContents(latest) ? "keyedSampleChanging" : null;
            // 自己发起且已双向确认的转移提供了本次访问的归属连续性。
            // Finder可能直到关窗才更新；仍要求完整原始槽位与已确认样本相同，
            // 并经过上方身份前后核验和两秒稳定期，不能将任意新样本当作已确认转移。
            var confirmedWithdrawal = confirmedWithdrawalSample is { } confirmed
                && sample.HasPositions && confirmed.Token == sample.Token && confirmed.Name == sample.Name
                && confirmed.Containers.Zip(sample.Containers).All(x => x.First.Slots.SequenceEqual(x.Second.Slots));
            if (rejection is not null && !confirmedWithdrawal)
            {
                CaptureQuantityOnly(sample, now, rejection);
                visitAccepted = true;
                PositionState(rejection);
                SetState(RetainerCaptureState.Stabilizing);
                return;
            }
            PositionState(sample.Order is null ? "acceptedRawWithoutDisplayOrder" : "acceptedMappedPositions");
            visitAccepted = true;
            nextSample = now + TimeSpan.FromSeconds(2);
            var index = snapshots.FindIndex(x => x.Token == sample.Token);
            if (index < 0 && snapshots.Count == 10)
                throw new InvalidDataException("Retainer owner limit exceeded.");
            var changed = index < 0 || !snapshots[index].SameContents(sample);
            // 相同内容最多每分钟更新持久采样时间；避免2秒保底采样引起持续磁盘写入/索引重建。
            if (changed || fullRefreshToken == sample.Token || now - snapshots[index].CapturedAt >= TimeSpan.FromMinutes(1))
            {
                if (index < 0)
                    snapshots.Add(sample);
                else
                {
                    var previous = snapshots[index];
                    var history = sample.HasPositions ? null : previous.PositionHistory() ?? previous.HistoricalPositions;
                    snapshots[index] = new(sample.Token, sample.CapturedAt, sample.Containers, sample.Order, sample.Name,
                        sample.PositionCapturedAt, history);
                }
                Rebuild();
                // 新鲜快照已接管损坏历史；保留未来 schema/作用域保护的错误不被清除。
                if (CacheLoadFailure?.RequiresReset == true)
                    CacheLoadFailure = null;
                if (!dirty)
                    dirtySince = now;
                dirty = true;
                lastChange = now;
                trace.Event("inventory.retainer.captured", $"owners={snapshots.Count};containers={Containers.Count};displayOrder={sample.Order is not null};changed={changed}");
            }
            lastError = null;
            PositionReceipt = new(sample.Token, ++positionReceiptRevision, now, sample.Order is not null);
            if (confirmedWithdrawal && sample.Order is not null)
            {
                confirmedWithdrawalSample = null;
                trace.Event("inventory.retainer.withdrawalRecaptured", "source=confirmedTransfer;finderReconciled=" + (rejection is null));
            }
            if (fullRefreshToken == sample.Token && sample.Order is not null)
            {
                fullRefreshToken = 0;
                QueueSave();
            }
            SetState(RetainerCaptureState.Captured);
        }
        catch (Exception ex)
        {
            market.Suspend();
            ResetVisit();
            Fault("inventory.retainer.capture", ex);
        }
    }
    private void RefreshFinder(DateTimeOffset now, IReadOnlyList<RetainerRosterEntry> owners,
        ulong? observedActiveToken, bool contextObserved, bool allowUnobservedChanges)
    {
        if (now < nextFinderRead)
            return;
        var rapid = now - lastInteraction < TimeSpan.FromSeconds(5);
        nextFinderRead = now + (rapid ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(2));
        var publish = false;
        var stable = !rapid && fullRefreshToken == 0 && confirmedWithdrawalSample == null;
        try
        {
            IReadOnlyList<RetainerSnapshot> samples;
            var started = Stopwatch.GetTimestamp();
            try
            {
                samples = readFinder(now, owners);
            }
            finally
            {
                LastFinderMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                MaximumFinderMilliseconds = Math.Max(MaximumFinderMilliseconds, LastFinderMilliseconds);
            }
            SetFinderStage($"read:{samples.Count};context={contextObserved};allow={allowUnobservedChanges}");
            var allowed = owners.Select(x => x.Token).ToHashSet();
            if (samples.Count > 10 || owners.Count > 10 || allowed.Count != owners.Count || allowed.Contains(0))
                throw new InvalidDataException("Invalid keyed inventory context.");
            // 同键冲突两份都不采纳；单个坏样本不得撤销同批其他已独立验证的键。
            var valid = samples.GroupBy(x => x.Token).Where(g => g.Count() == 1 && allowed.Contains(g.Key))
                .Select(g => g.Single()).Where(x => !x.HasPositions && x.CapturedAt == now
                    && !snapshots.Any(old => old.Token == x.Token && old.CapturedAt > x.CapturedAt)).ToArray();
            if (valid.Length != samples.Count)
                trace.Event("inventory.retainer.finderRejected", $"invalidOwnerOrSample={samples.Count - valid.Length}");
            stable &= valid.Length == owners.Count && valid.Length > 0;
            var present = valid.Select(x => x.Token).ToHashSet();
            foreach (var token in finderCandidates.Keys.Where(x => !present.Contains(x)).ToArray())
                finderCandidates.Remove(token);
            foreach (var sample in valid)
            {
                var consistent = finderCandidates.TryGetValue(sample.Token, out var previous) && previous.SameContents(sample);
                stable &= consistent && previous!.CapturedAt < sample.CapturedAt;
                if (consistent && previous!.CapturedAt >= sample.CapturedAt)
                    continue;
                var identityRenamed = finderCandidates.TryGetValue(sample.Token, out previous) && previous.Name != sample.Name;
                finderCandidates[sample.Token] = sample;
                if (!consistent)
                {
                    SetFinderStage("candidateAwaitingStability");
                    continue;
                }

                // 观察失败不等于已结束访问。暂存候选，不提前推进稳定基线；
                // 身份恢复后仍能识别本次真正的数量变化。
                var index = snapshots.FindIndex(x => x.Token == sample.Token);
                var hasDirect = index >= 0 && directQuantityOwners.Contains(sample.Token);
                var direct = hasDirect ? snapshots[index] : null;
                if (hasDirect && !direct!.SameQuantities(sample)
                    && !contextObserved && !allowUnobservedChanges)
                {
                    SetFinderStage("directQuantityProtected");
                    continue;
                }

                var hasAccepted = finderAccepted.TryGetValue(sample.Token, out var accepted);
                var quantityChanged = hasAccepted && !accepted!.SameQuantities(sample);
                var changed = !hasAccepted || !accepted!.SameContents(sample);
                finderAccepted[sample.Token] = sample;
                // Finder 空摘要只可作为现场对账凭据，不能独立证明首次为空或清除最后一件。
                if (EmptyInventory(sample) && (index < 0 || !EmptyInventory(snapshots[index])))
                {
                    emptyRechecks.Add(sample.Token);
                    SetFinderStage("emptyRequiresVisit");
                    stable = false;
                    continue;
                }
                emptyRechecks.Remove(sample.Token);
                if (index >= 0 && hasDirect)
                {
                    if (direct!.SameQuantities(sample))
                        directQuantityOwners.Remove(sample.Token);
                    else if (sample.Token == observedActiveToken
                        || !contextObserved && !allowUnobservedChanges
                        || hasAccepted && !quantityChanged && !allowUnobservedChanges)
                    {
                        SetFinderStage("finderQuantityDeferred");
                        continue;
                    }
                    else
                    {
                        directQuantityOwners.Remove(sample.Token);
                        changed = true;
                    }
                }
                if (!changed && !identityRenamed && index >= 0 && now - snapshots[index].CapturedAt < TimeSpan.FromMinutes(1))
                    continue;
                // 初次补采/重载后finderAccepted尚空，不能因此丢掉磁盘已核实的格位。
                // 数量变化优先尝试叠加到缓存格位；无法无歧义映射时再退回数量摘要。
                if (index >= 0 && snapshots[index].HasPositions && snapshots[index].SameQuantities(sample))
                {
                    if (changed)
                        trace.Event("inventory.retainer.positionsPreserved", $"reason=equalKeyedQuantities;displayOrder={snapshots[index].Order is not null}");
                    if (changed || identityRenamed || now - snapshots[index].CapturedAt >= TimeSpan.FromMinutes(1))
                    {
                        var positionSnapshot = snapshots[index];
                        snapshots[index] = new(positionSnapshot.Token, sample.CapturedAt, positionSnapshot.Containers, positionSnapshot.Order, sample.Name,
                            positionSnapshot.PositionCapturedAt, positionSnapshot.HistoricalPositions);
                        publish = true;
                        if (!dirty)
                            dirtySince = now;
                        dirty = true;
                        lastChange = now;
                        trace.Event("inventory.retainer.quantityConfirmed", $"positionsKnown=True;positionAgeSeconds={(int)(sample.CapturedAt - positionSnapshot.PositionCapturedAt!.Value).TotalSeconds}");
                    }
                    continue;
                }
                if (index >= 0 && snapshots[index].HasPositions
                    && TryOverlayCachedPositions(index, sample, now, "stableKeyedQuantity", deferred: true))
                {
                    publish = true;
                    continue;
                }
                if (index < 0 && snapshots.Count == 10)
                    throw new InvalidDataException("Retainer owner limit exceeded.");
                RetainerPositionHistory? historicalPositions = null;
                if (index >= 0)
                {
                    historicalPositions = snapshots[index].PositionHistory() ?? snapshots[index].HistoricalPositions;
                    if (snapshots[index].HasPositions)
                        trace.Event("inventory.retainer.positionsInvalidated", $"reason=keyedQuantitiesChanged;displayOrder={snapshots[index].Order is not null};historyKept=True");
                }
                if (index < 0)
                    snapshots.Add(sample);
                else
                    snapshots[index] = new(sample.Token, sample.CapturedAt, sample.Containers, sample.Order, sample.Name,
                    historicalPositions: historicalPositions);
                publish = true;
                // 即使没有打开雇员背包，稳定的按键数量也足以重建损坏历史。
                if (CacheLoadFailure?.RequiresReset == true)
                    CacheLoadFailure = null;
                if (!dirty)
                    dirtySince = now;
                dirty = true;
                lastChange = now;
                trace.Event("inventory.retainer.keyedCaptured", $"owners={snapshots.Count};changed={changed};renamed={identityRenamed};positions=False");
            }
            finderError = null;
            stableIdleReads = stable && !publish && directQuantityOwners.Count == 0 ? Math.Min(8, stableIdleReads + 1) : 0;
            if (stableIdleReads >= 4)
                nextFinderRead = now + TimeSpan.FromSeconds(stableIdleReads >= 8 ? 8 : 4);
        }
        catch (Exception ex)
        {
            stableIdleReads = 0;
            finderCandidates.Clear();
            if (finderError != ex.GetType().Name)
                trace.Fault("inventory.retainer.finder", ex);
            finderError = ex.GetType().Name;
        }
        finally
        {
            if (publish)
            {
                Rebuild();
                trace.Event("inventory.retainer.finderPublished");
            }
        }
    }
    private void SetFinderStage(string stage)
    {
        if (finderStage == stage)
            return;
        finderStage = stage;
        trace.Event("inventory.retainer.finderStage", stage);
    }
    private void CaptureQuantityOnly(RetainerSnapshot sample, DateTimeOffset now, string reason)
    {
        var index = snapshots.FindIndex(x => x.Token == sample.Token);
        if (index < 0 && snapshots.Count == 10)
            throw new InvalidDataException("Retainer owner limit exceeded.");

        var previous = index < 0 ? null : snapshots[index];
        // 重新打开同一雇员时，完整样本的数量已经核实，但新的排序/格位仍在稳定期。
        // 只有现场格位也相同才保留；总量相等不能证明拆分/合并后的占用格仍相等。
        if (previous is { HasPositions: true } && previous.SameQuantities(sample)
            && (!sample.HasPositions || previous.Containers.Zip(sample.Containers).All(x => x.First.Slots.SequenceEqual(x.Second.Slots))
                && (previous.Order is null || sample.Order is null || previous.Order.SequenceEqual(sample.Order))))
        {
            if (previous.Name != sample.Name)
            {
                snapshots[index] = new(previous.Token, previous.CapturedAt, previous.Containers, previous.Order,
                    sample.Name, previous.PositionCapturedAt, previous.HistoricalPositions);
                Rebuild();
                dirty = true;
                dirtySince = dirtySince == default ? now : dirtySince;
                lastChange = now;
            }
            return;
        }
        if (index >= 0 && previous is { HasPositions: true }
            && TryOverlayCachedPositions(index, sample, now, reason))
            return;

        var history = previous?.PositionHistory() ?? previous?.HistoricalPositions;
        var quantityOnly = sample.AsQuantityOnly(history);
        directQuantityOwners.Add(sample.Token);
        var changed = previous is null || !previous.SameContents(quantityOnly);
        if (!changed && now - previous!.CapturedAt < TimeSpan.FromMinutes(1))
            return;

        if (index < 0)
            snapshots.Add(quantityOnly);
        else
            snapshots[index] = quantityOnly;
        Rebuild();
        if (CacheLoadFailure?.RequiresReset == true)
            CacheLoadFailure = null;
        if (!dirty)
            dirtySince = now;
        dirty = true;
        lastChange = now;
        lastError = null;
        trace.Event("inventory.retainer.quantityCaptured",
            $"owners={snapshots.Count};changed={changed};positions=False;reason={reason}");
    }
    private bool TryOverlayCachedPositions(int index, RetainerSnapshot observed, DateTimeOffset now, string reason, bool deferred = false)
    {
        var previous = snapshots[index];
        if (!previous.TryOverlayQuantities(observed, out var overlaid))
            return false;

        var changed = !previous.SameContents(overlaid!);
        if (!changed && now - previous.CapturedAt < TimeSpan.FromMinutes(1))
            return true;

        snapshots[index] = overlaid!;
        if (!deferred)
            Rebuild();
        if (CacheLoadFailure?.RequiresReset == true)
            CacheLoadFailure = null;
        if (!dirty)
            dirtySince = now;
        dirty = true;
        lastChange = now;
        lastError = null;
        trace.Event("inventory.retainer.positionsOverlaid",
            $"reason={reason};positionAgeSeconds={(int)(now - overlaid!.PositionCapturedAt!.Value).TotalSeconds};changed={changed}");
        return true;
    }
    private void ObserveRoster(RetainerRosterSnapshot sample, DateTimeOffset now)
    {
        // 只比较身份、名字与职业/等级，不因派遣计时/金币变化而重新等待；双重复制之外再跨帧确认。
        if (rosterCandidate is null || !rosterCandidate.SameContents(sample))
        {
            rosterCandidate = sample;
            rosterSince = now;
            return;
        }
        if (now <= rosterSince)
            return;
        var changed = roster is null || !roster.SameContents(sample);
        if (!changed && rosterConfirmed && now - roster!.CapturedAt < TimeSpan.FromMinutes(1))
            return;
        roster = sample;
        rosterConfirmed = true;
        var retired = RetainRosterOwners(sample, now);
        if (changed || retired)
        {
            stableIdleReads = 0;
            nextFinderRead = default;
            Rebuild();
            trace.Event("inventory.retainer.roster", $"owners={Owners.Count};cached={CachedOwners}");
        }
        if (rosterWritable && rosterStore is { } target)
            rosterWriter.Put(target.FilePath, sample, target.Save);
    }

    private bool RetainRosterOwners(RetainerRosterSnapshot sample, DateTimeOffset now)
    {
        // 仅消费已跨帧确认的完整名单；单帧缺项或观察失败不能删除历史。
        var currentMembership = RetainerCacheMembership.Latest(membership, RetainerCacheMembership.FromRoster(sample))!;
        var membershipChanged = !ReferenceEquals(membership, currentMembership);
        membership = currentMembership;
        var current = membership.Tokens.ToHashSet();
        var removed = snapshots.RemoveAll(snapshot => !current.Contains(snapshot.Token));
        foreach (var token in finderCandidates.Keys.Where(token => !current.Contains(token)).ToArray())
            finderCandidates.Remove(token);
        foreach (var token in finderAccepted.Keys.Where(token => !current.Contains(token)).ToArray())
            finderAccepted.Remove(token);
        directQuantityOwners.IntersectWith(current);
        emptyRechecks.IntersectWith(current);
        var previousMarketRevision = market.Revision;
        market.RetainOwners(sample, now);
        equipment.RetainOwners(sample, now);

        // aliases 故意保留：本会话中已经使用的别名不能分配给新雇员。
        if (removed > 0 || membershipChanged)
        {
            if (!dirty)
                dirtySince = now;
            dirty = true;
            lastChange = now;
            if (removed > 0)
                trace.Event("inventory.retainer.retired", $"owners={removed}");
        }
        return removed > 0 || market.Revision != previousMarketRevision;
    }

    public void Tick(DateTimeOffset now)
    {
        if (dirty && (now - lastChange >= TimeSpan.FromSeconds(2) || now - dirtySince >= TimeSpan.FromSeconds(10)))
            QueueSave();
        market.Tick(now);
        equipment.Tick(now);
        writer.Tick(now);
        rosterWriter.Tick(now);
    }
    private void Rebuild()
    {
        var entries = roster?.Entries ?? snapshots.Select(x => new RetainerRosterEntry(x.Token, x.Name))
            .Concat(market.Tokens.Select(x => new RetainerRosterEntry(x, null))).DistinctBy(x => x.Token).ToArray();
        foreach (var entry in entries)
            if (!aliases.ContainsKey(entry.Token))
                aliases.Add(entry.Token, aliases.Count + 1);
        // 身份用Token关联；非空的新名单名称覆盖旧值，但未解码的空名称不擦除已知姓名。
        var latestNames = entries.Where(x => x.Name is not null).ToDictionary(x => x.Token, x => x.Name!);
        var namesChanged = false;
        for (var i = 0; i < snapshots.Count; i++)
        {
            var snapshot = snapshots[i];
            if (!latestNames.TryGetValue(snapshot.Token, out var name)
                || string.Equals(snapshot.Name, name, StringComparison.Ordinal))
                continue;
            snapshots[i] = new(snapshot.Token, snapshot.CapturedAt, snapshot.Containers, snapshot.Order, name,
                snapshot.PositionCapturedAt, snapshot.HistoricalPositions);
            namesChanged = true;
        }
        if (namesChanged)
        {
            var now = roster?.CapturedAt ?? DateTimeOffset.UtcNow;
            if (!dirty)
                dirtySince = now;
            dirty = true;
            lastChange = now;
        }
        Owners = Array.AsReadOnly(entries.Select(x =>
        {
            var inventory = snapshots.Find(s => s.Token == x.Token);
            return new RetainerOwner(aliases[x.Token], x.Name ?? inventory?.Name, inventory?.CapturedAt, x.Profession,
                inventory?.PositionCapturedAt, inventory?.HistoricalPositions?.CapturedAt, market.CapturedAt(x.Token));
        }).ToArray());
        DisplayOrder = new(Owners.Select(x => x.Alias));
        var visible = entries.Select(x => x.Token).ToHashSet();
        var nextContainers = Array.AsReadOnly(DisplayOrder.Order(
            snapshots.Where(x => visible.Contains(x.Token)).SelectMany(x => x.Present(aliases[x.Token]))
                .Concat(market.Present(aliases, visible)), x => x.Source, x => x.Owner).ToArray());
        // CapturedAt is refreshed periodically even when the verified slots did not change.
        // Keep the published storage projection stable for that timestamp-only update; the
        // workspace uses this reference as the input revision for item browsing and layout.
        // Replacing it would cancel/restart the browse on every periodic retainer read and
        // briefly clear the match set, which makes the inventory view flash.
        if (!SameStorageProjection(Containers, nextContainers))
            Containers = nextContainers;
    }
    private static bool SameStorageProjection(IReadOnlyList<StorageContainer> left,
        IReadOnlyList<StorageContainer> right)
    {
        if (left.Count != right.Count)
            return false;
        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (a.Source != b.Source || a.Owner != b.Owner || a.Container != b.Container
                || a.Capacity != b.Capacity || a.Quality != b.Quality || a.IsComplete != b.IsComplete
                || a.PositionKind != b.PositionKind || a.RosterListings != b.RosterListings
                || !a.Slots.SequenceEqual(b.Slots))
                return false;
        }
        return true;
    }
    private void SetState(RetainerCaptureState state)
    {
        if (State == state)
            return;
        State = state;
        trace.Event("inventory.retainer.state", $"state={state}");
    }
    private void Fault(string operation, Exception ex, string? reason = null)
    {
        if (lastError != ex.GetType().Name)
            trace.Fault(operation, ex, reason is null ? "" : $"reason={reason}");
        lastError = ex.GetType().Name;
        SetState(RetainerCaptureState.Error);
    }
    private void QueueSave()
    {
        if (!dirty || !writable || store is null)
            return;
        var target = store;
        writer.Put(target.FilePath, new(snapshots.ToArray(), membership), target.Save);
        trace.Event("inventory.retainer.cacheQueued", PositionCounts());
        dirty = false;
    }
    public void Dispose()
    {
        CancelFullRefreshVisit();
        try
        {
            QueueSave();
            EndVisit("dispose");
            // 不等待无界磁盘IO；最后一份不可变快照由独立写入者完成。
            writer.Dispose();
            rosterWriter.Dispose();
            market.Dispose();
            equipment.Dispose();
        }
        finally
        {
            gate.Reset();
            snapshots.Clear();
            aliases.Clear();
            finderCandidates.Clear();
            finderAccepted.Clear();
            directQuantityOwners.Clear();
            roster = rosterCandidate = null;
            rosterConfirmed = false;
            store = null;
            membership = null;
            rosterStore = null;
            writable = rosterWritable = dirty = false;
            Containers = [];
            Owners = [];
            DisplayOrder = new([]);
            activeToken = 0;
            activeObject = 0;
            State = RetainerCaptureState.Unknown;
        }
    }
}
