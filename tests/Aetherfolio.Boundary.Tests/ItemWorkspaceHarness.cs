using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

// 只替换游戏服务与日志，直接编译产品的Workspace.Items.cs，验证真实后台接收边界。
namespace Aetherfolio.Game
{
    public sealed record ItemFact(uint Id, string Name, string Category, bool CanHq, uint IconId = 0, ItemDefinition? Definition = null);
    public sealed record InventoryLocation(ItemKey Item);
    public sealed partial class LocalGameData
    {
        public InventorySnapshot Snapshot { get; set; } = new("test", "mock", DataQuality.Fresh, new Dictionary<ItemKey, long> { [new(10)] = 5 }, true);
        public IReadOnlyList<InventoryLocation> Locations { get; set; } = [new(new(10))];
        public Func<IReadOnlyList<CatalogItem>> ReadCatalog { get; set; } = () => [new(10, "原木", "木材", true), new(20, "木材", "木材", false)];
        public CabinetObservation CabinetObservation { get; } = new();
        public Func<uint, string?> Description { get; set; } = _ => null;
        public string? ReadItemDescription(uint id) => Description(id);
        public IReadOnlyList<CatalogItem> ReadItemCatalog(CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            return ReadCatalog();
        }
        public bool IsCompatible { get; set; } = true;
        public bool NativeStructuresCompatible { get; set; } = true;
        public bool IsNativeCompatible => IsCompatible && NativeStructuresCompatible;
        public bool IsNativeGatheringProgressCompatible => IsCompatible;
        public void Clear(string reason)
        {
            Snapshot = new("test", "mock", DataQuality.Unavailable);
            Locations = [];
        }
        public void RestoreInventory(CharacterInventorySample sample)
        {
            Snapshot = sample.HistoricalCounts();
            Locations = sample.Containers.SelectMany(x => x.Locations).Select(x => new InventoryLocation(x.Item)).ToArray();
        }
        public ItemFact? FindItem(uint id) => ReadCatalog().FirstOrDefault(x => x.Id == id) is { } item
            ? new(item.Id, item.Name, item.Category, item.CanHq) : null;
    }
}

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        private bool disposed, updatesPaused;
        private readonly BackgroundWorkScope background = new();
        private readonly CharacterSessionTracker session = new();
        private CharacterDataPartition partitions = null!;
        private readonly InventoryRefreshGate inventoryRefresh = new();
        private bool rebuildPlanAfterRefresh;
        private IReadOnlyList<StorageContainer>? observedCurrentStorage, observedRetainerStorage, observedSaddlebagStorage;
        public object? Plan
        {
            get; private set;
        }
        public CharacterInventorySource CharacterInventory { get; private set; } = null!;
        public RetainerInventorySource RetainerInventory { get; private set; } = null!;
        public SaddlebagInventorySource SaddlebagInventory { get; private set; } = null!;
        public int CacheRefreshRequests
        {
            get; private set;
        }
        public bool CacheDerivedStateCleared => !rebuildPlanAfterRefresh && observedCurrentStorage is null
            && observedRetainerStorage is null && observedSaddlebagStorage is null;
        public void RequestRefresh()
        {
            updatesPaused = false;
            CacheRefreshRequests++;
        }
        public void ConfigureCacheMaintenance(string root, bool includeRetainerDetails = false)
        {
            partitions = new(root);
            CharacterInventory = new(new(), partitions);
            RetainerInventory = includeRetainerDetails
                ? new(new(), partitions, _ => null, _ => null, (_, _) => [], _ => null, _ => null)
                : new(new(), partitions, _ => null, _ => null, (_, _) => []);
            SaddlebagInventory = new(new(), partitions, (_, _) => null);
            SwitchCacheMaintenanceScope(1);
        }
        public void SwitchCacheMaintenanceScope(ulong owner)
        {
            if (session.Observe(owner != 0, owner != 0, owner))
                ResetInventoryExport();
            Game.Clear("test.scope");
            var inventoryOwner = cacheResetTask is not null && cacheResetRunningOwner == owner ? 0 : owner;
            CharacterInventory.SwitchScope(inventoryOwner);
            RetainerInventory.SwitchScope(inventoryOwner);
            SaddlebagInventory.SwitchScope(inventoryOwner);
            if (CharacterInventory.Sample is { } cached)
                Game.RestoreInventory(cached);
            Storage = RetainerInventory.Containers.Concat(SaddlebagInventory.Containers).Concat(CharacterInventory.Sample?.Present() ?? []).ToArray();
        }
        public bool TickCacheMaintenance(ulong owner) => UpdateInventoryCacheReset(owner);
        public void SetInventoryExportDirectory(Func<string> resolve) => downloadsDirectory = resolve;
        public void TickInventoryExport() => UpdateInventoryExport();
        public void DisposeCacheMaintenance()
        {
            DisposeInventoryExport();
            CharacterInventory.Dispose();
            RetainerInventory.Dispose();
            SaddlebagInventory.Dispose();
            background.Stop(TimeSpan.FromSeconds(2));
        }
        public long PersonalScopeRevision
        {
            get; set;
        }
        public string? NoticeKey
        {
            get; set;
        }
        public List<ItemKey> PrintedLinks { get; } = [];
        public bool ThrowOnPrint
        {
            get; set;
        }
        public Workspace()
        {
            achievementCounterWriter = new(new DiagnosticTrace(), "achievements.cache");
            session.Observe(true, true, 1);
            // 大多数边界用例模拟已经打开的物品页；真实工作区默认不激活浏览。
            SetItemBrowserActive(true);
            relatedRecipeLookup = new(background, (ids, token) =>
            {
                token.ThrowIfCancellationRequested();
                return ids.ToDictionary(id => id, _ => 1);
            }, _ => FailureCount++);
            printItemLink = item =>
{
    if (ThrowOnPrint)
        throw new IOException("test sink failure");
    PrintedLinks.Add(item);
};
        }
        public int RecipeSearchNameCatalogRevisionForTests => recipeSearchNamesForCatalogRevision;
        public void TickLinks() => PrintRequestedItemLink();
        public void LogoutForLinks() => session.Observe(false, false, 0);
        public void StopForLinks(bool dispose)
        {
            disposed = dispose;
            updatesPaused = !dispose;
        }
        public Aetherfolio.Game.LocalGameData Game { get; } = new();
        public PersonalData Personal { get; private set; } = new();
        public ItemKnowledgeIndex? Knowledge
        {
            get; set;
        }
        public bool KnowledgeFailed
        {
            get; set;
        }
        public bool KnowledgeBusy
        {
            get; set;
        }
        public int KnowledgeRequests
        {
            get; private set;
        }
        public void LoadKnowledge() => KnowledgeRequests++;
        public void RetryKnowledge()
        {
            Knowledge = null;
            KnowledgeFailed = false;
            KnowledgeBusy = false;
            KnowledgeRequests++;
        }
        public IReadOnlyList<StorageContainer> Storage { get; set; } = [];
        public string Query
        {
            get => ItemPage.Query; set => ItemPage.Query = value;
        }
        public TestTrace Trace { get; } = new();
        public ItemKey? Selected => SelectedItem is null ? null : SelectedKey;
        public Aetherfolio.Game.ItemFact? SelectedItem => ItemInformation.Item;
        public bool SelectedHq => ItemInformation.Hq;
        public ItemKey SelectedKey => ItemInformation.Key;
        public PendingItemInformation? PendingItemSelection => ItemInformation.Pending;
        public string Tags
        {
            get => ItemInformation.Tags; set => ItemInformation.Tags = value;
        }
        public string Note
        {
            get => ItemInformation.Note; set => ItemInformation.Note = value;
        }
        public bool Protected
        {
            get => ItemInformation.Protected; set => ItemInformation.Protected = value;
        }
        public bool PolicyInputValid
        {
            get => ItemInformation.InputValid; set => ItemInformation.InputValid = value;
        }
        public long Retain
        {
            get => ItemInformation.Retain; set => ItemInformation.Retain = value;
        }
        public void SelectPolicyItem(Aetherfolio.Game.ItemFact item, bool hq)
        {
            ItemInformation.Request(item, hq, ItemInformationNavigation.Entry, false);
            ItemInformation.LoadPolicy(Personal);
        }
        public int FailureCount
        {
            get; private set;
        }
        private void Fail(string operation, Exception exception) => FailureCount++;
        public void Tick()
        {
            UpdateItemBrowser();
            UpdateItemNames();
            UpdateQuickSearch();
            UpdateOwnedSearch();
            UpdateInventoryOptimization();
        }
        public void ResetQuickForSession() => ResetQuickSearch();
        public void PauseForQuick()
        {
            updatesPaused = true;
            PauseQuickSearch();
        }
        public void ResumeForQuick() => updatesPaused = false;
        internal BackgroundOperationCancellation InjectQuick(Task<(ItemBrowser Index, ItemBrowsePage Page)> task)
        {
            quickCatalog = itemCatalog;
            runningQuickRevision = quickRevision;
            quickTaskCancellation = new();
            var cancellation = quickTaskCancellation;
            quickTask = task;
            quickRequested = false;
            _ = task.ContinueWith(_ => cancellation.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return cancellation;
        }
        public bool QuickCancellationReleased => quickTaskCancellation is null;
        public void PumpQuick()
        {
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Tick();
                if (!QuickBusy)
                    return;
                if (timeout.Elapsed > TimeSpan.FromSeconds(5))
                    throw new TimeoutException("Quick search did not settle.");
                Task.Delay(1).GetAwaiter().GetResult();
            } while (true);
        }
        public void Pause() => PauseItemBrowser();
        public void InjectBrowse(Task<(ItemBrowser Index, ItemBrowsePage Page)> task)
        {
            observedInventory = Game.Snapshot;
            observedPersonal = Personal;
            observedStorage = Storage;
            BrowseItems();
            runningBrowseRevision = browseRevision;
            itemBrowseTask = task;
            browseRequested = false;
        }
        internal BackgroundOperationCancellation InjectCancellableBrowse(Task<(ItemBrowser Index, ItemBrowsePage Page)> task)
        {
            InjectBrowse(task);
            var cancellation = itemBrowseCancellation = new();
            _ = task.ContinueWith(_ => cancellation.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return cancellation;
        }
        public bool ItemBrowserRetainsDerivedInputs => itemIndex is not null || observedInventory is not null
            || observedPersonal is not null || observedStorage is not null || ItemResults.Rows.Count > 0;
        public void InjectCatalog(Task<IReadOnlyList<CatalogItem>> task) => itemCatalogTask = task;
        public void Pump()
        {
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Tick();
                if (!ItemsBusy)
                    return;
                if (timeout.Elapsed > TimeSpan.FromSeconds(5))
                    throw new TimeoutException("Item workspace test did not settle.");
                Task.Delay(1).GetAwaiter().GetResult();
            } while (true);
        }
    }
    public sealed class TestTrace
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Events { get; } = new();
        public System.Collections.Concurrent.ConcurrentQueue<string> Details { get; } = new();
        public void Event(string operation, string details = "")
        {
            Events.Enqueue(operation);
            Details.Enqueue(details);
        }
        public void Fault(string operation, Exception ex) => Events.Enqueue(operation);
        public void Fault(string operation, Exception ex, string details)
        {
            Events.Enqueue(operation);
            Details.Enqueue(details);
        }
        public TestOperation Start(string operation, string details = "") => new(this, operation);
        public sealed class TestOperation(TestTrace trace, string operation) : IDisposable
        {
            public void Success(string details = "")
            {
            }
            public void Fail(Exception ex)
            {
                trace.Fault(operation, ex);
            }
            public void Fail(Exception ex, string details)
            {
                trace.Fault(operation, ex, details);
            }
            public void Dispose()
            {
            }
        }
    }
}

