using Aetherfolio.Core;

static class CharacterInventoryCacheTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Character inventory assertion failed.");
    }
    private static void Reject<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception("Expected cache rejection.");
    }
    internal static CharacterInventorySample Sample(long quantity = 6, DateTimeOffset? at = null, bool ordered = true)
    {
        var raw = Enumerable.Range(0, 5).Select(page => new StorageContainer("current", 0, page == 4 ? 2001u : (uint)page,
            page == 4 ? 18 : 35, DataQuality.Fresh, true, SlotPositionKind.Storage,
            Enumerable.Range(0, page == 4 ? 18 : 35).Select(slot => (page, slot) switch
            {
                (3, 34) when quantity > 0 => new StorageSlot(slot, new ItemKey(10, true), quantity),
                (0, 0) => new StorageSlot(slot, new ItemKey(10), 4),
                (4, 0) => new StorageSlot(slot, new ItemKey(2), 9),
                (0, 1) => new StorageSlot(slot, new ItemKey(20), 1, true),
                _ => new StorageSlot(slot, null, 0)
            })));
        return new(at ?? DateTimeOffset.UtcNow, raw, ordered
            ? Enumerable.Range(0, 140).Reverse().Select(i => new InventorySlotAddress(i / 35, i % 35)) : null);
    }
    public static void Register(Action<string, Action> test)
    {
        test("Character cache restores HQ raw slots display order crystals and true timestamp as stale", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var original = Sample(at: DateTimeOffset.UnixEpoch.AddDays(100));
            var store = parts.OpenInventory(1);
            store.Save(original);
            var restored = parts.OpenInventory(1).Load()!;
            Check(restored.SameContents(original) && restored.CapturedAt == original.CapturedAt);
            var display = restored.Present();
            Check(display.All(x => x.Quality == DataQuality.Stale) && display.Sum(x => x.Slots.Count) == 158);
            Check(display[0].Slots[0].Item == new ItemKey(10, true) && restored.Containers[3].Slots[34].Quantity == 6);
            var counts = restored.HistoricalCounts();
            Check(counts.CapturedAt == original.CapturedAt && counts.GetCount(new(10, true)).Quantity == 6
                && counts.GetCount(new(10)).Quantity == 4 && counts.GetCount(new(2)).Quantity == 9);
            Check(counts.GetCount(new(20)).Quantity is null && counts.Quality == DataQuality.Stale);
        }));
        test("Character cache without order retains raw quantities and never invents display order", () =>
        {
            var restored = Sample(ordered: false);
            Check(restored.Present().Take(4).All(x => x.PositionKind == SlotPositionKind.Storage));
            Check(restored.Present()[3].Locations.Single().Slot == 34);
        });
        test("Historical character inventory remains searchable and cannot reduce material requirements", () =>
        {
            var restored = Sample();
            var browser = new ItemBrowser([new(10, "原木", "木材", true), new(20, "收藏品", "其他", false)],
                restored.HistoricalCounts(), restored.Containers.SelectMany(x => x.Locations).GroupBy(x => x.Item)
                    .Select(x => new InventoryPresence(x.Key, x.Count())), new(), restored.Present());
            var page = browser.Query(new(Text: "原木", Scope: ItemBrowseScope.Inventory));
            Check(page.Rows.Count == 2 && page.Rows.All(x => x.Holdings.Current.Quality == DataQuality.Stale));
            var planner = new MaterialPlanner([new(1, new(100), 1, [new(new(10), 2)])]);
            var requirement = planner.Expand([new(new(100), 1)], restored.HistoricalCounts()).Requirements.Single(x => x.Item == new ItemKey(10));
            Check(requirement.MissingQuantity is null);
        });
        test("Character cache validates complete scope layout and full permutation", () =>
        {
            var sample = Sample();
            Reject<InvalidDataException>(() => new CharacterInventorySample(default, sample.Containers));
            Reject<InvalidDataException>(() => new CharacterInventorySample(sample.CapturedAt, sample.Containers.Take(4)));
            Reject<InvalidDataException>(() => new CharacterInventorySample(sample.CapturedAt, sample.Containers,
                Enumerable.Repeat(new InventorySlotAddress(0, 0), 140)));
            var bad = sample.Containers.Select(x => new StorageContainer("retainer", 0, x.Container, x.Capacity,
                DataQuality.Stale, true, SlotPositionKind.Storage, x.Slots));
            Reject<InvalidDataException>(() => new CharacterInventorySample(sample.CapturedAt, bad));
        });
        test("Character cache HMAC partitions reject copied files and never use unassigned data", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var one = parts.OpenInventory(1);
            var two = parts.OpenInventory(2);
            one.Save(Sample());
            Check(two.Load() is null);
            Directory.CreateDirectory(Path.GetDirectoryName(two.FilePath)!);
            File.Copy(one.FilePath, two.FilePath);
            Reject<InventoryCacheScopeMismatchException>(() => two.Load());
            Reject<InvalidOperationException>(() => parts.OpenInventory(0));
            Check(parts.OpenInventory(3).Load() is null);
        }));
        test("Character cache atomic backup recovery preserves last valid backup on later writes", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenInventory(1);
            store.Save(Sample(6));
            store.Save(Sample(9));
            File.WriteAllText(store.FilePath, "{");
            Check(store.Load()!.Containers[3].Slots[34].Quantity == 6);
            store.Save(Sample(12));
            File.WriteAllText(store.FilePath, "{");
            Check(store.Load()!.Containers[3].Slots[34].Quantity == 6);
            File.Delete(store.FilePath);
            Check(store.Load() is not null);
            store.Save(Sample(15));
            File.WriteAllText(store.FilePath, "{");
            Check(store.Load()!.Containers[3].Slots[34].Quantity == 6);
        }));
        test("Character cache future schema primary backup and duplicate case fields are protected", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenInventory(1);
            store.Save(Sample());
            var original = File.ReadAllText(store.FilePath);
            foreach (var future in new[] { "{\"schema\":2}", "{\"Schema\":2}", "{\"schema\":1,\"Schema\":2}", "{\"schema\":2147483648}", "{\"schema\":1e99}" })
            {
                File.WriteAllText(store.FilePath, future);
                Reject<UnsupportedSchemaVersionException>(() => store.Load());
                Reject<UnsupportedSchemaVersionException>(() => store.Save(Sample()));
                Check(File.ReadAllText(store.FilePath) == future);
            }
            File.WriteAllText(store.FilePath, original);
            File.WriteAllText(store.FilePath + ".bak", "{\"schema\":2}");
            Reject<UnsupportedSchemaVersionException>(() => store.Load());
            Reject<UnsupportedSchemaVersionException>(() => store.Save(Sample()));
            Check(File.ReadAllText(store.FilePath) == original);
            File.Delete(store.FilePath + ".bak");
            File.WriteAllText(store.FilePath, original.Replace("\"schema\":1", "\"schema\":1,\"Schema\":1"));
            Reject<InvalidDataException>(() => store.Load());
            File.WriteAllText(store.FilePath, "{}");
            Reject<InvalidDataException>(() => store.Load());
        }));
        test("Failed character cache replacement leaves valid primary and cleans temporary files", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenInventory(1);
            store.Save(Sample(6));
            Directory.CreateDirectory(store.FilePath + ".bak");
            try
            {
                store.Save(Sample(9));
                throw new Exception("Expected disk failure.");
            }
            catch (IOException) { }
            Check(store.Load()!.Containers[3].Slots[34].Quantity == 6);
            Check(Directory.GetFiles(Path.GetDirectoryName(store.FilePath)!, "*.tmp").Length == 0);
        }));
        test("Reload initialization reads exactly once during production without lifting suppression", () =>
        {
            var gate = new InventoryRefreshGate();
            var now = DateTimeOffset.UnixEpoch;
            gate.Reset(initialize: true);
            gate.SetActivity(now, true);
            // 区域稳定等待期间未调用Take，初始化请求不会丢失。
            Check(gate.InitialReadPending && gate.Deferred);
            Check(gate.Take(now.AddSeconds(2)) && !gate.InitialReadPending && gate.Deferred);
            gate.Signal(now.AddSeconds(3));
            Check(gate.Take(now.AddHours(1)) && !gate.Pending && gate.Deferred);
            gate.SetActivity(now.AddHours(1), false);
            Check(!gate.Take(now.AddHours(1).AddSeconds(1)) && gate.Take(now.AddHours(1).AddSeconds(2)));
        });
        test("Older plugin instance cannot overwrite a newer persisted character sample", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var previousInstance = parts.OpenInventory(1);
            var newInstance = parts.OpenInventory(1);
            newInstance.Save(Sample(9, at.AddSeconds(5)));
            previousInstance.Save(Sample(6, at));
            Check(newInstance.Load()!.CapturedAt == at.AddSeconds(5) && newInstance.Load()!.Containers[3].Slots[34].Quantity == 9);
        }));
        test("Overlapping cache writer file lease fails locally and preserves the previous sample", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenInventory(1);
            store.Save(Sample(6));
            using (var lease = new FileStream(store.FilePath + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Reject<IOException>(() => store.Save(Sample(9)));
            Check(store.Load()!.Containers[3].Slots[34].Quantity == 6);
        }));
    }
    private static void WithDirectory(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-inventory-cache-" + Guid.NewGuid().ToString("N"));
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
