using Aetherfolio.Core;
using Aetherfolio.UI;

static class StorageMatchNavigatorTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Storage match navigation assertion failed.");
    }
    private static StorageContainer Bag(string source, int owner, uint container, SlotPositionKind kind, params StorageSlot[] slots)
        => new(source, owner, container, container is 2001 or 12001 ? 18 : container == 12999 ? 175 : 35,
            DataQuality.Stale, false, kind, slots);
    private static void Update(StorageMatchNavigator nav, IEnumerable<StorageContainer> containers, IReadOnlySet<ItemKey> matching)
    {
        var snapshot = containers.ToArray();
        nav.Update(snapshot, matching, StorageIllustrativeGrid.Build(snapshot, _ => 1).ToDictionary(x => (x.Source, x.Owner)));
    }
    public static void Register(Action<string, Action> test)
    {
        test("Equipped grid reserves only three real slots in the first row and orders armor and accessories by game part", () =>
        {
            var grid = StorageMatchNavigator.EquippedGrid;
            Check(grid.Count == 15 && grid[3] is null && grid[4] is null);
            var parts = grid.OfType<int>().Select(EquippedInventory.Part);
            Check(parts.SequenceEqual(new ItemEquipmentSlot?[]
            {
                ItemEquipmentSlot.MainHand, ItemEquipmentSlot.OffHand, ItemEquipmentSlot.SoulCrystal,
                ItemEquipmentSlot.Head, ItemEquipmentSlot.Body, ItemEquipmentSlot.Hands, ItemEquipmentSlot.Legs, ItemEquipmentSlot.Feet,
                ItemEquipmentSlot.Ears, ItemEquipmentSlot.Neck, ItemEquipmentSlot.Wrists, ItemEquipmentSlot.RightFinger, ItemEquipmentSlot.LeftFinger
            }));
        });
        test("Equipped navigation follows visible rows across empty parts and keeps the soul crystal's real slot on refresh", () =>
        {
            var gear = new StorageContainer("equipped", 0, EquippedInventory.ContainerId, EquippedInventory.Capacity,
                DataQuality.Fresh, true, SlotPositionKind.Display,
                [new(0, new(10), 1), new(2, new(20), 1), new(7, new(30), 1), new(8, new(40), 1), new(13, new(50), 1)]);
            var nav = new StorageMatchNavigator();
            var matching = gear.Locations.Select(x => x.Item).ToHashSet();
            Update(nav, [gear], matching);
            Check(nav.Targets.Select(x => x.Slot).SequenceEqual(new int?[] { 0, 13, 2, 7, 8 }));
            nav.Move(1);
            nav.Move(1);
            var crystal = new StorageMatchTarget("equipped", 0, new(50), EquippedInventory.ContainerId, 13);
            Check(nav.Current == crystal && nav.Pending == crystal);
            var withOffHand = new StorageContainer(gear.Source, gear.Owner, gear.Container, gear.Capacity, gear.Quality,
                true, gear.PositionKind, gear.Slots.Append(new StorageSlot(1, new(60), 1)));
            matching.Add(new(60));
            Update(nav, [withOffHand], matching);
            Check(nav.Index == 2 && nav.Current == crystal && nav.Consume(crystal));
            nav.Move(1);
            Check(nav.Current is { Slot: 2 });
        });
        test("Equipped ring matches navigate distinct real parts, independent of the retired waist slot", () =>
        {
            var gear = new StorageContainer("equipped", 0, 1000, 14, DataQuality.Fresh, true, SlotPositionKind.Display,
                [new(11, new(10), 1), new(12, new(10), 1)]);
            var nav = new StorageMatchNavigator();
            Update(nav, [gear], new HashSet<ItemKey> { new(10) });
            Check(nav.Targets.SequenceEqual([new("equipped", 0, new(10), 1000, 11), new("equipped", 0, new(10), 1000, 12)]));
            Check(EquippedInventory.Part(11) == ItemEquipmentSlot.RightFinger && EquippedInventory.Part(12) == ItemEquipmentSlot.LeftFinger
                && EquippedInventory.Part(5) is null && EquippedInventory.Part(14) is null
                && EquippedInventory.Part(0) == ItemEquipmentSlot.MainHand && EquippedInventory.Part(13) == ItemEquipmentSlot.SoulCrystal);
        });
        test("Armory navigation keeps each part, last real slot and order kind without any preview indexes", () =>
        {
            var pages = ArmoryInventory.Containers.ToArray().Select(id =>
            {
                var capacity = ArmoryInventory.Capacity(id);
                return new StorageContainer("armory", 0, id, capacity, DataQuality.Fresh, true,
                    id == 3300 ? SlotPositionKind.Display : SlotPositionKind.Storage, [new(capacity - 1, new(10), 1)]);
            }).ToArray();
            var nav = new StorageMatchNavigator();
            var matches = new HashSet<ItemKey> { new(10) };
            Check(StorageIllustrativeGrid.Build(pages, _ => throw new Exception()).Count == 0);
            Update(nav, pages, matches);
            Check(nav.Targets.Count == 12 && nav.Targets.All(x => x.PreviewIndex is null));
            Check(nav.Targets.Select(x => x.Container!.Value).SequenceEqual(ArmoryInventory.Containers.ToArray()));
            Check(nav.Targets[0].Slot == 49 && nav.Targets[1].Slot == 34 && nav.Targets[10].Slot == 49 && nav.Targets[11].Slot == 25);
            Check(pages.SelectMany(c => c.Locations).All(StorageMatchNavigator.CanLocate));
            nav.Locate();
            Check(nav.Pending is { Container: 3500, Slot: 49, PositionKind: SlotPositionKind.Storage });
            pages[0] = new("armory", 0, 3500, 50, DataQuality.Fresh, true, SlotPositionKind.Display, pages[0].Slots);
            Update(nav, pages, matches);
            Check(nav.Current == null && nav.Pending == null);
            Update(nav, pages.Skip(1), matches);
            Check(nav.Targets.Count == 11 && nav.Targets[0].Container == 3200);
            Check(!StorageMatchNavigator.CanLocate(pages[1].Locations.Single() with
            {
                Slot = 35
            }));
        });
        test("Real furniture slots remain separate navigation targets with original positions and stack quantities", () =>
        {
            var bag = Bag("retainer", 1, 10000, SlotPositionKind.Display,
                new(0, new(10), 1), new(34, new(10), 1), new(1, new(10, true), 1), new(2, new(10), 1, true));
            var nav = new StorageMatchNavigator();
            Update(nav, [bag], new HashSet<ItemKey> { new(10) });
            Check(nav.Targets.SequenceEqual([new("retainer", 1, new(10), 10000, 0), new("retainer", 1, new(10), 10000, 34)]));
            Check(bag.Layout()[0]!.Quantity == 1 && bag.Layout()[34]!.Quantity == 1 && bag.Slots.Count == 4);
            Update(nav, [bag], new HashSet<ItemKey> { new(10, true) });
            Check(nav.Targets.Single() == new StorageMatchTarget("retainer", 1, new(10, true), 10000, 1));
        });
        test("Previous next and locate wrap across owners and scrolling is consumed only by its exact target once", () =>
        {
            var nav = new StorageMatchNavigator();
            Update(nav, [Bag("current", 0, 0, SlotPositionKind.Display, new StorageSlot(12, new(10), 4)),
                Bag("retainer", 1, 10001, SlotPositionKind.Display, new StorageSlot(7, new(10), 2)),
                Bag("saddlebag", 0, 4000, SlotPositionKind.Display, new StorageSlot(12, new(10), 3))], new HashSet<ItemKey> { new(10) });
            Check(nav.Index == -1 && nav.Pending is null);
            nav.Move(-1);
            Check(nav.Index == 2 && nav.Current!.Value.Source == "saddlebag");
            Check(!nav.Consume(nav.Targets[0]) && nav.Pending == nav.Targets[2]);
            Check(nav.Consume(nav.Targets[2]) && !nav.Consume(nav.Targets[2]));
            nav.Move(1);
            Check(nav.Index == 0);
            nav.Move(1);
            Check(nav.Index == 1);
            Check(nav.Consume(nav.Targets[1]));
            nav.Locate();
            Check(nav.Pending == nav.Targets[1]);
            nav.Reset();
            Update(nav, [Bag("current", 0, 0, SlotPositionKind.Display, new StorageSlot(12, new(10), 4))], new HashSet<ItemKey> { new(10) });
            nav.Locate();
            Check(nav.Index == 0 && nav.Pending == nav.Targets[0]);
        });
        test("Illustrative furniture matches have distinct preview indexes and cannot masquerade as real positions", () =>
        {
            var nav = new StorageMatchNavigator();
            Update(nav, [Bag("retainer", 2, 12999, SlotPositionKind.Unknown,
                new(0, new(10), 3), new(1, new(10), 4), new(2, new(10, true), 2))], new HashSet<ItemKey> { new(10) });
            Check(nav.Targets.Count == 7 && nav.Targets.All(x => x.Container is null && x.Slot is null));
            Check(nav.Targets.Select(x => x.PreviewIndex).SequenceEqual(Enumerable.Range(0, 7).Select(x => (int?)x)));
            nav.Move(-1);
            Check(nav.Current!.Value.PreviewIndex == 6 && nav.Consume(nav.Current.Value));
            nav.Locate();
            Update(nav, [Bag("retainer", 2, 10000, SlotPositionKind.Display, new(2, new(10), 3), new(8, new(10), 4))],
                new HashSet<ItemKey> { new(10) });
            Check(nav.Targets.Count == 2 && nav.Index == -1 && nav.Pending is null);
            nav.Move(1);
            Check(nav.Current!.Value.Slot == 2 && nav.Current.Value.Container == 10000);
        });
        test("Snapshot refresh keeps an existing focus without repeated scrolling and changed item or scope drops stale navigation", () =>
        {
            var nav = new StorageMatchNavigator();
            var matching = new HashSet<ItemKey> { new(10), new(20) };
            Update(nav, [Bag("retainer", 1, 10000, SlotPositionKind.Display, new StorageSlot(2, new(10), 3))], matching);
            nav.Locate();
            var target = nav.Current!.Value;
            Update(nav, [Bag("retainer", 1, 10000, SlotPositionKind.Display, new StorageSlot(2, new(10), 5))], matching);
            Check(nav.Current == target && nav.Pending == target && nav.Consume(target));
            Update(nav, [Bag("retainer", 1, 10000, SlotPositionKind.Display, new StorageSlot(2, new(10), 5))], matching);
            Check(nav.Current == target && nav.Pending is null);
            nav.Locate();
            Update(nav, [Bag("retainer", 1, 10000, SlotPositionKind.Display, new StorageSlot(2, new(20), 1))], matching);
            Check(nav.Index == -1 && nav.Pending is null);
            nav.Locate();
            Update(nav, [Bag("retainer", 2, 10000, SlotPositionKind.Display, new StorageSlot(2, new(20), 1))], matching);
            Check(nav.Index == -1 && nav.Pending is null && nav.Targets.Single().Owner == 2);
            nav.Locate();
            Update(nav, [], matching);
            nav.Move(1);
            nav.Move(-1);
            nav.Locate();
            Check(nav.Targets.Count == 0 && nav.Index == -1 && nav.Current is null && nav.Pending is null);
        });
        test("Navigation traverses every matched slot beyond the result page and reset clears character scope", () =>
        {
            var nav = new StorageMatchNavigator();
            Update(nav, Enumerable.Range(0, 5).Select(page => Bag("retainer", 1, (uint)(10000 + page), SlotPositionKind.Display,
                Enumerable.Range(0, 35).Select(slot => new StorageSlot(slot, new(10), 1)).ToArray())), new HashSet<ItemKey> { new(10) });
            Check(nav.Targets.Count == 175);
            nav.Move(-1);
            Check(nav.Current == new StorageMatchTarget("retainer", 1, new(10), 10004, 34));
            nav.Reset();
            Check(nav.Targets.Count == 0 && nav.Index == -1 && nav.Pending is null);
        });
        test("Crystal matches follow the six element rows and three type columns after ordinary bags", () =>
        {
            var nav = new StorageMatchNavigator();
            Update(nav, [Bag("retainer", 1, 12001, SlotPositionKind.Display,
                    Enumerable.Range(0, 18).Select(slot => new StorageSlot(slot, new((uint)(100 + slot)), 1)).ToArray()),
                Bag("retainer", 1, 10000, SlotPositionKind.Display, new StorageSlot(0, new(10), 1))],
                Enumerable.Range(100, 18).Select(x => new ItemKey((uint)x)).Append(new(10)).ToHashSet());
            Check(nav.Targets[0].Container == 10000);
            Check(nav.Targets.Skip(1).Select(x => x.Slot).SequenceEqual(
                new int?[] { 0, 6, 12, 1, 7, 13, 2, 8, 14, 3, 9, 15, 4, 10, 16, 5, 11, 17 }));
        });
    }
}
