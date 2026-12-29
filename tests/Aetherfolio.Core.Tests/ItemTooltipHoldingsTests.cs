using Aetherfolio.Core;

internal static class ItemTooltipHoldingsTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Tooltip holdings assertion failed.");
    }
    private static InventorySnapshot Unknown() => new("test", "test", DataQuality.Unknown);
    private static StorageContainer Bag(string source, int owner, uint page, params StorageSlot[] slots)
        => new(source, owner, page, 35, DataQuality.Stale, false, SlotPositionKind.Unknown, slots);

    public static void Register(Action<string, Action> test)
    {
        test("Tooltip groups NQ and HQ across pages and position kinds by source and owner", () =>
        {
            var index = new ItemTooltipHoldingsIndex([
                Bag("retainer", 1, 10000, new(0, new ItemKey(10), 3), new(1, new ItemKey(10, true), 4)),
                new("retainer", 1, 10001, 35, DataQuality.Stale, false, SlotPositionKind.Display,
                    [new(0, new ItemKey(10), 5)]),
                Bag("retainer", 2, 10000, new StorageSlot(0, new ItemKey(10, true), 2)),
                Bag("saddlebag", 0, 4000, new StorageSlot(0, new ItemKey(10), 6)),
                Bag("saddlebag", 0, 4101, new StorageSlot(0, new ItemKey(10, true), 1))]);
            var rows = index.Read(10, Unknown());
            Check(rows.Count == 3);
            Check(rows[0] == new ItemTooltipHolding("retainer", 1, 8, 4) && rows[0].Total == 12);
            Check(rows[1] == new ItemTooltipHolding("retainer", 2, null, 2));
            Check(rows[2] == new ItemTooltipHolding("saddlebag", 0, 6, 1));
        });
        test("Tooltip follows the current retainer display order instead of stable aliases", () =>
        {
            var index = new ItemTooltipHoldingsIndex([
                Bag("retainer", 1, 10000, new StorageSlot(0, new ItemKey(10), 1)),
                Bag("retainer", 2, 10000, new StorageSlot(0, new ItemKey(10), 2)),
                Bag("retainer", 3, 10000, new StorageSlot(0, new ItemKey(10), 3))
            ], [3, 1, 2]);
            var rows = index.Read(10, Unknown());
            Check(rows.Select(x => x.Owner).SequenceEqual([3, 1, 2]));
        });
        test("Tooltip retainer inventory and sale rows both follow game order with missing owners skipped", () =>
        {
            var index = new ItemTooltipHoldingsIndex([
                Bag("retainer", 1, 10000, new StorageSlot(0, new ItemKey(10), 1)),
                Bag("retainer", 2, 10000, new StorageSlot(0, new ItemKey(10), 2)),
                Bag("retainer", 1, RetainerMarketSnapshot.ContainerId, new StorageSlot(0, new ItemKey(10), 3)),
                Bag("retainer", 2, RetainerMarketSnapshot.ContainerId, new StorageSlot(0, new ItemKey(10), 4)),
                Bag("retainer", 3, RetainerMarketSnapshot.ContainerId, new StorageSlot(0, new ItemKey(10), 5))
            ], [3, 4, 2, 1]);
            var rows = index.Read(10, Unknown());
            Check(rows.Where(x => !x.ForSale).Select(x => x.Owner).SequenceEqual([2, 1]));
            Check(rows.Where(x => x.ForSale).Select(x => x.Owner).SequenceEqual([3, 2, 1]));
            Check(rows.Sum(x => x.Total) == 15);
        });
        test("Tooltip prefers current quantity snapshot without double counting physical slots", () =>
        {
            var index = new ItemTooltipHoldingsIndex([
                Bag("current", 0, 0, new StorageSlot(0, new ItemKey(10), 6)),
                Bag("current", 0, 1, new StorageSlot(0, new ItemKey(10, true), 2))]);
            var snapshot = new InventorySnapshot("test", "test", DataQuality.Fresh,
                new Dictionary<ItemKey, long> { [new(10)] = 9, [new(10, true)] = 3 }, true);
            Check(index.Read(10, snapshot).Single() == new ItemTooltipHolding("current", 0, 9, 3));
            Check(index.Read(20, snapshot).Count == 0);
            Check(new ItemTooltipHoldingsIndex([]).Read(10, snapshot).Single().Total == 12);
        });
        test("Tooltip omits confirmed empty current inventory while retaining known retainer holdings", () =>
        {
            var index = new ItemTooltipHoldingsIndex([
                Bag("retainer", 1, 12999, new StorageSlot(0, new ItemKey(10), 7))
            ]);
            var complete = new InventorySnapshot("test", "test", DataQuality.Fresh,
                new Dictionary<ItemKey, long>(), true);
            var rows = index.Read(10, complete);
            Check(rows.Count == 1 && rows[0] == new ItemTooltipHolding("retainer", 1, 7, null));
        });
        test("Tooltip missing cached quality stays unknown instead of inventing zero", () =>
        {
            var index = new ItemTooltipHoldingsIndex([
                Bag("retainer", 1, 10000, new StorageSlot(0, new ItemKey(10), 5))]);
            var row = index.Read(10, Unknown()).Single();
            Check(row.Nq == 5 && row.Hq is null && row.Total == 5);
            Check(index.Read(20, Unknown()).Count == 0);
        });
        test("Tooltip excludes collectables unavailable sources and invalid retainer owners", () =>
        {
            var index = new ItemTooltipHoldingsIndex([
                Bag("retainer", 1, 10000, new(0, new ItemKey(10), 7), new(1, new ItemKey(10), 100, true)),
                Bag("retainer", 0, 10000, new StorageSlot(0, new ItemKey(10), 200)),
                Bag("current", 9, 0, new StorageSlot(0, new ItemKey(10), 200)),
                Bag("saddlebag", 9, 4000, new StorageSlot(0, new ItemKey(10), 200)),
                Bag("other", 1, 10000, new StorageSlot(0, new ItemKey(10), 300)),
                new("retainer", 2, 10000, 35, DataQuality.Unavailable, false, SlotPositionKind.Unknown,
                    [new(0, new ItemKey(10), 400)])]);
            Check(index.Read(10, Unknown()).Single().Total == 7);
        });
        test("Tooltip index freezes values instead of retaining mutable source enumeration", () =>
        {
            var storage = new List<StorageContainer> { Bag("retainer", 1, 10000, new StorageSlot(0, new ItemKey(10), 5)) };
            var index = new ItemTooltipHoldingsIndex(storage);
            storage.Clear();
            Check(index.Read(10, Unknown()).Single().Nq == 5);
        });
        test("Tooltip rejects duplicate containers and overflowing quantities", () =>
        {
            var bag = Bag("retainer", 1, 10000, new StorageSlot(0, new ItemKey(10), long.MaxValue));
            try
            {
                _ = new ItemTooltipHoldingsIndex([bag, bag]);
                throw new Exception("Expected duplicate rejection.");
            }
            catch (InvalidDataException) { }
            try
            {
                _ = new ItemTooltipHoldingsIndex([bag, Bag("retainer", 1, 10001, new StorageSlot(0, new ItemKey(10), 1))]);
                throw new Exception("Expected overflow rejection.");
            }
            catch (OverflowException) { }
        });
    }
}
