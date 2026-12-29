using Aetherfolio.Core;
using Aetherfolio.UI;

static class StorageIllustrativeGridTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Illustrative grid assertion failed.");
    }
    private static StorageContainer Bag(int owner, uint id, SlotPositionKind kind, params StorageSlot[] slots)
        => new("retainer", owner, id, id == 12001 ? 18 : id == 12999 ? 175 : 25, DataQuality.Stale, true, kind, slots);
    public static void Register(Action<string, Action> test)
    {
        test("Quantity-only furniture splits one per icon and ordinary quantities split at game stack limits without changing facts", () =>
        {
            var bag = Bag(1, 12999, SlotPositionKind.Unknown, new StorageSlot(0, new(10), 6), new(1, new(20), 250), new(2, new(10, true), 2));
            var group = StorageIllustrativeGrid.Build([bag], id => id == 10 ? 1u : 99u).Single();
            Check(!group.HasRawPositions && group.PageCount == 1 && group.OmittedRows == 0 && group.Cells.Count == 11);
            Check(group.Cells.Count(x => x.Item == new ItemKey(10)) == 6 && group.Cells.Where(x => x.Item.ItemId == 10).All(x => x.Quantity == 1));
            Check(group.Cells.Where(x => x.Item.ItemId == 20).Select(x => x.Quantity).SequenceEqual([99L, 99L, 52L]));
            Check(group.Cells.All(x => x.Kind == PreviewQuantityKind.EstimatedStack));
            Check(bag.Slots.Count == 3 && bag.PositionKind == SlotPositionKind.Unknown && bag.Slots[0].Quantity == 6);
        });
        test("Raw positions without display order retain individual real stacks and owner boundaries exclude crystals collectibles and mapped grids", () =>
        {
            var groups = StorageIllustrativeGrid.Build([
                Bag(1, 10000, SlotPositionKind.Storage, new StorageSlot(0, new(10), 6), new(5, new(10), 4), new(6, new(10), 9, true)),
                Bag(2, 12999, SlotPositionKind.Unknown, new StorageSlot(0, new(20), 3)),
                Bag(1, 12001, SlotPositionKind.Display, new StorageSlot(0, new(2), 13)),
                Bag(3, 10000, SlotPositionKind.Display, new StorageSlot(0, new(10), 8))], _ => 99);
            Check(groups.Count == 2 && groups[0].HasRawPositions && !groups[1].HasRawPositions);
            Check(groups[0].Cells.Select(x => x.Quantity).SequenceEqual([6L, 4L]) && groups[0].Cells.All(x => x.Kind == PreviewQuantityKind.CapturedStack));
            Check(groups[1].Owner == 2 && groups[1].Cells.Single().Quantity == 3);
        });
        test("Unknown metadata keeps explicit total icons and huge quantities are bounded while preserving totals and later items", () =>
        {
            var bags = new[] { Bag(1, 12999, SlotPositionKind.Unknown, new StorageSlot(0, new(10), long.MaxValue), new(1, new(20), 2)) };
            var unknown = StorageIllustrativeGrid.Build(bags, _ => null).Single();
            Check(unknown.Cells.Count == 2 && unknown.Cells.All(x => x.Kind == PreviewQuantityKind.ItemTotal));
            var bounded = StorageIllustrativeGrid.Build(bags, _ => 1).Single();
            Check(bounded.Cells.Count == StorageIllustrativeGrid.MaximumCells && bounded.Cells.Sum(x => x.Item.ItemId == 10 ? x.Quantity : 0) == long.MaxValue);
            Check(bounded.Cells.Where(x => x.Item.ItemId == 20).Sum(x => x.Quantity) == 2 && bounded.Cells.Any(x => x.Kind == PreviewQuantityKind.ItemTotal));
        });
        test("Full unknown inventory splits into independent 35 icon pages and verified replacement removes all illustrative data", () =>
        {
            var bag = Bag(1, 12999, SlotPositionKind.Unknown, new StorageSlot(0, new(10), 175));
            var group = StorageIllustrativeGrid.Build([bag], _ => 1).Single();
            Check(group.PageCount == 5 && group.Cells.Count == 175);
            Check(StorageIllustrativeGrid.Build([Bag(1, 10000, SlotPositionKind.Display, new StorageSlot(0, new(10), 1))], _ => 1).Count == 0);
            Check(StorageIllustrativeGrid.Build([Bag(1, 12999, SlotPositionKind.Unknown)], _ => 1).Single().PageCount == 0);
            Check(StorageIllustrativeGrid.Build([], _ => 1).Count == 0);
        });
        test("Abnormal groups exceeding the icon budget explicitly report omitted rows", () =>
        {
            var bags = Enumerable.Range(0, 3).Select(page => Bag(1, (uint)(13000 + page), SlotPositionKind.Unknown,
                Enumerable.Range(0, 25).Select(slot => new StorageSlot(slot, new((uint)(page * 25 + slot + 1)), 1)).ToArray()));
            // 构造较多容器测试上限；正常雇员快照仍由Core限制为固定容器集合。
            var many = Enumerable.Range(0, 6).SelectMany(owner => bags.Select(x => new StorageContainer("retainer", 1,
                x.Container + (uint)(owner * 3), 25, DataQuality.Stale, true, SlotPositionKind.Unknown,
                x.Slots.Select(s => s with { Item = new ItemKey(s.Item!.Value.ItemId + (uint)(owner * 75)) }))));
            var group = StorageIllustrativeGrid.Build(many, _ => 1).Single();
            Check(group.Cells.Count == StorageIllustrativeGrid.MaximumCells && group.OmittedRows == 100);
        });
    }
}
