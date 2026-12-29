using Aetherfolio.Core;

static class InventoryOrganizationChecklistTests
{
    private static readonly CatalogItem Fact = new(10, "原木", "材料", true, StackSize: 99);
    private static readonly ItemKey Key = new(10);
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Checklist assertion failed.");
    }
    private static StorageContainer Bag(string source, int owner, uint container, params StorageSlot[] slots)
        => new(source, owner, container, 35, source == "current" ? DataQuality.Fresh : DataQuality.Stale, true, SlotPositionKind.Display, slots);
    private static StorageContainer[] Bags() => Enumerable.Range(0, 4).Select(page => Bag("current", 0, (uint)page,
            page == 0 ? [new(0, Key, 3), new(1, Key, 4)] : []))
        .Concat(Enumerable.Range(0, 5).Select(page => Bag("retainer", 1, (uint)(10000 + page),
            page == 0 ? [new StorageSlot(0, Key, 8)] : []))).ToArray();
    private static InventoryOptimizationRow Row(IEnumerable<StorageContainer> bags, InventoryOptimizationQuery? query = null)
        => InventoryOptimizer.Analyze([Fact], bags, [1], [], query ?? new()).Rows.Single();
    private static InventoryOrganizationEntry Add(InventoryOrganizationChecklist list, StorageContainer[] bags)
    {
        Check(list.Add(Row(bags), new(), bags, DateTimeOffset.UtcNow));
        return list.Entries.Last();
    }
    public static void Register(Action<string, Action> test)
    {
        test("Checklist notices when a saved exclusion tag starts matching the item", () =>
        {
            var bags = Bags();
            var id = Guid.NewGuid();
            var list = new InventoryOrganizationChecklist();
            var query = new InventoryOptimizationQuery(ExcludedTagIds: new HashSet<Guid> { id });
            Check(list.Add(Row(bags, query), query, bags, DateTimeOffset.UtcNow));
            var personal = new PersonalData { TagDefinitions = [new(id, "保留")] };
            Check(!list.Entries.Single().NeedsReview(bags, personal));
            personal.GetOrCreate(Key).Tags = ["保留"];
            Check(list.Entries.Single().NeedsReview(bags, personal) && !list.Entries.Single().Completed);
        });
        test("Checklist revision advances only when its rows or completion state change", () =>
        {
            var bags = Bags();
            var list = new InventoryOrganizationChecklist();
            Check(list.Revision == 0);
            list.Clear();
            list.ClearCompleted();
            list.Remove(Guid.NewGuid());
            Check(list.Revision == 0);
            var entry = Add(list, bags);
            Check(list.Revision == 1);
            Check(!list.Add(Row(bags), new(), bags, DateTimeOffset.UtcNow));
            entry.Completed = false;
            Check(list.Revision == 1);
            entry.Completed = true;
            Check(list.Revision == 2);
            entry.Completed = true;
            Check(list.Revision == 2);
            entry.Completed = false;
            Check(list.Revision == 3);
            list.ClearCompleted();
            Check(list.Revision == 3);
            list.Remove(entry.Id);
            Check(list.Revision == 4);
            list.Remove(entry.Id);
            list.Clear();
            Check(list.Revision == 4);
            Add(list, bags);
            list.Clear();
            Check(list.Revision == 6);
        });
        test("Removed checklist entries stop notifying their former owner", () =>
        {
            var bags = Bags();
            var list = new InventoryOrganizationChecklist();
            var removed = Add(list, bags);
            list.Remove(removed.Id);
            var revision = list.Revision;
            removed.Completed = true;
            Check(list.Revision == revision);
            var completed = Add(list, bags);
            completed.Completed = true;
            list.ClearCompleted();
            revision = list.Revision;
            completed.Completed = false;
            Check(list.Revision == revision && list.Entries.Count == 0);
            var cleared = Add(list, bags);
            list.Clear();
            revision = list.Revision;
            cleared.Completed = true;
            Check(list.Revision == revision && list.Entries.Count == 0);
        });
        test("Checklist local projection observes completion filtering sorting and list mutations", () =>
        {
            var bags = Bags();
            var list = new InventoryOrganizationChecklist();
            var first = Add(list, bags);
            Check(list.Add(Row(bags) with
            {
                Key = new(11)
            }, new(), bags, DateTimeOffset.UtcNow));
            var second = list.Entries.Last();
            var table = new LocalTableStateModel();
            var projection = new LocalTableProjection<InventoryOrganizationEntry>();
            IReadOnlyList<LocalTableColumn<InventoryOrganizationEntry>> Columns()
                => [new("done", x => x.Completed ? "done" : "pending",
                    (a, b) => a.Completed.CompareTo(b.Completed))];
            IReadOnlyList<InventoryOrganizationEntry> Project()
                => projection.Get(list.Entries, table, Columns, list.Revision);
            table.SetFilter("done", "pending");
            var initial = Project();
            Check(initial.Count == 2);
            for (var frame = 0; frame < 120; frame++)
                Check(ReferenceEquals(initial, Project()));
            first.Completed = true;
            Check(Project().SequenceEqual([second]));
            table.SetFilter("done", "");
            table.AcceptSortSpecs([new("done", 0, true)], true);
            Check(Project().SequenceEqual([first, second]));
            list.Remove(first.Id);
            Check(Project().SequenceEqual([second]));
            second.Completed = true;
            list.ClearCompleted();
            Check(Project().Count == 0);
        });
        test("Checklist deduplicates identity source and goal while keeping HQ separate", () =>
        {
            var bags = Bags();
            var list = new InventoryOrganizationChecklist();
            var row = Row(bags);
            var now = DateTimeOffset.UtcNow;
            Check(list.Add(row, new(), bags, now) && !list.Add(row, new(Text: "原木"), bags, now));
            Check(list.Find(Key, InventorySourceFilter.All, InventoryOptimizationRule.All) is not null
                && list.Find(Key, InventorySourceFilter.Current, InventoryOptimizationRule.All) is null);
            Check(list.Add(row with
            {
                Key = new(10, true)
            }, new(), bags, now));
            Check(list.Add(row, new(Rule: InventoryOptimizationRule.Distributed), bags, now));
            Check(list.Add(row, new(Source: InventorySourceFilter.Retainers), bags, now) && list.Entries.Count == 4);
            Check(list.Find(new(10, true), InventorySourceFilter.All, InventoryOptimizationRule.All)?.Row.Key.IsHQ == true);
            Check(list.Find(Key, InventorySourceFilter.All, InventoryOptimizationRule.Distributed)?.Row.Key == Key);
        });
        test("Checklist freezes evidence and location list without inventing positions", () =>
        {
            var bags = new[] { new StorageContainer("retainer", 1, 12999, 175, DataQuality.Stale, false, SlotPositionKind.Unknown,
                [new(0, Key, 5)]), new("retainer", 2, 12999, 175, DataQuality.Stale, false, SlotPositionKind.Unknown, [new(0, Key, 6)]) };
            var row = Row(bags);
            var locations = row.Locations.ToList();
            var list = new InventoryOrganizationChecklist();
            list.Add(row with
            {
                Locations = locations
            }, new(), bags, DateTimeOffset.UtcNow);
            locations.Clear();
            bags[0] = Bags()[0];
            var entry = list.Entries.Single();
            Check(entry.Row.Locations.Count == 2 && entry.Row.Locations.All(x => x.PositionKind == SlotPositionKind.Unknown));
            Check(entry.Row.Quantity == 11 && entry.Row.StackCount is null && entry.NeedsReview(bags, new()));
            Check(!entry.Completed);
        });
        test("Checklist accepts identical snapshots and unrelated movement outside the receiving storage", () =>
        {
            var bags = Bags();
            var entry = Add(new(), bags);
            var target = entry.Row.Consolidation!.Target;
            var outside = bags.First(x => x.Source != target?.Source || x.Owner != target?.Owner);
            var changed = bags.Select(c => Bag(c.Source, c.Owner, c.Container,
                (ReferenceEquals(c, outside) ? c.Slots.Concat([new StorageSlot(10, new ItemKey(20), 1)]) : c.Slots).ToArray())).ToArray();
            Check(!entry.NeedsReview(bags.Reverse().ToArray(), new()) && !entry.NeedsReview(changed, new()));
            Check(!entry.Completed);
        });
        test("Checklist flags target space changes and own item quantity or position changes", () =>
        {
            var bags = Bags();
            var entry = Add(new(), bags);
            var target = entry.Row.Consolidation!.Target!.Value;
            var targetChanged = bags.Select(c => c.Source == target.Source && c.Owner == target.Owner
                ? Bag(c.Source, c.Owner, c.Container, c.Slots.Concat([new StorageSlot(10, new ItemKey(20), 1)]).ToArray()) : c).ToArray();
            Check(entry.NeedsReview(targetChanged, new()));
            var moved = bags.ToArray();
            moved[0] = Bag("current", 0, 0, new(4, Key, 3), new(1, Key, 4));
            Check(entry.NeedsReview(moved, new()));
            moved[0] = Bag("current", 0, 0, new(0, Key, 4), new(1, Key, 4));
            Check(entry.NeedsReview(moved, new()) && !entry.Completed);
        });
        test("Checklist flags changed protection retain and evidence quality but ignores unrelated policy", () =>
        {
            var bags = Bags();
            var entry = Add(new(), bags);
            var data = new PersonalData();
            data.GetOrCreate(new(20)).IsProtected = true;
            data.GetOrCreate(Key).Note = "备注";
            Check(!entry.NeedsReview(bags, data));
            data.GetOrCreate(Key).RetainQuantity = 1;
            Check(entry.NeedsReview(bags, data));
            data.GetOrCreate(Key).RetainQuantity = 0;
            data.GetOrCreate(Key).IsProtected = true;
            Check(entry.NeedsReview(bags, data));
            data.GetOrCreate(Key).IsProtected = false;
            var stale = bags.ToArray();
            stale[0] = new("current", 0, 0, 35, DataQuality.Stale, true, SlotPositionKind.Display, bags[0].Slots);
            Check(entry.NeedsReview(stale, data));
        });
        test("Checklist evidence respects source scope and completion stays manual", () =>
        {
            var bags = Bags();
            var query = new InventoryOptimizationQuery(Source: InventorySourceFilter.Current);
            var row = Row(bags, query);
            var list = new InventoryOrganizationChecklist();
            list.Add(row, query, bags, DateTimeOffset.UtcNow);
            var entry = list.Entries.Single();
            Check(!entry.NeedsReview(bags.Where(c => c.Source == "current"), new()));
            Check(entry.NeedsReview([], new()) && !entry.Completed);
            entry.Completed = true;
            list.Add(Row(bags), new(), bags, DateTimeOffset.UtcNow);
            list.ClearCompleted();
            Check(list.Entries.Count == 1 && !list.Entries.Single().Completed);
            list.Remove(list.Entries[0].Id);
            Check(list.Entries.Count == 0);
            Add(list, bags);
            list.Clear();
            Check(list.Entries.Count == 0);
        });
        test("Checklist limits retained evidence to a bounded number of entries", () =>
        {
            var bags = Bags();
            var row = Row(bags);
            var list = new InventoryOrganizationChecklist();
            for (uint id = 1; id <= InventoryOrganizationChecklist.MaximumEntries; id++)
                Check(list.Add(row with
                {
                    Key = new(id)
                }, new(), bags, DateTimeOffset.UtcNow));
            try
            {
                list.Add(row with
                {
                    Key = new(999)
                }, new(), bags, DateTimeOffset.UtcNow);
            }
            catch (InvalidOperationException)
            {
                Check(list.Entries.Count == InventoryOrganizationChecklist.MaximumEntries);
                return;
            }
            throw new Exception("Unbounded checklist.");
        });
    }
}
