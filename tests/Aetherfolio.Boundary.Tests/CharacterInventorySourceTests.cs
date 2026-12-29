using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

static class CharacterInventorySourceTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Character source assertion failed.");
    }
    private static void Until(Func<bool> condition) => Check(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5)));
    private static CharacterInventorySample Sample(DateTimeOffset at, long quantity)
        => new(at, Enumerable.Range(0, 5).Select(page => new StorageContainer("current", 0, page == 4 ? 2001u : (uint)page,
            page == 4 ? 18 : 35, DataQuality.Fresh, true, SlotPositionKind.Storage,
            Enumerable.Range(0, page == 4 ? 18 : 35).Select(slot => page == 0 && slot == 0 && quantity > 0
                ? new StorageSlot(slot, new ItemKey(10, true), quantity) : new StorageSlot(slot, null, 0)))));
    public static void Register(Action<string, Action> test)
    {
        test("Corrupt character history is rebuilt only after a fresh complete sample and survives reload", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var store = parts.OpenInventory(1);
            var path = store.FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{\"schema\":1}");
            File.WriteAllText(path + ".bak", "{");
            var trace = new DiagnosticTrace();
            using (var source = new CharacterInventorySource(trace, parts))
            {
                source.SwitchScope(1);
                Check(source.CacheWritable && source.Sample is null);
                source.Observe(Sample(at, 8), DataQuality.Stale, at);
                source.Tick(at.AddSeconds(3));
                Check(File.ReadAllText(path) == "{\"schema\":1}" && source.Sample is null);
                source.Observe(Sample(at.AddSeconds(4), 9), DataQuality.Fresh, at.AddSeconds(4));
                source.Tick(at.AddSeconds(7));
                Until(() => trace.Events.Contains("inventory.cache.saved"));
            }
            using var reload = new CharacterInventorySource(new(), parts);
            reload.SwitchScope(1);
            Check(reload.CacheWritable && reload.Sample!.CapturedAt == at.AddSeconds(4)
                && reload.Sample.HistoricalCounts().GetCount(new(10, true)).Quantity == 9);
        }));
        test("Character cache refuses foreign scope even with a valid local backup and live observations", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var store = parts.OpenInventory(1);
            store.Save(Sample(at, 4));
            var original = File.ReadAllText(store.FilePath);
            var foreign = System.Text.Json.Nodes.JsonNode.Parse(original)!;
            foreign["scope"] = "foreign-character";
            var bytes = foreign.ToJsonString();
            File.WriteAllText(store.FilePath, bytes);
            File.WriteAllText(store.FilePath + ".bak", original);
            using (var source = new CharacterInventorySource(new(), parts))
            {
                source.SwitchScope(1);
                Check(!source.CacheWritable && source.Sample is null);
                source.Observe(Sample(at.AddSeconds(1), 9), DataQuality.Fresh, at.AddSeconds(1));
                source.Tick(at.AddSeconds(5));
                Check(source.Sample is not null && !source.CacheWritable);
            }
            Check(File.ReadAllText(store.FilePath) == bytes && File.ReadAllText(store.FilePath + ".bak") == original);
        }));
        test("Character history debounces disk writes reloads and remains searchable while refresh is deferred", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var time = DateTimeOffset.UtcNow;
            using (var source = new CharacterInventorySource(new(), parts))
            {
                source.SwitchScope(1);
                Check(source.Sample is null && source.CacheWritable);
                source.Observe(Sample(time, 6), DataQuality.Fresh, time);
                var path = parts.OpenInventory(1).FilePath;
                Check(!File.Exists(path));
                source.Tick(time.AddSeconds(1));
                Check(!File.Exists(path));
                source.Tick(time.AddSeconds(2));
                Until(() => File.Exists(path));
            }
            using var reload = new CharacterInventorySource(new(), parts);
            reload.SwitchScope(1);
            var loaded = reload.Sample!;
            Check(loaded.CapturedAt == time && loaded.HistoricalCounts().Quality == DataQuality.Stale);
            var state = new Workspace { Storage = loaded.Present() };
            state.Game.Snapshot = loaded.HistoricalCounts();
            state.Game.ReadCatalog = () => [new(10, "原木", "木材", true)];
            state.LoadItemCatalog();
            state.SearchOwnedItems("10");
            state.PumpOwned();
            Check(state.OwnedResults.Rows.Single().Key == new ItemKey(10, true)
                && state.OwnedResults.Rows.Single().Holdings.Current.Quantity == 6);
        }));
        test("Unavailable and stale reads cannot erase valid history while a complete empty sample can", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            using var source = new CharacterInventorySource(new(), parts);
            source.SwitchScope(1);
            source.Observe(Sample(at, 6), DataQuality.Fresh, at);
            source.Tick(at.AddSeconds(2));
            var store = parts.OpenInventory(1);
            Until(() => File.Exists(store.FilePath));
            source.Observe(Sample(at.AddSeconds(3), 0), DataQuality.Unavailable, at.AddSeconds(3));
            source.Observe(null, DataQuality.Unavailable, at.AddSeconds(4));
            source.Observe(Sample(at.AddSeconds(5), 0), DataQuality.Stale, at.AddSeconds(5));
            Check(source.Sample!.HistoricalCounts().GetCount(new(10, true)).Quantity == 6);
            source.Observe(Sample(at.AddSeconds(6), 0), DataQuality.Fresh, at.AddSeconds(6));
            source.Tick(at.AddSeconds(8));
            Until(() =>
            {
                try
                {
                    if (store.Load()!.Containers.All(x => !x.Locations.Any()))
                        return true;
                }
                catch (IOException) { }
                Thread.Sleep(10);
                return false;
            });
        }));
        test("Character scope changes flush only the old partition and never leak history across characters", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            using var source = new CharacterInventorySource(new(), parts);
            source.SwitchScope(1);
            source.Observe(Sample(at, 6), DataQuality.Fresh, at);
            source.SwitchScope(2);
            Check(source.Sample is null);
            source.Observe(Sample(at, 9), DataQuality.Fresh, at);
            source.SwitchScope(1);
            Check(source.Sample!.HistoricalCounts().GetCount(new(10, true)).Quantity == 6);
            source.SwitchScope(0);
            Check(source.Sample is null && !source.CacheWritable);
            Until(() => File.Exists(parts.OpenInventory(1).FilePath) && File.Exists(parts.OpenInventory(2).FilePath));
            Check(parts.OpenInventory(2).Load()!.HistoricalCounts().GetCount(new(10, true)).Quantity == 9);
        }));
        test("Future character cache is protected without blocking live sampling or other character saves", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenInventory(1);
            var at = DateTimeOffset.UtcNow;
            Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
            const string future = "{\"schema\":2}";
            File.WriteAllText(store.FilePath, future);
            using var source = new CharacterInventorySource(new(), parts);
            source.SwitchScope(1);
            Check(!source.CacheWritable && source.Sample is null);
            source.Observe(Sample(at, 6), DataQuality.Fresh, at);
            source.Tick(at.AddSeconds(20));
            Check(source.Sample is not null && File.ReadAllText(store.FilePath) == future);
            source.SwitchScope(2);
            source.Observe(Sample(at, 9), DataQuality.Fresh, at);
            source.Tick(at.AddSeconds(2));
            Until(() => File.Exists(parts.OpenInventory(2).FilePath));
            Check(source.CacheWritable);
        }));
        test("Cache writer serializes late old writes and keeps the latest pending value per partition", () =>
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var writer = new InventoryCacheWriter<string>(new(), "test.cache");
            var saved = new System.Collections.Concurrent.ConcurrentQueue<string>();
            try
            {
                writer.Put("one", "old", value =>
{
    entered.Set();
    Check(release.Wait(TimeSpan.FromSeconds(5)));
    saved.Enqueue(value);
});
                Check(entered.Wait(TimeSpan.FromSeconds(5)));
                writer.Put("one", "middle", saved.Enqueue);
                writer.Put("one", "latest", saved.Enqueue);
                writer.Put("two", "other", saved.Enqueue);
                Check(writer.Find("one") == "latest");
                release.Set();
                Until(() => writer.Find("one") is null && writer.Find("two") is null);
                Check(saved.SequenceEqual(["old", "latest", "other"]));
            }
            finally
            {
                release.Set();
            }
        });
        test("Cache writer isolates failure retries the latest snapshot and keeps other partitions writable", () =>
        {
            using var writer = new InventoryCacheWriter<string>(new(), "test.cache");
            writer.Put("one", "failed", _ => throw new IOException());
            Until(() => writer.HasFailed("one"));
            string? restored = null, other = null;
            writer.Put("one", "newest", x => restored = x);
            writer.Put("two", "independent", x => other = x);
            writer.Tick(DateTimeOffset.UtcNow.AddSeconds(11));
            Until(() => writer.Find("one") is null && writer.Find("two") is null);
            Check(restored == "newest" && other == "independent" && !writer.HasFailed("one"));
        });
    }
    private static void WithDirectory(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-character-source-" + Guid.NewGuid().ToString("N"));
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
