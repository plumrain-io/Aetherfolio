using Aetherfolio.Core;

static class RetainerInventorySummaryTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Retainer inventory summary assertion failed.");
    }

    private static StorageContainer[] Bags(bool raw = false)
        => Enumerable.Range(0, raw ? 7 : 5).Select(page => new StorageContainer("retainer", 1,
            (uint)(10000 + page), raw ? 25 : 35, DataQuality.Stale, true,
            raw ? SlotPositionKind.Storage : SlotPositionKind.Display,
            page == 0 ? [new(0, new ItemKey(10), 99), new(1, new ItemKey(10, true), 5),
                new(2, new ItemKey(10), 1, Excluded: true)] : [])).ToArray();

    private static StorageContainer Quantity(int owner = 1) => new("retainer", owner, 12999, 175,
        DataQuality.Stale, true, SlotPositionKind.Unknown, [new(0, new ItemKey(10), 999)]);

    private static StorageContainer Market(int count, int owner = 1) => new RetainerMarketSnapshot(123,
        DateTimeOffset.UtcNow, Enumerable.Range(0, 20).Select(i => new StorageSlot(i,
            i < count ? new ItemKey(10, i % 2 == 0) : null, i < count ? 99 : 0))).Present(owner);

    private static RetainerInventorySummary Summary(params StorageContainer[] containers)
    {
        var usage = InventoryCapacity.Calculate(containers, [1]).Single(x => x.Storage == new InventoryStorageKey("retainer", 1));
        return RetainerInventorySummary.Create(1, containers, usage);
    }

    public static void Register(Action<string, Action> test)
    {
        test("Retainer summary uses full raw and display capacity including excluded occupied slots", () =>
        {
            foreach (var raw in new[] { false, true })
            {
                var summary = Summary(Bags(raw));
                Check(summary.Usage is { Capacity: 175, Occupied: 3, Empty: 172, Unknown: 0 });
                Check(summary.MarketListings is null && !summary.QuantitiesRead);
            }
        });
        test("Retainer summary keeps quantity-only inventory positions unknown", () =>
        {
            var summary = Summary(Quantity());
            Check(summary.QuantitiesRead && summary.Usage is { Unknown: 175, Empty: 0, Occupied: 0 });
            Check(summary.MarketListings is null);
        });
        test("Retainer summary reports partial pages and sparse slots without inventing empty slots", () =>
        {
            var summary = Summary(Bags()[0]);
            Check(summary.Usage is { Occupied: 3, Empty: 32, Unknown: 140 });
            var sparse = new StorageContainer("retainer", 1, 10000, 35, DataQuality.Stale, false,
                SlotPositionKind.Display, [new(0, new ItemKey(10), 1), new(2, null, 0)]);
            Check(Summary(sparse).Usage is { Occupied: 1, Empty: 1, Unknown: 173 });
        });
        test("Retainer summary market positions cannot prove ordinary inventory positions", () =>
        {
            var summary = Summary(Market(7));
            Check(summary.MarketListings == 7 && !summary.QuantitiesRead && summary.Usage is { Unknown: 175 });
            summary = Summary(Quantity(), Market(20));
            Check(summary.MarketListings == 20 && summary.QuantitiesRead && summary.Usage is { Unknown: 175 });
        });
        test("Retainer summary crystals and listings do not alter capacity or cross owner boundaries", () =>
        {
            var crystals = new StorageContainer("retainer", 1, 12001, 18, DataQuality.Stale, true,
                SlotPositionKind.Display, Enumerable.Range(0, 18).Select(i => new StorageSlot(i, new ItemKey((uint)i + 2), 9999)));
            var summary = Summary([.. Bags(), crystals, Market(20), Quantity(2), Market(3, 2)]);
            Check(summary.Usage is { Occupied: 3, Empty: 172, Unknown: 0 });
            Check(!summary.QuantitiesRead && summary.MarketListings == 20);
            Check(Summary(crystals).Usage is { Unknown: 175 });
        });
        test("Retainer summary distinguishes unread inventories and listings from confirmed empty", () =>
        {
            var unread = Summary();
            Check(unread.Usage is { Unknown: 175 } && unread.MarketListings is null && !unread.QuantitiesRead);
            var bags = Bags().Select(c => new StorageContainer(c.Source, c.Owner, c.Container, c.Capacity,
                c.Quality, true, c.PositionKind, [])).ToArray();
            var empty = Summary([.. bags, Market(0)]);
            Check(empty.Usage is { Occupied: 0, Empty: 175, Unknown: 0 } && empty.MarketListings == 0);
            var partialMarket = new StorageContainer("retainer", 1, 12002, 20, DataQuality.Stale, false,
                SlotPositionKind.Storage, [new(0, new ItemKey(10), 1)]);
            Check(Summary(partialMarket).MarketListings is null);
        });
        test("Retainer summary ignores unavailable and unrelated source data", () =>
        {
            var containers = new[] { Quantity(), Market(1) }.Select(c => new StorageContainer(c.Source, c.Owner,
                c.Container, c.Capacity, DataQuality.Unavailable, c.IsComplete, c.PositionKind, c.Slots)).ToArray();
            var summary = Summary(containers);
            Check(!summary.QuantitiesRead && summary.MarketListings is null && summary.Usage is { Unknown: 175 });
            var unrelated = new StorageContainer("other", 1, 12999, 175, DataQuality.Stale, true,
                SlotPositionKind.Unknown, []);
            Check(!Summary(unrelated).QuantitiesRead);
        });
    }
}
