using Aetherfolio.Core;

static class ItemHoldingsTests
{
    private static InventorySnapshot Snapshot(bool complete = true) => new("current", "", DataQuality.Fresh,
        new Dictionary<ItemKey, long> { [new(10)] = 6, [new(10, true)] = 2 }, complete);
    private static StorageContainer Bag(int owner, uint container, params StorageSlot[] slots)
        => new("retainer", owner, container, 35, DataQuality.Stale, false, SlotPositionKind.Display, slots);
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item holdings assertion failed.");
    }
    private static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Holdings aggregate matching slots across bags and retainers without duplicating current inventory", () =>
        {
            StorageContainer[] bags = [
                new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display, [new(0, new ItemKey(10), 6)]),
                Bag(1, 10000, new StorageSlot(0, new ItemKey(10), 3), new(1, new ItemKey(10), 4)),
                Bag(1, 10001, new StorageSlot(0, new ItemKey(10), 5)),
                Bag(2, 10000, new StorageSlot(0, new ItemKey(10), 8))];
            var holdings = ItemHoldings.Read(new(10), Snapshot(), bags);
            Check(holdings.Current.Quantity == 6 && holdings.RetainersKnownQuantity == 20);
            Check(holdings.Retainers.SequenceEqual([new CachedOwnerHolding(1, 12), new(2, 8)]));
        });
        test("Holdings isolate quality and exclude collectables unknown containers and unrelated owners", () =>
        {
            StorageContainer[] bags = [Bag(1, 10000,
                new(0, new ItemKey(10), 3), new(1, new ItemKey(10, true), 9), new(2, new ItemKey(10), 100, true)),
                Bag(0, 10000, new StorageSlot(0, new ItemKey(10), 200)),
                new("other", 2, 10000, 35, DataQuality.Stale, false, SlotPositionKind.Display, [new(0, new ItemKey(10), 300)]),
                new("retainer", 3, 10000, 35, DataQuality.Unavailable, false, SlotPositionKind.Display, [new(0, new ItemKey(10), 400)]),
                new("retainer", 4, 10000, 35, DataQuality.Unknown, false, SlotPositionKind.Display, [new(0, new ItemKey(10), 500)])];
            var nq = ItemHoldings.Read(new(10), Snapshot(), bags);
            var hq = ItemHoldings.Read(new(10, true), Snapshot(), bags);
            Check(nq.Current.Quantity == 6 && nq.RetainersKnownQuantity == 3 && nq.Retainers.Count == 1);
            Check(hq.Current.Quantity == 2 && hq.RetainersKnownQuantity == 9);
        });
        test("Missing retainer rows remain unknown even when cached bags are complete or empty", () =>
        {
            foreach (var storage in new StorageContainer[][] { [], [Bag(1, 10000)],
                [new("retainer", 1, 10000, 35, DataQuality.Stale, true, SlotPositionKind.Display, [])],
                [Bag(1, 10000, new StorageSlot(0, new ItemKey(10, true), 5))] })
            {
                var holdings = ItemHoldings.Read(new(10), Snapshot(), storage);
                Check(holdings.RetainersKnownQuantity is null && holdings.Retainers.Count == 0);
            }
            Check(ItemHoldings.Read(new(20), Snapshot(false), []).Current.Quantity is null);
            Check(ItemHoldings.Read(new(20), Snapshot(), []).Current.Quantity == 0);
        });
        test("Holdings reject duplicate containers and overflowing cached quantities", () =>
        {
            var duplicate = Bag(1, 10000, new StorageSlot(0, new ItemKey(10), 1));
            Throws<InvalidDataException>(() => ItemHoldings.Read(new(10), Snapshot(), [duplicate, duplicate]));
            Throws<OverflowException>(() => ItemHoldings.Read(new(10), Snapshot(), [
                Bag(1, 10000, new StorageSlot(0, new ItemKey(10), long.MaxValue), new(1, new ItemKey(10), 1))]));
            Throws<OverflowException>(() => ItemHoldings.Read(new(10), Snapshot(), [
                Bag(1, 10000, new StorageSlot(0, new ItemKey(10), long.MaxValue)), Bag(2, 10000, new StorageSlot(0, new ItemKey(10), 1))]));
        });
        test("Catalog displays retainer-only holdings while current-source location stays empty", () =>
        {
            var browser = new ItemBrowser([new(20, "树脂", "材料", false)], Snapshot(), [], new(),
                [Bag(1, 10000, new StorageSlot(0, new ItemKey(20), 7))]);
            var row = browser.Query(new(Text: "20", Scope: ItemBrowseScope.Catalog)).Rows.Single();
            Check(row.Count.Quantity == 0 && row.Locations.Count == 0);
            Check(row.Holdings.Current.Quantity == 0 && row.Holdings.RetainersKnownQuantity == 7);
            var owned = browser.Query(new(Text: "20", Source: InventorySourceFilter.Retainers)).Rows.Single();
            Check(owned.Count.Quantity == 7 && owned.Locations.Single().Owner == 1);
            Check(owned.Holdings == row.Holdings && owned.ExcessQuantity is null);
        });
        test("Source owner container range and paging filters preserve full holdings distribution", () =>
        {
            var browser = new ItemBrowser([new(10, "原木", "材料", true), new(20, "树脂", "材料", false)], Snapshot(),
                [new(new(10), 2), new(new(10, true), 1)], new(), [
                    Bag(1, 10000, new StorageSlot(0, new ItemKey(10), 3)), Bag(1, 10001, new StorageSlot(0, new ItemKey(10), 4)),
                    Bag(2, 10000, new StorageSlot(0, new ItemKey(10), 8), new(1, new ItemKey(10, true), 11))]);
            var query = new ItemBrowseQuery(Text: "10", Quality: ItemQualityFilter.Nq, Source: InventorySourceFilter.Retainers, Owner: 1,
                Container: 10000, MinQuantity: 3, MaxQuantity: 3, PageSize: 1, Page: 50);
            var row = browser.Query(query).Rows.Single();
            Check(row.Count.Quantity == 3 && row.Locations.Single().Quantity == 3);
            Check(row.Holdings.Current.Quantity == 6 && row.Holdings.RetainersKnownQuantity == 15);
            Check(row.Holdings.Retainers.Count == 2);
            var all = browser.Query(query with
            {
                Source = InventorySourceFilter.All,
                Owner = 0,
                Container = null,
                MinQuantity = null,
                MaxQuantity = null
            });
            Check(all.Rows.Single().Holdings == row.Holdings);
            var hq = browser.Query(query with
            {
                Quality = ItemQualityFilter.Hq,
                Owner = 2,
                Container = null,
                MinQuantity = null,
                MaxQuantity = null
            }).Rows.Single();
            Check(hq.Holdings.Current.Quantity == 2 && hq.Holdings.RetainersKnownQuantity == 11);
        });
        test("Rebuilt index drops old retainer quantities after cache removal", () =>
        {
            CatalogItem[] catalog = [new(20, "树脂", "材料", false)];
            var old = new ItemBrowser(catalog, Snapshot(), [], new(), [Bag(1, 10000, new StorageSlot(0, new ItemKey(20), 7))]);
            var fresh = new ItemBrowser(catalog, Snapshot(), [], new());
            var query = new ItemBrowseQuery(Scope: ItemBrowseScope.Catalog);
            Check(old.Query(query).Rows.Single().Holdings.RetainersKnownQuantity == 7);
            Check(fresh.Query(query).Rows.Single().Holdings.RetainersKnownQuantity is null);
        });
    }
}
