using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public void ResetOwnedForSession()
        {
            PersonalScopeRevision++;
            ResetOwnedSearch();
        }
        public void PauseForOwned()
        {
            updatesPaused = true;
            PauseOwnedSearch();
        }
        public void ResumeForOwned() => updatesPaused = false;
        internal BackgroundOperationCancellation InjectOwned(Task<(ItemBrowser Index, ItemBrowsePage Page)> task)
        {
            ownedCatalog = itemCatalog;
            ownedInventory = Game.Snapshot;
            ownedStorage = Storage;
            ownedTaskCancellation = new();
            var cancellation = ownedTaskCancellation;
            runningOwnedRevision = ownedRevision;
            ownedTask = task;
            ownedRequested = false;
            _ = task.ContinueWith(_ => cancellation.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return cancellation;
        }
        public bool OwnedCancellationReleased => ownedTaskCancellation is null;
        public void PumpOwned()
        {
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Tick();
                if (!OwnedBusy)
                    return;
                if (timeout.Elapsed > TimeSpan.FromSeconds(5))
                    throw new TimeoutException("Owned search did not settle.");
                Task.Delay(1).GetAwaiter().GetResult();
            } while (true);
        }
    }
}

static class OwnedSearchTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Owned search assertion failed.");
    }
    private static StorageContainer Bag(string source, int owner, uint container, params StorageSlot[] slots)
        => new(source, owner, container, 35, source == "current" ? DataQuality.Fresh : DataQuality.Stale,
            source == "current", SlotPositionKind.Display, slots);
    private static Workspace Create()
    {
        var state = new Workspace();
        state.Game.ReadCatalog = () => [new(10, "原木", "木材", true), new(20, "木材", "木材", false), new(30, "未持有20号", "", false)];
        state.Game.Snapshot = new("test", "mock", DataQuality.Fresh, new Dictionary<ItemKey, long> { [new(10)] = 5, [new(10, true)] = 1 }, true);
        state.Storage = [Bag("current", 0, 0, new(2, new ItemKey(10), 2), new(4, new ItemKey(10), 3), new(5, new ItemKey(10, true), 1)),
            Bag("retainer", 1, 10000, new(3, new ItemKey(10), 4), new(6, new ItemKey(10, true), 2)),
            Bag("retainer", 2, 10001, new(8, new ItemKey(10), 7), new(9, new ItemKey(20), 9))];
        state.LoadItemCatalog();
        state.Pump();
        return state;
    }
    private static (ItemBrowser, ItemBrowsePage) FrozenResult(Workspace state)
    {
        var index = new ItemBrowser(state.Game.ReadCatalog(), state.Game.Snapshot, [], new(), state.Storage);
        return (index, index.Query(new(Source: InventorySourceFilter.All)));
    }
    public static void Register(Action<string, Action> test)
    {
        test("Owned search observes equipment changes with unchanged bag counts and clears them on character reset", () =>
        {
            var state = Create();
            var original = state.Storage;
            var bags = state.Game.Snapshot;
            state.SearchOwnedItems("30");
            state.PumpOwned();
            Check(state.OwnedResults.Total == 0);
            state.Storage = [.. original, new("equipped", 0, 1000, 14, DataQuality.Fresh, true, SlotPositionKind.Display,
                [new(0, new(30), 1)])];
            state.PumpOwned();
            var worn = state.OwnedResults.Rows.Single();
            Check(worn.Count.Quantity == 1 && worn.Holdings.EquippedKnownQuantity == 1 && worn.Holdings.Current.Quantity == 0);
            state.OwnedSource = InventorySourceFilter.Equipped;
            state.SearchOwnedItems("");
            state.PumpOwned();
            Check(state.OwnedResults.Rows.Single().Locations.Single().Source == "equipped");
            state.Storage = [.. original, new("armory", 0, 3500, 50, DataQuality.Fresh, true, SlotPositionKind.Storage,
                [new(3, new(30), 1)])];
            state.PumpOwned();
            Check(state.OwnedResults.Total == 0 && ReferenceEquals(bags, state.Game.Snapshot));
            state.Storage = [];
            state.ResetOwnedForSession();
            state.PumpOwned();
            Check(state.OwnedResults.Total == 0 && state.OwnedSource == InventorySourceFilter.All);
        });
        test("Owned search finds saddlebag-only items keeps all sources separate and drops them on scope reset", () =>
        {
            var state = Create();
            state.Storage = state.Storage.Concat(new[] {
                Bag("saddlebag", 0, 4000, new StorageSlot(0, new ItemKey(10), 6)),
                Bag("saddlebag", 0, 4101, new StorageSlot(34, new ItemKey(30), 8)) }).ToArray();
            state.SearchOwnedItems("");
            state.PumpOwned();
            Check(state.OwnedResults.Total == 4);
            var nq = state.OwnedResults.Rows.Single(x => x.Key == new ItemKey(10));
            Check(nq.Count.Quantity == 22 && nq.Holdings.Current.Quantity == 5
                && nq.Holdings.RetainersKnownQuantity == 11 && nq.Holdings.SaddlebagKnownQuantity == 6);
            state.OwnedSource = InventorySourceFilter.Saddlebags;
            state.SearchOwnedItems();
            state.PumpOwned();
            Check(state.OwnedResults.Total == 2 && state.OwnedResults.Rows.All(x => x.Locations.All(y => y.Source == "saddlebag")));
            var only = state.OwnedResults.Rows.Single(x => x.Item.Id == 30);
            Check(only.Holdings.Current.Quantity == 0 && only.Holdings.RetainersKnownQuantity is null
                && only.Holdings.PremiumSaddlebagKnownQuantity == 8 && only.Locations.Single().Container == 4101);
            state.Storage = [];
            state.ResetOwnedForSession();
            state.PumpOwned();
            Check(state.OwnedResults.Total == 0 && state.OwnedSource == InventorySourceFilter.All);
        });
        test("Owned search returns only held identities with full current and retainer distribution", () =>
        {
            var state = Create();
            state.SearchOwnedItems("");
            state.PumpOwned();
            Check(state.OwnedResults.Total == 3 && state.OwnedResults.Rows.All(x => x.Item.Id != 30));
            var nq = state.OwnedResults.Rows.Single(x => x.Key == new ItemKey(10));
            Check(nq.Count.Quantity == 16 && nq.Holdings.Current.Quantity == 5 && nq.Holdings.RetainersKnownQuantity == 11
                && nq.Locations.Count == 4 && nq.Holdings.Retainers.Count == 2);
            var hq = state.OwnedResults.Rows.Single(x => x.Key == new ItemKey(10, true));
            Check(hq.Count.Quantity == 3 && hq.Holdings.Current.Quantity == 1 && hq.Holdings.RetainersKnownQuantity == 2);
            var onlyRetainer = state.OwnedResults.Rows.Single(x => x.Item.Id == 20);
            Check(onlyRetainer.Holdings.Current.Quantity == 0 && onlyRetainer.Holdings.RetainersKnownQuantity == 9);
        });
        test("Owned source and quality filters retain complete quantity columns and narrow locations", () =>
        {
            var state = Create();
            state.OwnedSource = InventorySourceFilter.Current;
            state.SearchOwnedItems();
            state.PumpOwned();
            Check(state.OwnedResults.Total == 2 && state.OwnedResults.Rows.All(x => x.Locations.All(y => y.Source == "current")));
            var nq = state.OwnedResults.Rows.Single(x => !x.Key.IsHQ);
            Check(nq.Count.Quantity == 5 && nq.Slots == 2 && nq.Holdings.RetainersKnownQuantity == 11);
            state.OwnedSource = InventorySourceFilter.Retainers;
            state.SearchOwnedItems();
            state.PumpOwned();
            Check(state.OwnedResults.Total == 3 && state.OwnedResults.Rows.All(x => x.Locations.All(y => y.Source == "retainer")));
            state.OwnedQuality = ItemQualityFilter.Hq;
            state.SearchOwnedItems();
            state.PumpOwned();
            Check(state.OwnedResults.Rows.Single().Key == new ItemKey(10, true) && state.OwnedResults.Rows.Single().Count.Quantity == 2);
        });
        test("Owned search covers crystals and raw positions without counting collectables or inventing current stock", () =>
        {
            var state = new Workspace();
            state.Game.ReadCatalog = () => [new(2, "火之碎晶", "水晶", false), new(99, "收藏品", "", false)];
            state.Game.Snapshot = new("test", "mock", DataQuality.Fresh, new Dictionary<ItemKey, long> { [new(2)] = 10 }, true);
            state.Storage = [new("current", 0, 2001, 18, DataQuality.Fresh, true, SlotPositionKind.Storage, [new(0, new ItemKey(2), 10)]),
                new("retainer", 1, 12001, 18, DataQuality.Stale, false, SlotPositionKind.Storage, [new(0, new ItemKey(2), 20)]),
                Bag("retainer", 1, 10000, new StorageSlot(1, new ItemKey(99), 1, true))];
            state.LoadItemCatalog();
            state.SearchOwnedItems();
            state.PumpOwned();
            Check(state.OwnedResults.Total == 1 && state.OwnedResults.Rows.Single().Locations.Count == 2
                && state.OwnedResults.Rows.Single().Locations.All(x => x.PositionKind == SlotPositionKind.Storage));
            state.Game.Snapshot = new("test", "mock", DataQuality.Unavailable);
            state.Storage = state.Storage.Where(x => x.Source == "retainer").ToArray();
            state.PumpOwned();
            Check(state.OwnedResults.Rows.Single().Holdings.Current.Quantity is null
                && state.OwnedResults.Rows.Single().Holdings.RetainersKnownQuantity == 20);
        });
        test("Owned regex numeric and invalid-query recovery remain independent of other searches", () =>
        {
            var state = Create();
            state.Query = "主页面草稿";
            state.BrowseTag = "保留";
            state.SearchQuickItems("30");
            state.PumpQuick();
            state.SearchOwnedItems("^(原木|木材)$");
            state.PumpOwned();
            Check(state.OwnedResults.Total == 3);
            state.SearchOwnedItems("20");
            state.PumpOwned();
            Check(state.OwnedResults.Rows.Single().Item.Id == 20);
            Check(state.Query == "主页面草稿" && state.BrowseTag == "保留" && state.QuickQuery == "30"
                && state.QuickResults.Rows.Single().Item.Id == 30 && state.Selected is null);
            state.SearchOwnedItems("[broken");
            state.PumpOwned();
            Check(state.OwnedError == "search.invalidRegex" && state.OwnedResults.Total == 0);
            state.SearchOwnedItems("10");
            state.PumpOwned();
            Check(state.OwnedError is null && state.OwnedResults.Total == 2);
        });
        test("Owned search observes slot-only moves and rejects results from removed retainer cache", () =>
        {
            var state = Create();
            state.OwnedSource = InventorySourceFilter.Retainers;
            state.SearchOwnedItems("20");
            state.PumpOwned();
            Check(state.OwnedResults.Rows.Single().Locations.Single().Slot == 9);
            state.Storage = [Bag("retainer", 2, 10001, new StorageSlot(19, new ItemKey(20), 9))];
            state.PumpOwned();
            Check(state.OwnedResults.Rows.Single().Locations.Single().Slot == 19);
            var frozen = FrozenResult(state);
            var late = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            state.InjectOwned(late.Task);
            state.Storage = [];
            state.Tick();
            late.SetResult(frozen);
            state.PumpOwned();
            Check(state.OwnedResults.Total == 0 && state.Trace.Events.Contains("items.owned.discard"));
        });
        test("Owned session reset clears filters and late results cannot restore another character inventory", () =>
        {
            var state = Create();
            state.SearchOwnedItems("20");
            state.PumpOwned();
            var frozen = FrozenResult(state);
            var late = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            var cancellation = state.InjectOwned(late.Task);
            state.OwnedSource = InventorySourceFilter.Retainers;
            state.OwnedQuality = ItemQualityFilter.Hq;
            state.Storage = [];
            state.Game.Snapshot = new("test", "mock", DataQuality.Unavailable);
            state.ResetOwnedForSession();
            Check(cancellation.IsCancellationRequested);
            Check(state.OwnedResults.Total == 0 && state.OwnedQuery == "" && state.OwnedSource == InventorySourceFilter.All && state.OwnedQuality == ItemQualityFilter.Any);
            late.SetResult(frozen);
            state.PumpOwned();
            Check(state.OwnedCancellationReleased && state.OwnedResults.Total == 0 && state.Trace.Events.Contains("items.owned.discard"));
        });
        test("Closed owned window rejects late success and does not auto-query until reopened", () =>
        {
            var state = Create();
            state.SearchOwnedItems("20");
            state.PumpOwned();
            var frozen = FrozenResult(state);
            var late = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            var cancellation = state.InjectOwned(late.Task);
            state.CloseOwnedSearch();
            Check(cancellation.IsCancellationRequested);
            state.Storage = [];
            late.SetResult(frozen);
            state.Tick();
            Check(state.OwnedCancellationReleased);
            Check(!state.OwnedBusy && state.OwnedResults.Total == 0 && state.OwnedQuery == "20");
            state.Storage = [Bag("retainer", 1, 10000, new StorageSlot(1, new ItemKey(20), 4))];
            state.Tick();
            Check(!state.OwnedBusy && state.OwnedResults.Total == 0);
            state.SearchOwnedItems();
            state.PumpOwned();
            Check(state.OwnedResults.Rows.Single().Count.Quantity == 4);
        });
        test("Late owned failure is observed without overriding a new query or session", () =>
        {
            var state = Create();
            state.SearchOwnedItems("10");
            state.PumpOwned();
            var late = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            var cancellation = state.InjectOwned(late.Task);
            state.ResetOwnedForSession();
            Check(cancellation.IsCancellationRequested);
            state.SearchOwnedItems("20");
            late.SetException(new IOException("old task"));
            state.PumpOwned();
            Check(state.OwnedCancellationReleased && state.OwnedError is null && state.OwnedResults.Rows.Single().Item.Id == 20 && state.Trace.Events.Contains("items.owned.discardedFailure"));
        });
        test("Owned ID lookup works without catalog metadata and restores names when metadata recovers", () =>
        {
            var state = new Workspace { Storage = [Bag("retainer", 1, 10000, new StorageSlot(1, new ItemKey(20, true), 4))] };
            state.Game.ReadCatalog = () => throw new IOException("catalog unavailable");
            state.LoadItemCatalog();
            state.SearchOwnedItems("20");
            state.PumpOwned();
            Check(state.ItemCatalogFailed && state.OwnedError is null && state.OwnedResults.Rows.Single().Item.Name == "#20"
                && state.OwnedResults.Rows.Single().Key.IsHQ);
            state.Game.ReadCatalog = () => [new(20, "木材", "", true)];
            state.LoadItemCatalog();
            state.Pump();
            state.PumpOwned();
            Check(!state.ItemCatalogFailed && state.OwnedResults.Rows.Single().Item.Name == "木材");
        });
        test("Owned pause clears cached rows and only explicit recovery accepts new results", () =>
        {
            var state = Create();
            state.SearchOwnedItems("10");
            state.PumpOwned();
            var frozen = FrozenResult(state);
            var late = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            var cancellation = state.InjectOwned(late.Task);
            state.PauseForOwned();
            Check(cancellation.IsCancellationRequested);
            state.SearchOwnedItems("20");
            late.SetResult(frozen);
            state.Tick();
            Check(!state.OwnedBusy && state.OwnedError == "quick.paused" && state.OwnedResults.Total == 0);
            Check(state.OwnedCancellationReleased);
            state.ResumeForOwned();
            state.SearchOwnedItems();
            state.PumpOwned();
            Check(state.OwnedError is null && state.OwnedResults.Rows.Single().Item.Id == 20 && state.Trace.Events.Contains("items.owned.discard"));
        });
        test("Owned pagination clamps after filtering and cache removal without inventing zero stock", () =>
        {
            var state = new Workspace();
            state.Game.ReadCatalog = () => Enumerable.Range(1, 45).Select(i => new CatalogItem((uint)i, "物品" + i.ToString("D2"), "", false)).ToArray();
            state.Storage = [new("retainer", 1, 10000, 175, DataQuality.Stale, false, SlotPositionKind.Storage,
                Enumerable.Range(1, 45).Select(i => new StorageSlot(i - 1, new ItemKey((uint)i), 1)))];
            state.LoadItemCatalog();
            state.SearchOwnedItems();
            state.PumpOwned();
            Check(state.OwnedResults.Total == 45 && state.OwnedResults.PageCount == 3 && state.OwnedResults.Rows.Count == 20);
            state.OwnedPage = 2;
            state.SearchOwnedItems(resetPage: false);
            state.PumpOwned();
            Check(state.OwnedResults.Rows.Count == 5);
            state.SearchOwnedItems("^物品01$", resetPage: false);
            state.PumpOwned();
            Check(state.OwnedPage == 0 && state.OwnedResults.Rows.Single().Holdings.Current.Quantity == 0
                && state.OwnedResults.Rows.Single().Holdings.RetainersKnownQuantity == 1);
            state.Storage = [];
            state.PumpOwned();
            Check(state.OwnedResults.Total == 0);
        });
    }
}
