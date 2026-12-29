using Aetherfolio.Core;

static class OrganizationSimulationTests
{
    private static readonly InventoryStorageKey Bag = new("current"), A = new("retainer", 1), B = new("retainer", 2);
    private static readonly ItemKey Wood = new(100), Ore = new(200);
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Unexpected joint capacity or allocation.");
    }

    private static StorageContainer[] Store(InventoryStorageKey key, int free, params (ItemKey Item, int Count)[] items)
    {
        var bag = key == Bag;
        var pages = bag ? 4 : 5;
        return Enumerable.Range(0, pages).Select(p => new StorageContainer(key.Source, key.Owner,
            (uint)(bag ? p : 10000 + p), 35, DataQuality.Fresh, true, SlotPositionKind.Display,
            Enumerable.Range(0, 35).Select(i =>
            {
                var index = 35 * p + i;
                if (index < items.Length)
                    return new StorageSlot(i, items[index].Item, items[index].Count);
                return index < 35 * pages - free ? new(i, null, 1, true) : new(i, null, 0);
            }))).ToArray();
    }

    private static OrganizationIntent Move(ItemKey item, params InventoryStorageKey[] targets)
        => new(Guid.NewGuid(), item, 99, InventorySourceFilter.Current, targets);
    private static OrganizationSimulation Run(StorageContainer[] stores, params OrganizationIntent[] intents)
        => OrganizationSimulator.Run(stores, [1, 2], intents, OrganizationMode.Consolidate);

    public static void Register(Action<string, Action> test)
    {
        test("Only verified raw slots bind; disjoint slots share a carry floor and retain the original quantity", () =>
        {
            var raw = Store(Bag, 3, (Wood, 10), (Wood, 20))
                .Select(c => new StorageContainer(c.Source, 0, c.Container, 35, DataQuality.Fresh, true, SlotPositionKind.Storage, c.Slots)).ToArray();
            var order = Enumerable.Range(0, 140).Select(n => new InventorySlotAddress(n / 35, n % 35)).Reverse().ToArray();
            var mapped = InventoryDisplayOrder.Map(raw, order);
            StorageContainer[] storage = [.. mapped, .. Store(A, 1, (Wood, 30))];
            var list = new InventoryOrganizationChecklist();
            var row = InventoryOptimizer.Analyze([new(100, "Wood", "", false, StackSize: 99)], storage, [1], [], new()).Rows.Single();
            Check(list.Add(row, new(), storage, DateTimeOffset.UtcNow));
            var entry = list.Entries.Single();
            Check(entry.RawSlots.Count == 2 && entry.RawSlots.All(x => x.Store == Bag));
            var first = entry.RawSlots.Single(x => x.Raw.Slot == 1).Raw;
            var other = entry.RawSlots.Single(x => x.Raw.Slot == 0).Raw;
            Check(first is { Quantity: 20, Container: 0, PositionKind: SlotPositionKind.Storage });
            entry.Specify(null, A, Bag, first);
            Check(list.Revision == 2 && entry.BoundSlot == first);
            try
            {
                entry.Specify(null, A, Bag, first with
                {
                    Quantity = 21
                });
                throw new Exception("Bad binding.");
            }
            catch (ArgumentException) { }
            var intent = Move(Wood, A) with
            {
                BoundSlot = first,
                From = Bag,
                BagLimit = 25
            };
            Check(Run(storage, intent, intent with
            {
                Id = Guid.NewGuid(),
                BoundSlot = other
            }) is
            { BagReleased: 1, Rows: [{ Moved: 20 }, { Moved: 5, Remaining: 5 }] });
            Check(Run(storage, intent, intent with
            {
                Id = Guid.NewGuid()
            }).Rows[1].Reason == AllocationReason.Duplicate);
            Check(Run(storage, intent, Move(Wood, A)).Rows.All(x => x.Reason == AllocationReason.Conflict));
            Check(Run(storage, intent with
            {
                BoundSlot = first with
                {
                    Quantity = 22
                }
            }).Rows.Single().Reason == AllocationReason.Changed);
            Check(Run([.. Store(Bag, 2, (Wood, 10), (Wood, 20)), .. Store(A, 1)], intent)
                .Rows.Single().Reason == AllocationReason.Changed);
            var swapped = InventoryDisplayOrder.Map(raw, order.Reverse().ToArray());
            Check(entry.NeedsReview([.. swapped, .. Store(A, 1, (Wood, 30))], new()));
        });
        test("Bag-only routes require explicit new slots; existing-only never opens a slot or pulls back", () =>
        {
            StorageContainer[] stores = [.. Store(Bag, 2, (Wood, 80)), .. Store(A, 1), .. Store(B, 1, (Wood, 90))];
            var route = Move(Wood, A) with
            {
                Quantity = 50,
                Explicit = true,
                BagLimit = 60
            };
            OrganizationSimulation Sim(OrganizationMode mode, OrganizationIntent intent)
                => OrganizationSimulator.Run(stores, [1, 2], [intent], mode);
            Check(Sim(OrganizationMode.FreeBag, route) is
            {
                BagReleased: 0, NetReleased: -1,
                Rows: [{ Moved: 50, Remaining: 0, SourceLeft: 30, Transfers: 1 }]
            });
            Check(Sim(OrganizationMode.FreeBag, route with
            {
                AllowNew = false
            }).Rows.Single().Moved == 0);
            Check(Sim(OrganizationMode.ExistingStacks, route).Rows.Single().Moved == 0);
            Check(Sim(OrganizationMode.ExistingStacks, route with
            {
                Targets = [B]
            }).Rows.Single()
                is { Moved: 9, Remaining: 41, SourceLeft: 71 });
            Check(Sim(OrganizationMode.FreeBag, route with
            {
                Source = InventorySourceFilter.Retainers
            }).Rows.Single().Moved == 0);
        });
        test("Disjoint origins share headroom, including a newly opened slot but not a hypothetical historical slot", () =>
        {
            var bag = Store(Bag, 2, (Wood, 10));
            var a = Store(A, 1, (Wood, 10));
            var fromBag = Move(Wood, B) with
            {
                From = Bag
            };
            var fromA = Move(Wood, B) with
            {
                Source = InventorySourceFilter.Retainers,
                From = A
            };
            var plan = Run([.. bag, .. a, .. Store(B, 0, (Wood, 84))], fromBag, fromA);
            Check(plan is
            {
                BagReleased: 1, NetReleased: 1, Rows: [{ Moved: 10 },
                { Moved: 5, SourceLeft: 5, Remaining: 5, Transfers: 2, Reason: AllocationReason.Partial }]
            });
            Check(Run([.. bag, .. a, .. Store(B, 1)], fromBag, fromA) is
            { NetReleased: 1, Rows: [{ NetReleased: 0 }, { NetReleased: 1 }] });
            var stale = a.Select(c => new StorageContainer(c.Source, c.Owner, c.Container, 35,
                DataQuality.Stale, true, c.PositionKind, c.Slots));
            Check(Run([.. bag, .. stale, .. Store(B, 1)], fromA, fromBag) is
            { NetReleased: 0, Rows: [{ Historical: true }, { Reason: AllocationReason.Full }] });
            Check(Run([.. bag, .. a, .. Store(B, 1)], fromBag with
            {
                Targets = [A]
            }, fromA)
                .Rows.All(x => x.Reason == AllocationReason.Conflict));
        });
        test("Default net savings compare all feasible targets but ordered rules keep their first choice", () =>
        {
            StorageContainer[] storage = [.. Store(Bag, 1, (Wood, 10)), .. Store(A, 1), .. Store(B, 0, (Wood, 80))];
            var ordered = Move(Wood, A, B);
            Check(Run(storage, ordered) is { NetReleased: 0, Rows: [{ Target.Owner: 1 }] });
            Check(Run(storage, ordered with { PreferNet = true }) is { NetReleased: 1, Rows: [{ Target.Owner: 2 }] });
        });
        test("Full target takes incoming stock before counting local merges and never reports a local move as an import", () =>
        {
            var all = Move(Wood, B) with
            {
                Source = InventorySourceFilter.All
            };
            var b = Store(B, 0, (Wood, 30), (Wood, 30));
            Check(Run([.. Store(Bag, 1, (Wood, 80)), .. b], all) is
            { NetReleased: 1, Rows: [{ Moved: 80, Remaining: 0, LocalReleased: 0 }] });
            Check(Run([.. Store(Bag, 1, (Wood, 10)), .. b], all) is
            { NetReleased: 2, Rows: [{ Moved: 10, LocalReleased: 1 }] });
            Check(Run([.. Store(Bag, 1), .. b], all) is
            { NetReleased: 1, Rows: [{ Requested: 0, Moved: 0, LocalReleased: 1, Included: true }] });
        });
        test("Long-term routes preserve character scope, identity, quality, destination order and future schema", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "af-rules-" + Guid.NewGuid().ToString("N"));
            try
            {
                var partition = new CharacterDataPartition(root);
                var store = partition.OpenOrganizationRules(1);
                Check(store.Load().Count == 0 && !File.Exists(store.FilePath));
                var id = Guid.NewGuid();
                var rule = new OrganizationRule(new(100, true), null, null, 1, 30, StoragePreference.Ordered,
                    new Dictionary<int, RuleDestination> { [0] = new("retainer", 98), [1] = new("saddlebag", Extra: true) });
                store.Save(new Dictionary<Guid, OrganizationRule> { [id] = rule });
                var saved = partition.OpenOrganizationRules(1).Load()[id];
                Check(saved.Carry == 30 && saved.Item == new ItemKey(100, true) && saved.Destinations[0].Token == 98);
                Check(saved.Destinations[1].Extra && partition.OpenOrganizationRules(2).Load().Count == 0);
                var future = File.ReadAllText(store.FilePath).Replace("\"schemaVersion\":1", "\"schemaVersion\":999");
                File.WriteAllText(store.FilePath, future);
                try
                {
                    store.Save(new Dictionary<Guid, OrganizationRule>());
                    throw new Exception("Future rules overwritten.");
                }
                catch (UnsupportedViewSchemaException) { }
                Check(File.ReadAllText(store.FilePath) == future);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        });
        test("Joint storage absorbs headroom without a free slot, opens one or leaves two behind", () =>
        {
            var bag = Store(Bag, 10, (Wood, 10));
            var into = Move(Wood, A);
            Check(Run([.. bag, .. Store(A, 0, (Wood, 89))], into) is { BagReleased: 1, NetReleased: 1 });
            Check(Run([.. bag, .. Store(A, 1, (new(100, true), 89))], into) is { BagReleased: 1, NetReleased: 0 });
            Check(Run([.. bag, .. Store(A, 0, (Wood, 89))], into with
            {
                BagLimit = 8
            })
                is { BagReleased: 0, NetReleased: 0, Rows: [{ Moved: 8, Remaining: 2 }] });
            Check(Run([.. bag, .. Store(A, 1)], into with { Quantity = 8 }) is { BagReleased: 0, NetReleased: -1 });
        });
        test("One slot is allocated once and a rejected first choice leaves no ghost reservation", () =>
        {
            StorageContainer[] stores = [.. Store(Bag, 3, (Wood, 10), (Ore, 1)), .. Store(A, 1), .. Store(B, 0, (Ore, 98))];
            var wood = Move(Wood, A);
            var contested = Run(stores, wood, Move(Ore, A));
            Check(contested is { BagReleased: 1, NetReleased: 0, Rows: [_, { Reason: AllocationReason.Full }] });
            Check(Run(stores, wood, Move(Ore, A, B)) is { BagReleased: 2, NetReleased: 1 });
            Check(Run(stores, wood, Move(Wood, A)) is { BagReleased: 1, Rows: [_, { Reason: AllocationReason.Duplicate }] });
            Check(Run(stores, wood, Move(Wood, B)).Rows.All(x => x.Reason == AllocationReason.Conflict));
            var rollback = Run([.. Store(Bag, 3, (Wood, 10)), .. Store(A, 0, (Wood, 95)), .. Store(B, 0, (Wood, 80))],
                Move(Wood, A, B));
            Check(rollback.Rows.Single().Target == B && rollback.NetReleased == 1);
        });
        test("Blocked transit, splits, stale or partial stores cannot contribute to confirmed release", () =>
        {
            var transfer = Move(Wood, B) with
            {
                Source = InventorySourceFilter.Retainers
            };
            var owners = Store(A, 1, (Wood, 30)).Concat(Store(B, 0, (Wood, 60))).ToArray();
            Check(Run([.. Store(Bag, 0), .. owners], transfer) is
            {
                MissingSlots: 1, NetReleased: 0,
                Rows: [{ NetReleased: 1, Reason: AllocationReason.Transit }]
            });
            Check(Run([.. Store(Bag, 1), .. owners], transfer) is { NetReleased: 1, BagReleased: 0 });
            Check(Run([.. Store(Bag, 0, (Wood, 20)), .. owners], Move(Wood, B) with
            {
                Quantity = 5
            })
                is { MissingSlots: 1, Rows: [{ Reason: AllocationReason.Split }] });
            Check(Run([.. Store(Bag, 5, (Wood, 5)), .. owners.Skip(1)], Move(Wood, A)).NetReleased == 0);
            var stale = owners.Select(c => new StorageContainer(c.Source, c.Owner, c.Container, 35,
                DataQuality.Stale, true, c.PositionKind, c.Slots));
            Check(Run([.. Store(Bag, 1), .. stale], transfer) is { NetReleased: 0, Rows: [{ Historical: true }] });
        });
    }
}