static class ItemWorkspaceTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item workspace boundary assertion failed.");
    }
    private static (ItemBrowser, ItemBrowsePage) OldResult(Aetherfolio.Infrastructure.Workspace state)
    {
        var index = new ItemBrowser([new(10, "旧物品", "", false)], state.Game.Snapshot, [new(new(10), 1)], state.Personal);
        return (index, index.Query(new()));
    }
    public static void Register(Action<string, Action> test)
    {
        test("Live armoire filters reject a late result on close without changing the inventory or catalog", () =>
        {
            var state = new Workspace();
            state.Game.ReadCatalog = () => [
                new(10, "one", "", false) { Cabinet = new(0, "gear") },
                new(20, "two", "", false) { Cabinet = new(1200, "gear") },
                new(30, "three", "", false) { Cabinet = CabinetEntry.NotApplicable },
                new(40, "four", "", false)];
            state.Navigate(WorkspacePage.Catalog);
            state.BrowseQuality = ItemQualityFilter.Nq;
            state.SearchOptions = new(Cabinet: CabinetFilter.Missing);
            state.LoadItemCatalog();
            state.Pump();
            var catalog = state.ItemCatalog;
            var snapshot = state.Game.Snapshot;
            Check(state.ItemResults.Rows.Count == 0);
            var at = DateTimeOffset.UtcNow;
            var scope = System.Collections.Frozen.FrozenSet.ToFrozenSet(new uint[] { 0, 1200 });
            state.Game.CabinetObservation.Observe(1, scope, [1200], at);
            state.Game.CabinetObservation.Observe(1, scope, [1200], at.AddSeconds(1));
            state.Pump();
            Check(state.ItemResults.Rows.Single().Key.ItemId == 10);
            var pending = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            state.InjectCancellableBrowse(pending.Task);
            state.Game.CabinetObservation.Suspend();
            pending.SetResult(OldResult(state));
            state.Pump();
            Check(state.ItemResults.Total == 0 && state.Trace.Events.Contains("items.browse.discard"));
            state.SearchOptions = new(Cabinet: CabinetFilter.Unverified);
            state.BrowseItems();
            state.Pump();
            Check(state.ItemResults.Total == 2 && ReferenceEquals(catalog, state.ItemCatalog)
                && ReferenceEquals(snapshot, state.Game.Snapshot));
        });
        test("Inactive item page releases derived inputs stops reacting to inventory and restores conditions on reopen", () =>
        {
            var state = new Workspace();
            state.Navigate(WorkspacePage.Catalog);
            state.Query = "20";
            state.BrowseQuality = ItemQualityFilter.Nq;
            state.LoadItemCatalog();
            state.Pump();
            Check(state.ItemResults.Rows.Single().Key.ItemId == 20 && state.ItemBrowserRetainsDerivedInputs);
            var catalog = state.ItemCatalog;
            state.SetItemBrowserActive(false);
            Check(!state.ItemsBusy && !state.ItemBrowserRetainsDerivedInputs && state.Query == "20"
                && state.BrowseQuality == ItemQualityFilter.Nq && ReferenceEquals(catalog, state.ItemCatalog));
            for (var index = 0; index < 5; index++)
            {
                state.Game.Snapshot = new("test", "mock", DataQuality.Fresh,
                    new Dictionary<ItemKey, long> { [new(20)] = index + 1 }, true);
                state.Storage = [];
                state.Tick();
                Check(!state.ItemsBusy && !state.ItemBrowserRetainsDerivedInputs && state.ItemResults.Rows.Count == 0);
            }
            state.SetItemBrowserActive(true);
            state.Pump();
            Check(state.Query == "20" && state.ItemResults.Rows.Single().Holdings.Current.Quantity == 5
                && ReferenceEquals(catalog, state.ItemCatalog));
        });
        test("Closing an item page cancels its request rejects late rows and allows reopening before completion", () =>
        {
            foreach (var reopenBeforeReply in new[] { false, true })
            {
                var state = new Workspace();
                state.Navigate(WorkspacePage.Catalog);
                state.Query = "20";
                state.LoadItemCatalog();
                state.Pump();
                var pending = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
                var cancellation = state.InjectCancellableBrowse(pending.Task);
                state.SetItemBrowserActive(false);
                Check(cancellation.IsCancellationRequested && !state.ItemBrowserRetainsDerivedInputs);
                if (reopenBeforeReply)
                    state.SetItemBrowserActive(true);
                pending.SetResult(OldResult(state));
                state.Tick();
                Check(state.ItemResults.Rows.All(x => x.Item.Name != "旧物品")
                    && state.Trace.Events.Contains("items.browse.discard"));
                if (!reopenBeforeReply)
                    state.SetItemBrowserActive(true);
                state.Pump();
                Check(state.ItemResults.Rows.Single().Key.ItemId == 20);
            }
        });
        test("Independent searches and optimization categories remain available while main item browsing is inactive", () =>
        {
            var state = new Workspace();
            state.SetItemBrowserActive(false);
            var category = new GameItemCategory(1, "木材", 1, 1, 1, "材料");
            state.Game.ReadCatalog = () => [new(10, "原木", "木材", false) { NativeCategory = category }];
            state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display,
                [new(0, new ItemKey(10), 5)])];
            state.LoadItemCatalog();
            state.SearchQuickItems("原木");
            state.PumpQuick();
            Check(state.QuickResults.Rows.Single().Key.ItemId == 10 && !state.ItemBrowserRetainsDerivedInputs);
            Check(state.NativeItemCategories.Single() == category);
            state.SearchOwnedItems("原木");
            state.PumpOwned();
            Check(state.OwnedResults.Rows.Single().Key.ItemId == 10 && !state.ItemBrowserRetainsDerivedInputs);
        });
        test("Catalog starts owned only across storage sources and a search expands to unowned items", () =>
        {
            var state = new Workspace();
            state.Navigate(WorkspacePage.Catalog);
            state.ResetItemFilters();
            state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display,
                [new(0, new ItemKey(10), 5)])];
            state.LoadItemCatalog();
            state.Pump();
            Check(state.CatalogOwnedOnly.Value && state.BrowseSource == InventorySourceFilter.All);
            Check(state.ItemResults.Rows.Single().Key == new ItemKey(10));
            state.Query = "^木材$";
            state.SubmitItemSearch();
            state.Pump();
            Check(!state.CatalogOwnedOnly.Value && state.ItemResults.Rows.Single().Key == new ItemKey(20));
            state.SetCatalogOwnedOnly(true);
            state.Pump();
            Check(state.CatalogOwnedOnly.Value && state.ItemResults.Total == 0);
            state.SubmitItemSearch();
            state.Pump();
            Check(!state.CatalogOwnedOnly.Value && state.ItemResults.Rows.Single().Key == new ItemKey(20));
        });
        test("Manual owned scope survives refresh paging and sorting while a changed filter expands it", () =>
        {
            var state = new Workspace();
            state.Navigate(WorkspacePage.Catalog);
            state.BrowseSource = InventorySourceFilter.All;
            state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display,
                [new(0, new ItemKey(10), 5)])];
            state.LoadItemCatalog();
            state.Query = "原木";
            state.SubmitItemSearch();
            state.Pump();
            state.SetCatalogOwnedOnly(true);
            state.Pump();
            state.Storage = state.Storage.ToArray();
            state.Pump();
            Check(state.CatalogOwnedOnly.Value && state.ItemResults.Total == 1);
            state.BrowsePage = 100;
            state.BrowseItems(false);
            state.Pump();
            Check(state.CatalogOwnedOnly.Value);
            state.BrowseSort = ItemBrowseSort.Name;
            state.BrowseReverse = true;
            state.BrowseItems();
            state.Pump();
            Check(state.CatalogOwnedOnly.Value && state.ItemResults.Rows.Single().Key == new ItemKey(10));
            state.BrowseCategory = "木材";
            state.BrowseItems();
            state.Pump();
            Check(!state.CatalogOwnedOnly.Value);
            state.SetCatalogOwnedOnly(true);
            state.ResetItemFilters();
            state.Pump();
            Check(state.CatalogOwnedOnly.Value && state.Query == "" && state.BrowseSource == InventorySourceFilter.All);
        });
        test("Main and quick searches use regex by default and numeric input remains an exact ID", () =>
        {
            var state = new Workspace();
            state.Navigate(WorkspacePage.Catalog);
            state.BrowseQuality = ItemQualityFilter.Nq;
            state.Query = "^(原木|木材)$";
            Check(state.BrowseRegex);
            state.Game.ReadCatalog = () => [new(10, "原木", "材料", true), new(20, "木材", "材料", false),
                new(210, "家具20号", "家具", false)];
            state.LoadItemCatalog();
            state.Pump();
            Check(state.ItemResults.Rows.Select(x => x.Key.ItemId).SequenceEqual([10U, 20U]));
            state.SearchQuickItems("^(原木|木材)$");
            state.PumpQuick();
            Check(state.QuickResults.Rows.Select(x => x.Key.ItemId).SequenceEqual([10U, 20U]));
            state.Query = "20";
            state.BrowseItems();
            state.Pump();
            Check(state.ItemResults.Rows.Single().Key.ItemId == 20);
            state.SearchQuickItems("20");
            state.PumpQuick();
            Check(state.QuickResults.Rows.Single().Key.ItemId == 20);
            state.BrowseRegex = false;
            state.ResetItemFilters();
            Check(state.BrowseRegex);
        });
        test("Retainer cache refresh rebuilds holdings and rejects late results after cache removal", () =>
        {
            var state = new Workspace();
            state.Navigate(WorkspacePage.Catalog);
            state.Query = "20";
            state.Storage = [new("retainer", 1, 10000, 35, DataQuality.Stale, false, SlotPositionKind.Display,
                [new(3, new ItemKey(20), 7)])];
            state.LoadItemCatalog();
            state.Pump();
            var row = state.ItemResults.Rows.Single();
            Check(row.Holdings.Current.Quantity == 0 && row.Holdings.RetainersKnownQuantity == 7);
            var oldIndex = new ItemBrowser(state.Game.ReadCatalog(), state.Game.Snapshot, [], state.Personal, state.Storage);
            var oldPage = oldIndex.Query(state.CurrentItemQuery());
            var pending = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            state.InjectBrowse(pending.Task);
            state.Storage = [];
            state.Tick();
            pending.SetResult((oldIndex, oldPage));
            state.Pump();
            Check(state.Trace.Events.Contains("items.browse.discard"));
            Check(state.ItemResults.Rows.Single().Holdings.RetainersKnownQuantity is null);
        });
        test("Quick command searches raw text independently of main filters policies and selection", () =>
        {
            var state = new Workspace { Query = "主页面草稿", BrowseTag = "保留", BrowseSource = InventorySourceFilter.Retainers };
            state.LoadItemCatalog();
            state.Pump();
            state.SearchQuickItems("10");
            state.PumpQuick();
            Check(state.QuickResults.Rows.Single().Item.Name == "原木" && !state.QuickResults.Rows.Single().Key.IsHQ);
            Check(state.Query == "主页面草稿" && state.BrowseTag == "保留" && state.BrowseSource == InventorySourceFilter.Retainers && state.Selected is null);
            state.Game.ReadCatalog = () => [new(30, "item 特别", "", false)];
            state.LoadItemCatalog();
            state.Pump();
            state.SearchQuickItems("item 特别");
            state.PumpQuick();
            Check(state.QuickResults.Rows.Single().Item.Id == 30);
        });
        test("Quick search rejects late results from older queries and session reset", () =>
        {
            var state = new Workspace();
            state.LoadItemCatalog();
            state.Pump();
            state.SearchQuickItems("10");
            var old = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            var cancellation = state.InjectQuick(old.Task);
            state.SearchQuickItems("20");
            Check(cancellation.IsCancellationRequested);
            old.SetResult(OldResult(state));
            state.PumpQuick();
            Check(state.QuickCancellationReleased);
            Check(state.QuickResults.Rows.Single().Item.Id == 20 && state.Trace.Events.Contains("items.quick.discard"));
            var sessionOld = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            var sessionCancellation = state.InjectQuick(sessionOld.Task);
            state.ResetQuickForSession();
            Check(sessionCancellation.IsCancellationRequested);
            sessionOld.SetResult(OldResult(state));
            state.PumpQuick();
            Check(state.QuickCancellationReleased);
            Check(state.QuickResults.Total == 0 && state.QuickQuery.Length == 0);
        });
        test("Quick search syntax error is local and corrected input recovers", () =>
        {
            var state = new Workspace();
            state.LoadItemCatalog();
            state.Pump();
            state.SearchQuickItems("[broken");
            state.PumpQuick();
            Check(state.QuickError == "search.invalidRegex" && state.FailureCount == 0 && !state.ItemBrowseFailed);
            state.SearchQuickItems("20");
            state.PumpQuick();
            Check(state.QuickError is null && state.QuickResults.Rows.Single().Item.Id == 20);
        });
        test("Quick search waits for shared catalog and recovers from catalog failure", () =>
        {
            var state = new Workspace();
            var catalog = new TaskCompletionSource<IReadOnlyList<CatalogItem>>();
            state.InjectCatalog(catalog.Task);
            state.SearchQuickItems("10");
            state.Tick();
            Check(state.QuickBusy);
            catalog.SetException(new IOException("test read failure"));
            state.PumpQuick();
            Check(state.QuickError == "browse.catalogFailed");
            state.LoadItemCatalog();
            state.SearchQuickItems();
            state.PumpQuick();
            Check(state.QuickError is null && state.QuickResults.Rows.Single().Item.Name == "原木");
        });
        test("Inventory churn does not clear quick results or rebuild its static index", () =>
        {
            var state = new Workspace();
            state.LoadItemCatalog();
            state.Pump();
            state.SearchQuickItems("10");
            state.PumpQuick();
            var result = state.QuickResults;
            var revision = state.QuickResultsRevision;
            state.Game.Snapshot = new("test", "mock", DataQuality.Stale);
            state.Pump();
            Check(ReferenceEquals(result, state.QuickResults) && revision == state.QuickResultsRevision && !state.QuickBusy);
        });
        test("Quick pagination is independent and same text can be retried after late failure", () =>
        {
            var state = new Workspace { BrowsePage = 2 };
            state.Game.ReadCatalog = () => Enumerable.Range(1, 45).Select(i => new CatalogItem((uint)i, "目录" + i, "", true)).ToArray();
            state.LoadItemCatalog();
            state.Pump();
            state.SearchQuickItems("");
            state.PumpQuick();
            Check(state.QuickResults.Total == 45 && state.QuickResults.PageCount == 3);
            state.QuickPage = 2;
            state.SearchQuickItems(resetPage: false);
            state.PumpQuick();
            Check(state.QuickResults.Rows.Count == 5 && state.QuickResults.Rows.First().Item.Id == 41);
            var old = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            state.InjectQuick(old.Task);
            state.SearchQuickItems("1");
            old.SetException(new IOException("late"));
            state.PumpQuick();
            Check(state.QuickError is null && state.QuickResults.Rows.Single().Item.Id == 1);
        });
        test("Paused quick search reports recovery without hanging or accepting an old result", () =>
        {
            var state = new Workspace();
            state.LoadItemCatalog();
            state.Pump();
            state.SearchQuickItems("10");
            var old = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            var cancellation = state.InjectQuick(old.Task);
            state.PauseForQuick();
            Check(cancellation.IsCancellationRequested);
            Check(!state.QuickBusy && state.QuickResults.Total == 0 && state.QuickError == "quick.paused");
            state.SearchQuickItems("20");
            state.Tick();
            Check(!state.QuickBusy && state.QuickError == "quick.paused");
            old.SetResult(OldResult(state));
            state.Tick();
            Check(state.QuickResults.Total == 0 && state.QuickCancellationReleased);
            state.ResumeForQuick();
            state.SearchQuickItems();
            state.PumpQuick();
            Check(state.QuickError is null && state.QuickResults.Rows.Single().Item.Id == 20
                && state.Trace.Events.Contains("items.quick.discard"));
        });
        test("Invalid Item Search query stays in browser and a corrected query recovers", () =>
        {
            var state = new Workspace { Query = "[broken" };
            state.Search();
            state.Pump();
            Check(state.ItemBrowseFailed && state.ItemQueryError == "search.invalidRegex" && state.FailureCount == 0);
            state.Query = "10";
            state.BrowseItems();
            state.Pump();
            Check(!state.ItemBrowseFailed && state.ItemQueryError is null && state.ItemResults.Total == 1);
        });
        test("CLI search resets native and static filters before matching an identity", () =>
        {
            var state = new Workspace
            {
                Query = "10",
                BrowseCategoryGroup = 6,
                BrowseRegex = false,
                SearchOptions = new(MinLevel: 99, Equippable: true, Tradable: false)
            };
            state.Search();
            state.Pump();
            Check(state.BrowseCategoryGroup is null && state.BrowseRegex
                && state.SearchOptions == new ItemSearchOptions() && state.Selected == new ItemKey(10));
        });
        test("Late source result cannot restore retainer cache after logout", () =>
        {
            var state = new Workspace();
            state.Storage = [new("retainer", 1, 10000, 35, DataQuality.Stale, false, SlotPositionKind.Display, [new(8, new ItemKey(10), 9)])];
            state.BrowseSource = InventorySourceFilter.Retainers;
            var old = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            var index = new ItemBrowser([], state.Game.Snapshot, [], state.Personal, state.Storage);
            state.InjectBrowse(old.Task);
            state.Storage = [];
            state.Tick();
            old.SetResult((index, index.Query(new(Source: InventorySourceFilter.Retainers))));
            state.Pump();
            Check(state.ItemResults.Total == 0 && state.Trace.Events.Contains("items.browse.discard"));
        });
        test("Slot-only change invalidates browser even when total inventory is identical", () =>
        {
            var state = new Workspace();
            state.BrowseSource = InventorySourceFilter.Retainers;
            state.Storage = [new("retainer", 1, 10000, 35, DataQuality.Stale, false, SlotPositionKind.Display, [new(2, new ItemKey(10), 5)])];
            state.Pump();
            Check(state.ItemResults.Rows.Single().Locations.Single().Slot == 2);
            state.Storage = [new("retainer", 1, 10000, 35, DataQuality.Stale, false, SlotPositionKind.Display, [new(19, new ItemKey(10), 5)])];
            state.Pump();
            Check(state.ItemResults.Rows.Single().Locations.Single().Slot == 19);
        });
        test("Late browse success cannot overwrite newer filters", () =>
        {
            var state = new Workspace();
            var old = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            state.InjectBrowse(old.Task);
            state.Navigate(WorkspaceNavigation.PageForItems(ItemBrowseScope.Catalog));
            state.Query = "20";
            state.BrowseItems();
            old.SetResult(OldResult(state));
            state.LoadItemCatalog();
            state.Pump();
            Check(state.ItemResults.Total == 1 && state.ItemResults.Rows[0].Key.ItemId == 20 && state.Trace.Events.Contains("items.browse.discard"));
        });
        test("Late failed browse is observed without replacing current UI with an error", () =>
        {
            var state = new Workspace();
            var old = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            state.InjectBrowse(old.Task);
            state.BrowseItems();
            old.SetException(new IOException("old failure"));
            state.Pump();
            Check(state.FailureCount == 0 && !state.ItemBrowseFailed && state.Trace.Events.Contains("items.browse.discardedFailure"));
            Check(state.ItemResults.Rows.Single().Count.Quantity == 5);
        });
        test("Inventory invalidation rejects prior Fresh results after a session change", () =>
        {
            var state = new Workspace();
            var old = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            var oldResult = OldResult(state);
            state.InjectBrowse(old.Task);
            state.Game.Snapshot = new("test", "mock", DataQuality.Unavailable);
            state.Game.Locations = [];
            state.Tick();
            old.SetResult(oldResult);
            state.Pump();
            Check(state.ItemResults.Total == 0 && state.Trace.Events.Contains("items.browse.discard"));
        });
        test("Current browse failure stops loading and supports explicit retry", () =>
        {
            var state = new Workspace();
            state.InjectBrowse(Task.FromException<(ItemBrowser, ItemBrowsePage)>(new IOException("current failure")));
            state.Tick();
            Check(state.ItemBrowseFailed && !state.ItemsBusy && state.FailureCount == 1);
            state.BrowseItems();
            state.Pump();
            Check(!state.ItemBrowseFailed && state.ItemResults.Total == 1);
        });
        test("Framework pause immediately clears results even when a task is pending", () =>
        {
            var state = new Workspace();
            state.Pump();
            Check(state.ItemResults.Total == 1);
            var pending = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            state.InjectBrowse(pending.Task);
            state.Pause();
            Check(!state.ItemsBusy && state.ItemBrowseFailed && state.ItemResults.Rows.Count == 0);
            pending.SetResult(OldResult(state));
        });
        test("Catalog read failure keeps ID fallback usable and retry restores names", () =>
        {
            var state = new Workspace();
            state.Game.ReadCatalog = () => throw new IOException("catalog unavailable");
            state.LoadItemCatalog();
            state.Pump();
            Check(state.ItemCatalogFailed && state.ItemResults.Rows.Single().Item.Name == "#10");
            state.Game.ReadCatalog = () => [new(10, "原木", "木材", true)];
            state.LoadItemCatalog();
            state.Pump();
            Check(!state.ItemCatalogFailed && state.ItemResults.Rows.Single().Item.Name == "原木");
        });
        test("CLI selection survives catalog loading but manual filter changes cancel auto selection", () =>
        {
            var state = new Workspace();
            var catalog = new TaskCompletionSource<IReadOnlyList<CatalogItem>>();
            state.InjectCatalog(catalog.Task);
            state.Query = "10";
            state.Search();
            state.Tick();
            catalog.SetResult([new(10, "原木", "木材", true)]);
            state.Pump();
            Check(state.Selected == new ItemKey(10));
            var manual = new Workspace();
            var waiting = new TaskCompletionSource<IReadOnlyList<CatalogItem>>();
            manual.InjectCatalog(waiting.Task);
            manual.Query = "10";
            manual.Search();
            manual.BrowseQuality = ItemQualityFilter.Hq;
            manual.BrowseItems();
            waiting.SetResult([new(10, "原木", "木材", true)]);
            manual.Pump();
            Check(manual.Selected is null && manual.ItemResults.Rows.Single().Key.IsHQ);
        });
    }
}
