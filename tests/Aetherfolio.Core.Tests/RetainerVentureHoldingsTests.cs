using Aetherfolio.Core;

static class RetainerVentureHoldingsTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Venture holdings keeps quality and owners distinct and ignores other inventories", () =>
        {
            var source = new ItemVentureSource(1, 10, "采矿工", 1, 1, 60, 0, 1, new[] { 5 });
            var knowledge = new ItemKnowledgeIndex([], [], ventures: [source]);
            StorageContainer Bag(string kind, int owner, SlotPositionKind positions, params StorageSlot[] slots)
                => new(kind, owner, 12999, 175, DataQuality.Stale, false, positions, slots);
            var rows = RetainerVentureHoldings.Build([
                Bag("retainer", 1, SlotPositionKind.Unknown, new(0, new ItemKey(10), 4), new(1, new ItemKey(10, true), 2)),
                Bag("retainer", 2, SlotPositionKind.Display, new(0, new ItemKey(10), 6), new(1, new ItemKey(20), 7)),
                Bag("current", 0, SlotPositionKind.Display, new StorageSlot(0, new ItemKey(10), 99))], knowledge);
            if (rows.Count != 2 || rows[0].Quantity != 10 || rows[1].Quantity != 2
                || rows[0].Owners.Count != 2 || rows[0].Owners[0].KnownPositionCount != 0
                || rows[0].Owners[1].KnownPositionCount != 1 || rows[0].Sources.Single().TaskId != 1)
                throw new Exception("Venture holdings identity mismatch.");
            var firstOwner = RetainerVentureHoldings.ForOwner(rows, 1);
            if (firstOwner.Count != 2 || firstOwner[0].Quantity != 4 || firstOwner[0].Owners.Count != 1
                || firstOwner[0].Owners[0].Owner != 1 || firstOwner[0].Owners[0].KnownPositionCount != 0
                || firstOwner[1].Item != new ItemKey(10, true) || firstOwner[1].Quantity != 2
                || firstOwner[1].Owners.Single().Owner != 1
                || RetainerVentureHoldings.ForOwner(rows, 99).Count != 0
                || RetainerVentureHoldings.ForOwner(rows, null).Sum(x => x.Quantity) != 12)
                throw new Exception("Retainer-scoped venture holdings projection mismatch.");
        });
    }
}
