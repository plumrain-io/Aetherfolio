using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

/// <summary>两组分别稳定采样；一组未加载/失败不阻止另一组，也不擦历史。始终只提供Stale证据。</summary>
public sealed class SaddlebagInventorySource(DiagnosticTrace trace, CharacterDataPartition partitions,
    Func<SaddlebagGroup, DateTimeOffset, SaddlebagSnapshot?> capture) : IDisposable
{
    private readonly SaddlebagCaptureGate[] gates = [new(), new()];
    private readonly SaddlebagSnapshot?[] snapshots = new SaddlebagSnapshot?[2];
    private readonly string?[] lastErrors = new string?[2];
    private readonly SaddlebagCaptureState[] states = new SaddlebagCaptureState[2];
    private readonly InventoryCacheWriter<SaddlebagSnapshot[]> writer = new(trace, "inventory.saddlebag.cache");
    private SaddlebagCacheStore? store;
    private bool writable, dirty;
    private DateTimeOffset dirtySince, lastChange;
    private DateTimeOffset nextRefresh;
    private DateTimeOffset? pendingSince;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan PendingDebounce = TimeSpan.FromMilliseconds(650);
    private static readonly TimeSpan MaximumPendingDelay = TimeSpan.FromSeconds(3);
    public IReadOnlyList<StorageContainer> Containers { get; private set; } = [];
    public bool CacheWritable => writable && store is not null && !writer.HasFailed(store.FilePath);
    public SaddlebagCaptureState State(SaddlebagGroup group) => states[Index(group)];
    public DateTimeOffset? CapturedAt(SaddlebagGroup group) => snapshots[Index(group)]?.CapturedAt;
    private static int Index(SaddlebagGroup group) => group is SaddlebagGroup.Normal or SaddlebagGroup.Premium
        ? (int)group : throw new ArgumentOutOfRangeException(nameof(group));
    public void ForgetCurrentCache()
    {
        if (store is not null)
            writer.Discard(store.FilePath);
        dirty = false;
        SwitchScope(0);
    }
    public void SwitchScope(ulong character)
    {
        QueueSave();
        Array.Clear(snapshots);
        Array.Clear(lastErrors);
        Containers = [];
        store = null;
        writable = dirty = false;
        MarkPending();
        Array.Clear(states);
        if (character == 0)
            return;
        try
        {
            store = partitions.OpenSaddlebags(character);
            foreach (var sample in writer.Find(store.FilePath) ?? store.Load())
                snapshots[Index(sample.Group)] = sample;
            writable = true;
            Rebuild();
            if (store.RecoveredOnLoad)
                trace.Event("inventory.saddlebag.cacheRecovered", "source=backup");
            foreach (var group in Enum.GetValues<SaddlebagGroup>())
                SetState(group, SaddlebagCaptureState.Waiting);
            trace.Event("inventory.saddlebag.cacheLoaded", $"groups={snapshots.Count(x => x is not null)};containers={Containers.Count}");
        }
        catch (Exception ex)
        {
            writable = store?.CanRebuildAfterLoadFailure == true;
            trace.Event("inventory.saddlebag.cacheReadRejected", $"rebuild={writable}");
            trace.Fault("inventory.saddlebag.cacheLoad", ex);
            foreach (var group in Enum.GetValues<SaddlebagGroup>())
                SetState(group, SaddlebagCaptureState.Error);
        }
    }
    public void MarkPending()
    {
        foreach (var gate in gates)
            gate.Reset();
        pendingSince = null;
        nextRefresh = default;
    }
    public void MarkPending(DateTimeOffset now)
    {
        // 全局库存事件不证明鞍囊内容变化；由实际样本决定是否重启稳定期。
        // 保留尾沿防抖，同时给持续事件设置上限，避免一直读不到第二个样本。
        pendingSince ??= now;
        var latest = pendingSince.Value + MaximumPendingDelay;
        var debounced = now + PendingDebounce;
        nextRefresh = debounced < latest ? debounced : latest;
    }
    public void Suspend()
    {
        MarkPending();
        foreach (var group in Enum.GetValues<SaddlebagGroup>())
            SetState(group, store is null ? SaddlebagCaptureState.Unknown : SaddlebagCaptureState.Unavailable);
    }
    public void Refresh(DateTimeOffset now)
    {
        if (store is null || now < nextRefresh)
            return;
        pendingSince = null;
        nextRefresh = now + RefreshInterval;
        foreach (var group in Enum.GetValues<SaddlebagGroup>())
        {
            var index = Index(group);
            try
            {
                var sample = capture(group, now);
                if (sample is null)
                {
                    gates[index].Reset();
                    if (states[index] != SaddlebagCaptureState.Recheck)
                        SetState(group, SaddlebagCaptureState.Waiting);
                    continue;
                }
                if (sample.Group != group)
                    throw new InvalidDataException("Saddlebag group mismatch.");
                // 隐藏期允许稳定的非空转移收尾，但绝不能用卸载时的清零建立空仓基线。
                if (sample.AfterClose && sample.Containers.All(c => !c.Locations.Any())
                    && snapshots[index]?.Containers.Any(c => c.Locations.Any()) != false)
                {
                    gates[index].Reset();
                    SetState(group, SaddlebagCaptureState.Recheck);
                    continue;
                }
                if (!gates[index].Accept(sample))
                {
                    SetState(group, SaddlebagCaptureState.Stabilizing);
                    continue;
                }
                var previous = snapshots[index];
                var changed = previous is null || !previous.SameContents(sample);
                if (changed || now - previous!.CapturedAt >= TimeSpan.FromMinutes(1))
                {
                    snapshots[index] = sample;
                    if (changed)
                        Rebuild();
                    if (!dirty)
                        dirtySince = now;
                    dirty = true;
                    lastChange = now;
                    trace.Event("inventory.saddlebag.captured", $"group={group};displayOrder={sample.Order is not null};changed={changed}");
                }
                lastErrors[index] = null;
                SetState(group, SaddlebagCaptureState.Captured);
            }
            catch (Exception ex)
            {
                gates[index].Reset();
                if (lastErrors[index] != ex.GetType().Name)
                    trace.Fault("inventory.saddlebag.capture", ex);
                lastErrors[index] = ex.GetType().Name;
                SetState(group, SaddlebagCaptureState.Error);
            }
        }
    }
    public void Tick(DateTimeOffset now)
    {
        if (dirty && (now - lastChange >= TimeSpan.FromSeconds(2) || now - dirtySince >= TimeSpan.FromSeconds(10)))
            QueueSave();
        writer.Tick(now);
    }
    private void Rebuild() => Containers = Array.AsReadOnly(snapshots.Where(x => x is not null).SelectMany(x => x!.Present()).ToArray());
    private void SetState(SaddlebagGroup group, SaddlebagCaptureState state)
    {
        var index = Index(group);
        if (states[index] == state)
            return;
        states[index] = state;
        trace.Event("inventory.saddlebag.state", $"group={group};state={state}");
    }
    private void QueueSave()
    {
        if (!dirty || !writable || store is null)
            return;
        var target = store;
        writer.Put(target.FilePath, snapshots.Where(x => x is not null).Select(x => x!).ToArray(), x => target.Save(x));
        dirty = false;
    }
    public void Dispose()
    {
        QueueSave();
        MarkPending();
        writer.Dispose();
    }
}
