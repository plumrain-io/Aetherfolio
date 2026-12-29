using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

static class CacheMaintenanceTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Cache maintenance assertion failed.");
    }
    private static void Until(Func<bool> predicate) => Check(SpinWait.SpinUntil(predicate, TimeSpan.FromSeconds(6)));
    private static CharacterInventorySample Sample(long quantity = 6) => new(DateTimeOffset.UtcNow,
        Enumerable.Range(0, 5).Select(page => new StorageContainer("current", 0, page == 4 ? 2001u : (uint)page,
            page == 4 ? 18 : 35, DataQuality.Fresh, true, SlotPositionKind.Storage,
            Enumerable.Range(0, page == 4 ? 18 : 35).Select(slot => page == 0 && slot == 0
                ? new StorageSlot(slot, new ItemKey(10), quantity) : new StorageSlot(slot, null, 0)))));
    private static RetainerSnapshot RetainerSample(DateTimeOffset at) => new(55, at,
        Enumerable.Range(0, 8).Select(page => new StorageContainer("retainer", 0,
            page == 7 ? 12001u : (uint)(10000 + page), page == 7 ? 18 : 25, DataQuality.Stale, true,
            SlotPositionKind.Storage, Enumerable.Range(0, page == 7 ? 18 : 25).Select(slot =>
                page == 0 && slot == 0
                    ? new StorageSlot(slot, new ItemKey(10), 6)
                    : new StorageSlot(slot, null, 0)))), name: "雇员");
    private static RetainerMarketSnapshot MarketSample(DateTimeOffset at) => new(55, at,
        Enumerable.Range(0, 20).Select(slot => slot == 0
            ? new StorageSlot(slot, new ItemKey(10), 3)
            : new StorageSlot(slot, null, 0)));
    private static RetainerEquipmentSnapshot EquipmentSample(DateTimeOffset at) => new(55, at, new(16, 50),
        Enumerable.Range(0, 14).Select(slot => new RetainerEquipmentSlot(slot, null,
            Enumerable.Range(0, 5).Select(_ => new RetainerMateria(0, 0)).ToArray())).ToArray(),
        100, 200, 300);
    public static void Register(Action<string, Action> test)
    {
        test("Cache reset confirmation cancel logout and character switch cannot delete data", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenInventory(1);
            store.Save(Sample());
            var state = new Workspace();
            state.ConfigureCacheMaintenance(root);
            try
            {
                state.RequestInventoryCacheReset();
                Check(state.InventoryCacheResetConfirmation && File.Exists(store.FilePath));
                state.CancelInventoryCacheReset();
                state.TickCacheMaintenance(1);
                Check(!state.InventoryCacheResetBusy && File.Exists(store.FilePath));
                state.RequestInventoryCacheReset();
                state.SwitchCacheMaintenanceScope(2);
                state.ConfirmInventoryCacheReset();
                state.TickCacheMaintenance(2);
                Check(!state.InventoryCacheResetConfirmation && !state.InventoryCacheResetBusy && File.Exists(store.FilePath));
                state.SwitchCacheMaintenanceScope(0);
                state.RequestInventoryCacheReset();
                state.ConfirmInventoryCacheReset();
                state.TickCacheMaintenance(0);
                Check(!state.CanResetInventoryCache && !state.InventoryCacheResetBusy && File.Exists(store.FilePath));
            }
            finally
            {
                state.DisposeCacheMaintenance();
            }
        }));
        test("Confirmed reset forgets pending memory invalidates late search results preserves personal data and requests one rebuild", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            parts.OpenInventory(1).Save(Sample());
            parts.OpenInventory(2).Save(Sample(9));
            parts.OpenRetainerRoster(1).Save(new(DateTimeOffset.UtcNow, [new(55, "测试")]));
            var state = new Workspace();
            state.ConfigureCacheMaintenance(root);
            var tag = new TagDefinition(Guid.NewGuid(), "保留");
            state.Personal.TagDefinitions.Add(tag);
            var oldIndex = new ItemBrowser([new(10, "原木", "", false)], state.Game.Snapshot, [], state.Personal, state.Storage);
            state.SearchOwnedItems("10");
            var old = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            state.InjectOwned(old.Task);
            try
            {
                state.CharacterInventory.Observe(Sample(18), DataQuality.Fresh, DateTimeOffset.UtcNow); // 未落盘脏值。
                state.RequestInventoryCacheReset();
                state.ConfirmInventoryCacheReset();
                state.TickCacheMaintenance(1);
                Check(state.CharacterInventory.Sample is null && state.RetainerInventory.Owners.Count == 0 && state.Storage.Count == 0
                    && state.Game.Snapshot.Quality == DataQuality.Unavailable && state.OwnedResults.Rows.Count == 0 && state.CacheDerivedStateCleared);
                old.SetResult((oldIndex, oldIndex.Query(new("10", ItemBrowseScope.Inventory))));
                Until(() =>
{
    state.TickCacheMaintenance(1);
    return !state.InventoryCacheResetBusy;
});
                state.Tick();
                state.PumpOwned();
                Check(state.OwnedResults.Rows.Count == 0 && state.InventoryCacheResetStatusKey == "maintenance.complete"
                    && state.CacheRefreshRequests == 1 && state.Personal.TagDefinitions.Single() == tag);
                Check(parts.OpenInventory(1).Load() is null && parts.OpenRetainerRoster(1).Load() is null
                    && parts.OpenInventory(2).Load()!.HistoricalCounts().GetCount(new(10)).Quantity == 9);
                state.TickCacheMaintenance(1);
                Check(state.CacheRefreshRequests == 1);
            }
            finally
            {
                state.DisposeCacheMaintenance();
            }
        }));
        test("Confirmed reset clears retainer inventory market and equipment from memory and all six character cache files", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var roster = parts.OpenRetainerRoster(1);
            roster.Save(new(at, [new(55, "雇员", new(16, 50))]));
            parts.OpenRetainers(1).Save([RetainerSample(at)]);
            parts.OpenRetainerMarket(1).Save([MarketSample(at)]);
            parts.OpenRetainerEquipment(1).Save([EquipmentSample(at)]);

            var state = new Workspace();
            state.ConfigureCacheMaintenance(root, includeRetainerDetails: true);
            try
            {
                Check(state.RetainerInventory.CachedOwners == 1 && state.RetainerInventory.MarketCachedOwners == 1
                    && state.RetainerInventory.EquipmentCachedOwners == 1);
                state.RequestInventoryCacheReset();
                state.ConfirmInventoryCacheReset();
                Check(state.TickCacheMaintenance(1));
                Check(state.RetainerInventory.CachedOwners == 0 && state.RetainerInventory.Owners.Count == 0
                    && state.RetainerInventory.MarketCachedOwners == 0 && state.RetainerInventory.EquipmentCachedOwners == 0
                    && state.RetainerInventory.Containers.Count == 0);

                Until(() =>
                {
                    state.TickCacheMaintenance(1);
                    return !state.InventoryCacheResetBusy;
                });

                var expectedFiles = new[]
                {
                    "inventory.json",
                    "retainer-inventory.json",
                    "retainer-roster.json",
                    "saddlebag-inventory.json",
                    "retainer-market.json",
                    "retainer-equipment.json"
                };
                var directory = Path.GetDirectoryName(parts.OpenInventory(1).FilePath)!;
                Check(expectedFiles.All(name => !File.Exists(Path.Combine(directory, name))
                    && !File.Exists(Path.Combine(directory, name + ".bak"))));
                Check(state.InventoryCacheResetStatusKey == "maintenance.complete"
                    && state.RetainerInventory.CachedOwners == 0
                    && state.RetainerInventory.MarketCachedOwners == 0
                    && state.RetainerInventory.EquipmentCachedOwners == 0);
                Check(state.RetainerInventory.CacheWritable && state.RetainerInventory.MarketCacheWritable
                    && state.RetainerInventory.EquipmentCacheWritable);
            }
            finally
            {
                state.DisposeCacheMaintenance();
            }
        }));
        test("Cache reset runs off the caller thread and completion cannot reload or refresh a different character", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var path = parts.OpenInventory(1).FilePath;
            parts.OpenInventory(1).Save(Sample());
            parts.OpenInventory(2).Save(Sample(9));
            var state = new Workspace();
            state.ConfigureCacheMaintenance(root);
            try
            {
                using (var held = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    state.RequestInventoryCacheReset();
                    state.ConfirmInventoryCacheReset();
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    Check(state.TickCacheMaintenance(1));
                    Check(clock.Elapsed < TimeSpan.FromMilliseconds(500));
                    state.SwitchCacheMaintenanceScope(2);
                    Check(!state.TickCacheMaintenance(2));
                }
                Until(() =>
{
    state.TickCacheMaintenance(2);
    return !state.InventoryCacheResetBusy;
});
                Check(state.CacheRefreshRequests == 0 && state.CharacterInventory.Sample!.HistoricalCounts().GetCount(new(10)).Quantity == 9
                    && state.InventoryCacheResetStatusKey is null && parts.OpenInventory(1).Load() is null);
            }
            finally
            {
                state.DisposeCacheMaintenance();
            }
        }));
        test("Failed reset exposes a retry and successful retry keeps writable sources ready for fresh data", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var path = parts.OpenInventory(1).FilePath;
            parts.OpenInventory(1).Save(Sample());
            var state = new Workspace();
            state.ConfigureCacheMaintenance(root);
            try
            {
                using (var held = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    state.RequestInventoryCacheReset();
                    state.ConfirmInventoryCacheReset();
                    state.TickCacheMaintenance(1);
                    Until(() =>
{
    state.TickCacheMaintenance(1);
    return !state.InventoryCacheResetBusy;
});
                    Check(state.InventoryCacheResetStatusKey == "maintenance.failed" && File.Exists(path) && state.CanResetInventoryCache);
                    Check(state.Trace.Events.Contains("inventory.cache.reset")
                        && state.Trace.Details.Any(x => x.Contains("reset=5;failed=1", StringComparison.Ordinal)));
                }
                state.RequestInventoryCacheReset();
                state.ConfirmInventoryCacheReset();
                state.TickCacheMaintenance(1);
                Until(() =>
{
    state.TickCacheMaintenance(1);
    return !state.InventoryCacheResetBusy;
});
                Check(state.InventoryCacheResetStatusKey == "maintenance.complete" && state.CharacterInventory.CacheWritable
                    && state.RetainerInventory.CacheWritable && state.SaddlebagInventory.CacheWritable);
            }
            finally
            {
                state.DisposeCacheMaintenance();
            }
        }));
        test("Discarded in-flight cache writer cannot resurrect cleared files or mark a new generation failed", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var old = parts.OpenInventory(1);
            var path = old.FilePath;
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var writer = new InventoryCacheWriter<CharacterInventorySample>(new(), "test.reset");
            try
            {
                writer.Put(path, Sample(), sample =>
{
    entered.Set();
    Check(release.Wait(TimeSpan.FromSeconds(5)));
    old.Save(sample);
});
                Check(entered.Wait(TimeSpan.FromSeconds(5)));
                writer.Discard(path);
                parts.ClearInventoryCaches(1);
                var fresh = parts.OpenInventory(1);
                writer.Put(path, Sample(21), fresh.Save);
                release.Set();
                Until(() => writer.Find(path) is null);
                Check(!writer.HasFailed(path) && parts.OpenInventory(1).Load()!.HistoricalCounts().GetCount(new(10)).Quantity == 21);
            }
            finally
            {
                release.Set();
            }
        }));
    }
    private static void WithDirectory(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-maintenance-" + Guid.NewGuid().ToString("N"));
        try
        {
            run(root);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
}
