using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

/// <summary>当前角色背包历史的防抖持久化；失败/抑制/登出不能将有效历史覆盖为空。</summary>
public sealed class CharacterInventorySource(DiagnosticTrace trace, CharacterDataPartition partitions) : IDisposable
{
    private readonly InventoryCacheWriter<CharacterInventorySample> writer = new(trace, "inventory.cache");
    private CharacterInventoryCacheStore? store;
    private bool writable, dirty;
    private DateTimeOffset dirtySince, lastChange;
    public CharacterInventorySample? Sample
    {
        get; private set;
    }
    public bool CacheWritable => writable && store is not null && !writer.HasFailed(store.FilePath);

    public void ForgetCurrentCache()
    {
        if (store is not null)
            writer.Discard(store.FilePath);
        Sample = null;
        store = null;
        writable = dirty = false;
    }

    public void SwitchScope(ulong currentCharacter)
    {
        QueueSave();
        Sample = null;
        store = null;
        writable = false;
        dirty = false;
        if (currentCharacter == 0)
            return;
        try
        {
            store = partitions.OpenInventory(currentCharacter);
            Sample = writer.Find(store.FilePath) ?? store.Load();
            writable = true;
            if (store.RecoveredOnLoad)
                trace.Event("inventory.cache.recovered", "source=backup");
            trace.Event("inventory.cache.loaded", $"available={Sample is not null};displayOrder={Sample?.Order is not null}");
        }
        catch (Exception ex)
        {
            writable = store?.CanRebuildAfterLoadFailure == true;
            trace.Event("inventory.cache.readRejected", $"rebuild={writable}");
            trace.Fault("inventory.cache.load", ex);
        }
    }
    public void Observe(CharacterInventorySample? sample, DataQuality quality, DateTimeOffset now)
    {
        if (store is null || sample is null || quality != DataQuality.Fresh || ReferenceEquals(sample, Sample))
            return;
        if (Sample is not null && Sample.SameContents(sample) && sample.CapturedAt - Sample.CapturedAt < TimeSpan.FromMinutes(1))
            return;
        Sample = sample;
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
    private void QueueSave()
    {
        if (!dirty || !writable || store is null || Sample is null)
            return;
        var target = store;
        writer.Put(target.FilePath, Sample, target.Save);
        dirty = false;
    }
    public void Dispose()
    {
        QueueSave();
        writer.Dispose();
    }
}
