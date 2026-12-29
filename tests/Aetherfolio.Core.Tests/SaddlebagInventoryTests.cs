using Aetherfolio.Core;

static class SaddlebagInventoryTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Saddlebag assertion failed.");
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
        throw new Exception("Expected rejection.");
    }
    private static SaddlebagSnapshot Sample(SaddlebagGroup group, DateTimeOffset at, long quantity = 6, bool ordered = true)
        => new(group, at, Enumerable.Range(0, 2).Select(page => new StorageContainer("saddlebag", 0,
            SaddlebagSnapshot.FirstContainer(group) + (uint)page, 35, DataQuality.Stale, true, SlotPositionKind.Storage,
            Enumerable.Range(0, 35).Select(slot => page == 1 && slot == 34 ? new StorageSlot(slot, new ItemKey(10, true), quantity)
                : page == 0 && slot == 0 ? new StorageSlot(slot, new ItemKey(10), 2)
                : page == 0 && slot == 1 ? new StorageSlot(slot, new ItemKey(10), 100, true) : new StorageSlot(slot, null, 0)))),
            ordered ? Enumerable.Range(0, 70).Reverse().Select(i => new InventorySlotAddress(i / 35, i % 35)) : null);
    public static void Register(Action<string, Action> test)
    {
        test("Saddlebags keep two independent seventy-slot permutations and all four container identities", () =>
        {
            var at = DateTimeOffset.UtcNow;
            var normal = Sample(SaddlebagGroup.Normal, at);
            var premium = Sample(SaddlebagGroup.Premium, at, 9);
            var display = normal.Present().Concat(premium.Present()).ToArray();
            Check(display.Select(x => x.Container).SequenceEqual([4000u, 4001u, 4100u, 4101u]));
            Check(display.All(x => x.Capacity == 35 && x.Slots.Count == 35 && x.PositionKind == SlotPositionKind.Display && x.Quality == DataQuality.Stale));
            Check(display[0].Slots[0].Item == new ItemKey(10, true) && display[0].Slots[0].Quantity == 6
                && display[2].Slots[0].Quantity == 9 && display[1].Slots[34].Quantity == 2);
            Check(Sample(SaddlebagGroup.Normal, at, ordered: false).Present().All(x => x.PositionKind == SlotPositionKind.Storage));
            Reject<InvalidDataException>(() => new SaddlebagSnapshot(SaddlebagGroup.Normal, at, premium.Containers));
            Reject<InvalidDataException>(() => new SaddlebagSnapshot(SaddlebagGroup.Normal, at, normal.Containers, normal.Order!.Take(69)));
            Reject<InvalidDataException>(() => new SaddlebagSnapshot(SaddlebagGroup.Normal, at, normal.Containers, Enumerable.Repeat(new InventorySlotAddress(0, 0), 70)));
            Reject<ArgumentOutOfRangeException>(() => Sample((SaddlebagGroup)5, at));
        });
        test("Saddlebag cache merges by group and sampling time without erasing unavailable extra pages", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenSaddlebags(1);
            var at = DateTimeOffset.UtcNow;
            store.Save([Sample(SaddlebagGroup.Normal, at), Sample(SaddlebagGroup.Premium, at, 9)]);
            store.Save([Sample(SaddlebagGroup.Normal, at.AddSeconds(4), 12)]);
            store.Save([Sample(SaddlebagGroup.Normal, at.AddSeconds(2), 3)]);
            var loaded = store.Load();
            Check(loaded.Count == 2);
            Check(loaded.Single(x => x.Group == SaddlebagGroup.Normal).CapturedAt == at.AddSeconds(4));
            Check(loaded.Single(x => x.Group == SaddlebagGroup.Premium).CapturedAt == at
                && loaded.Single(x => x.Group == SaddlebagGroup.Premium).Present()[0].Slots[0].Quantity == 9);
            Check(parts.OpenSaddlebags(2).Load().Count == 0 && parts.OpenRetainers(1).Load().Count == 0 && parts.OpenInventory(1).Load() is null);
            Reject<InvalidDataException>(() => store.Save([loaded[0], loaded[0]]));
            var personal = new PersonalData();
            SavedItemFilterRegistry.Create(personal, "额外鞍囊", new ItemBrowseFilter(Source: InventorySourceFilter.Saddlebags, Container: 4100, UseRegex: true));
            parts.OpenCurrent(1).Save(personal);
            Check(parts.OpenCurrent(1).Load().Data.SavedFilters.Single().Filter.ToQuery() is { Source: InventorySourceFilter.Saddlebags, Container: 4100, UseRegex: true });
        }));
        test("Saddlebag future schema main and backup cannot be overwritten", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenSaddlebags(1);
            Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
            foreach (var suffix in new[] { "", ".bak" })
            {
                var path = store.FilePath + suffix;
                File.WriteAllText(path, "{\"Schema\":9}");
                Reject<UnsupportedSchemaVersionException>(() => store.Load());
                Reject<UnsupportedSchemaVersionException>(() => store.Save([Sample(SaddlebagGroup.Normal, DateTimeOffset.UtcNow)]));
                Check(File.ReadAllText(path) == "{\"Schema\":9}");
                File.Delete(path);
            }
        }));
        test("Saddlebag counts isolate HQ collectables current inventory retainers and filtered location scope", () =>
        {
            var at = DateTimeOffset.UtcNow;
            var storage = Sample(SaddlebagGroup.Normal, at).Present().Concat(Sample(SaddlebagGroup.Premium, at, 9).Present()).Append(
                new StorageContainer("retainer", 1, 10000, 35, DataQuality.Stale, false, SlotPositionKind.Display, [new(0, new ItemKey(10, true), 7)])).ToArray();
            var snapshot = new InventorySnapshot("current", "", DataQuality.Fresh, new Dictionary<ItemKey, long> { [new(10, true)] = 3 }, true);
            var holdings = ItemHoldings.Read(new(10, true), snapshot, storage);
            Check(holdings.Current.Quantity == 3 && holdings.RetainersKnownQuantity == 7 && holdings.SaddlebagKnownQuantity == 15
                && holdings.NormalSaddlebagKnownQuantity == 6 && holdings.PremiumSaddlebagKnownQuantity == 9);
            Check(ItemHoldings.Read(new(10), snapshot, storage).SaddlebagKnownQuantity == 4);
            Check(ItemHoldings.Read(new(20), snapshot, storage).SaddlebagKnownQuantity is null);
            Check(ItemHoldings.Read(new(10, true), snapshot, Sample(SaddlebagGroup.Normal, at).Present()).PremiumSaddlebagKnownQuantity is null);
            var index = new ItemBrowser([new(10, "测试", "材料", true)], snapshot, [], new(), storage);
            var query = new ItemBrowseQuery(Text: "10", Source: InventorySourceFilter.Saddlebags, Quality: ItemQualityFilter.Hq, Container: 4100);
            var row = index.Query(query).Rows.Single();
            Check(row.Count.Quantity == 9 && row.Locations.Single().Container == 4100 && row.Holdings.SaddlebagKnownQuantity == 15
                && row.Holdings.RetainersKnownQuantity == 7 && row.ExcessQuantity is null);
            Check(index.Query(query with
            {
                Source = InventorySourceFilter.Retainers,
                Container = null
            }).Rows.Single().Count.Quantity == 7);
            Check(index.Query(query with
            {
                Source = InventorySourceFilter.All,
                Container = null
            }).Rows.Single().Count.Quantity == 22);
        });
        test("Saddlebag stable sampling requires repeated same group and resets after change", () =>
        {
            var gate = new SaddlebagCaptureGate();
            var at = DateTimeOffset.UtcNow;
            Check(!gate.Accept(Sample(SaddlebagGroup.Normal, at)));
            Check(!gate.Accept(Sample(SaddlebagGroup.Normal, at.AddSeconds(1))));
            Check(gate.Accept(Sample(SaddlebagGroup.Normal, at.AddSeconds(2))));
            Check(!gate.Accept(Sample(SaddlebagGroup.Premium, at.AddSeconds(4))));
            Check(!gate.Accept(Sample(SaddlebagGroup.Premium, at.AddSeconds(6), 7)));
            Check(gate.Accept(Sample(SaddlebagGroup.Premium, at.AddSeconds(8), 7)));
            gate.Reset();
            Check(!gate.Accept(Sample(SaddlebagGroup.Premium, at.AddSeconds(10), 7)));
        });
    }
    private static void WithDirectory(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-saddlebag-core-" + Guid.NewGuid().ToString("N"));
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
