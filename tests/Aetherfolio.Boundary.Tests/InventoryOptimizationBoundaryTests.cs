using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public void InitializeOptimizationHarness()
        {
            RetainerInventory = new(new(), new CharacterDataPartition(Path.Combine(Path.GetTempPath(), "af-unused-" + Guid.NewGuid().ToString("N"))),
                _ => null, _ => null, (_, _) => []);
        }
        public void InjectOptimization(Task<InventoryOptimizationPage> task)
        {
            optimizationCatalog = itemCatalog;
            optimizationStorage = Storage;
            optimizationOwners = RetainerInventory.Owners;
            optimizationPersonal = Personal;
            optimizationKnowledge = Knowledge;
            runningOptimizationRevision = optimizationRevision;
            optimizationTask = task;
            optimizationRequested = false;
        }
        internal BackgroundOperationCancellation TrackOptimizationCancellation()
            => optimizationCancellation = new();
        public void ResetOptimizationForSession()
        {
            PersonalScopeRevision++;
            ResetInventoryOptimization();
        }
        public void ReplaceOptimizationPersonal(PersonalData personal) => Personal = personal;
        public void BlockOrganizationRulesForTest() => organizationRulesUnavailable = true;
        public void PauseForOptimization()
        {
            updatesPaused = true;
            PauseInventoryOptimization();
        }
        public void ResumeForOptimization() => updatesPaused = false;
        public void DisposeOptimizationHarness()
        {
            disposed = true;
            background.Stop(TimeSpan.FromSeconds(2));
            RetainerInventory.Dispose();
        }
        public void PumpOptimization()
        {
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Tick();
                if (!OptimizationBusy)
                    return;
                if (timeout.Elapsed > TimeSpan.FromSeconds(5))
                    throw new TimeoutException("Inventory optimization did not settle.");
                Task.Delay(1).GetAwaiter().GetResult();
            } while (true);
        }
    }
}

static class InventoryOptimizationBoundaryTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Inventory optimization boundary assertion failed.");
    }
    private static StorageContainer Bag(uint id = 10, long quantity = 2) => new("current", 0, 0, 35, DataQuality.Fresh,
        true, SlotPositionKind.Display, [new(0, new ItemKey(id), quantity), new(1, new ItemKey(id), quantity)]);
    private static CatalogItem Material(uint id, uint sell) => new(id, id == 10 ? "原木" : "木材", "材料", id == 10,
        Facts: new(0, 1, 1, 0, true, false, false, false), NativeCategory: new(50, "木材", 0, 0, 0, ""),
        StackSize: 99, NpcSellPrice: sell)
    {
        Cabinet = CabinetEntry.NotApplicable
    };
    private static void Prepare(Workspace state)
    {
        state.Game.ReadCatalog = () => [Material(10, 3), Material(20, 5)];
        state.Knowledge = new([], [], achievementRewards: []);
        state.Storage = [Bag()];
        state.Navigate(WorkspacePage.InventoryOptimization);
        state.SetInventoryOptimizationActive(true);
        state.PumpOptimization();
        Check(state.OptimizationResults.Rows.Single().Quantity == 4 && state.OptimizationResults.WithinStorageFreed == 1);
    }
    private static void WithState(Action<Workspace> run)
    {
        var state = new Workspace();
        state.InitializeOptimizationHarness();
        try
        {
            Prepare(state);
            run(state);
        }
        finally
        {
            state.DisposeOptimizationHarness();
        }
    }
    public static void Register(Action<string, Action> test)
    {
        test("Missing carry rules keep lossless inventory visible but never imply a zero floor", () => WithState(state =>
        {
            state.BlockOrganizationRulesForTest();
            foreach (var scenario in new[] { OrganizationScenario.Reduce, OrganizationScenario.ClearReview })
            {
                state.OptimizationQuery = new(Scenario: scenario, Supply: SupplySelection.NoReservation);
                state.AnalyzeInventory();
                state.PumpOptimization();
                Check(state.OptimizationResults.Total == 0 && state.OptimizationError == "rules.unavailable");
            }
            state.OptimizationQuery = new();
            state.AnalyzeInventory();
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 1 && state.OptimizationError == null);
        }));
        test("Joint preview rejects changed capacity and late results without touching completion", () => WithState(state =>
        {
            state.Storage = [Bag(), .. Enumerable.Range(1, 3).Select(i => new StorageContainer("current", 0,
                (uint)i, 35, DataQuality.Fresh, true, SlotPositionKind.Display, []))];
            state.PumpOptimization();
            Check(state.AddOrganizationEntry(new(10)));
            state.RequestSimulation();
            state.Tick();
            Check(SpinWait.SpinUntil(() => { state.Tick(); return !state.SimulationBusy; }, TimeSpan.FromSeconds(3)));
            Check(state.Simulation is { BagReleased: 1, NetReleased: 1 });
            state.AnalyzeInventory();
            state.PumpOptimization();
            Check(state.Simulation != null);
            var before = state.StorageCapacity;
            state.Storage = [.. state.Storage, new("retainer", 1, RetainerMarketSnapshot.ContainerId, 20,
                DataQuality.Stale, false, SlotPositionKind.Unknown, []) { RosterListings = 2 }];
            state.Tick();
            Check(ReferenceEquals(before, state.StorageCapacity) && state.Simulation != null);
            state.Storage = [Bag()];
            Check(state.Simulation == null && state.SimulationStale);
            state.RequestSimulation();
            state.Tick();
            state.ResetOptimizationForSession();
            state.PumpOptimization();
            Check(state.Simulation == null && !state.OrganizationChecklist.Entries.Single().Completed);
        }));
        test("Capacity snapshot is shared across queries and replaced only with storage facts and cleared on reset or pause", () => WithState(state =>
        {
            var capacity = state.StorageCapacity;
            Check(capacity.Single(x => x.Storage.Source == "current") is { Occupied: 2, Empty: 33, Unknown: 105 });
            state.OptimizationQuery = new(Text: "nothing", Source: InventorySourceFilter.Retainers);
            state.AnalyzeInventory();
            state.PumpOptimization();
            Check(ReferenceEquals(capacity, state.StorageCapacity) && state.OptimizationResults.Total == 0);
            state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display,
                [new(0, new ItemKey(10), 4)])];
            state.PumpOptimization();
            Check(!ReferenceEquals(capacity, state.StorageCapacity)
                && state.StorageCapacity.Single(x => x.Storage.Source == "current") is { Occupied: 1, Empty: 34 });
            state.PauseForOptimization();
            Check(state.StorageCapacity.Count == 0 && state.OptimizationResults.Total == 0);
            state.ResumeForOptimization();
            state.Storage = [];
            state.ResetOptimizationForSession();
            Check(state.StorageCapacity.Count == 0);
            state.PumpOptimization();
            Check(state.StorageCapacity.All(x => x.Unknown == x.Capacity && x.Empty == 0));
        }));
        test("Optimization applies selected tag exclusions and follows personal changes without losing session selection", () => WithState(state =>
        {
            var id = Guid.NewGuid();
            var personal = new PersonalData { TagDefinitions = [new(id, "鱼王")] };
            personal.GetOrCreate(new(10)).Tags = ["鱼王"];
            state.ReplaceOptimizationPersonal(personal);
            state.OptimizationQuery = new(ExcludedTagIds: new HashSet<Guid> { id });
            state.AnalyzeInventory();
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 0 && state.OptimizationResults.WithinStorageFreed == 0
                && state.OptimizationResults.Usage.Single(usage => usage.Storage.Source == "current").Occupied == 2);

            var renamed = new PersonalData { TagDefinitions = [new(id, "保留鱼王")] };
            renamed.GetOrCreate(new(10)).Tags = ["保留鱼王"];
            state.ReplaceOptimizationPersonal(renamed);
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 0 && state.OptimizationQuery.ExcludedTagIds!.Contains(id));

            state.ReplaceOptimizationPersonal(new PersonalData { TagDefinitions = [new(id, "保留鱼王")] });
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 1 && state.OptimizationResults.WithinStorageFreed == 1);
            state.SetInventoryOptimizationActive(false);
            state.SetInventoryOptimizationActive(true);
            state.PumpOptimization();
            Check(state.OptimizationQuery.ExcludedTagIds!.Contains(id));
            state.ResetOptimizationForSession();
            state.PumpOptimization();
            Check(state.OptimizationQuery.ExcludedTagIds is null);
        }));
        test("Optimization rejects stale success and failure after changed filters", () => WithState(state =>
        {
            var oldResult = state.OptimizationResults;
            var old = new TaskCompletionSource<InventoryOptimizationPage>();
            state.InjectOptimization(old.Task);
            state.OptimizationQuery = new(Text: "20");
            state.AnalyzeInventory();
            old.SetResult(oldResult);
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 0 && state.Trace.Events.Contains("inventory.optimization.discard"));
            var failed = new TaskCompletionSource<InventoryOptimizationPage>();
            state.InjectOptimization(failed.Task);
            state.OptimizationQuery = new(Text: "10");
            state.AnalyzeInventory();
            failed.SetException(new IOException("old failure"));
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 1 && state.OptimizationError is null && state.FailureCount == 0
                && state.Trace.Events.Contains("inventory.optimization.discardedFailure"));
        }));
        test("Optimization inventory replacement invalidates late results and recomputes quantities", () => WithState(state =>
        {
            var oldResult = state.OptimizationResults;
            var old = new TaskCompletionSource<InventoryOptimizationPage>();
            state.InjectOptimization(old.Task);
            state.Storage = [Bag(20, 8)];
            state.Tick();
            old.SetResult(oldResult);
            state.PumpOptimization();
            Check(state.OptimizationResults.Rows.Single() is { Quantity: 16, Key.ItemId: 20, NpcSaleValue: 80 });
            Check(state.Trace.Events.Contains("inventory.optimization.discard"));
        }));
        test("Optimization close and navigation discard pending results and reopen recomputes", () => WithState(state =>
        {
            foreach (var navigate in new[] { false, true })
            {
                var oldResult = state.OptimizationResults;
                var old = new TaskCompletionSource<InventoryOptimizationPage>();
                state.InjectOptimization(old.Task);
                using var cancellation = state.TrackOptimizationCancellation();
                if (navigate)
                {
                    state.Navigate(WorkspacePage.Settings);
                    state.Tick();
                }
                else
                    state.SetInventoryOptimizationActive(false);
                Check(cancellation.IsCancellationRequested);
                old.SetResult(oldResult);
                state.Tick();
                Check(!state.OptimizationBusy && state.OptimizationResults.Total == 0);
                state.Navigate(WorkspacePage.InventoryOptimization);
                state.SetInventoryOptimizationActive(true);
                state.PumpOptimization();
                Check(state.OptimizationResults.Total == 1);
            }
        }));
        test("Optimization reset and pause prevent old character data from returning", () => WithState(state =>
        {
            var oldResult = state.OptimizationResults;
            var old = new TaskCompletionSource<InventoryOptimizationPage>();
            state.InjectOptimization(old.Task);
            state.Storage = [];
            state.OptimizationQuery = new(Text: "10");
            state.ResetOptimizationForSession();
            old.SetResult(oldResult);
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 0 && state.OptimizationQuery.Text.Length == 0);
            var paused = new TaskCompletionSource<InventoryOptimizationPage>();
            state.InjectOptimization(paused.Task);
            state.PauseForOptimization();
            paused.SetResult(oldResult);
            state.Tick();
            Check(!state.OptimizationBusy && state.OptimizationResults.Total == 0 && state.OptimizationError == "quick.paused");
            state.ResumeForOptimization();
            state.AnalyzeInventory();
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 0 && state.OptimizationError is null);
        }));
        test("Optimization invalid regex and current task failure remain local and explicit retry recovers", () => WithState(state =>
        {
            state.OptimizationQuery = new(Text: "[");
            state.AnalyzeInventory();
            state.PumpOptimization();
            Check(state.OptimizationError == "search.invalidRegex" && state.FailureCount == 0 && !state.ItemBrowseFailed);
            state.OptimizationQuery = new(Text: "10");
            state.AnalyzeInventory();
            state.PumpOptimization();
            Check(state.OptimizationError is null);
            state.InjectOptimization(Task.FromException<InventoryOptimizationPage>(new IOException("current error")));
            state.Tick();
            Check(state.OptimizationError == "common.failed" && !state.OptimizationBusy && state.FailureCount == 0);
            state.AnalyzeInventory();
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 1 && state.OptimizationError is null);
        }));
        test("Optimization catalog and vendor index updates recompute static price analysis", () => WithState(state =>
        {
            state.OptimizationQuery = new(Rule: InventoryOptimizationRule.NpcPurchasable);
            state.AnalyzeInventory();
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 0);
            var offer = new ItemVendorOffer(1005633, "NPC", 262422, "商店", VendorKind.Gil,
                [new(new(10), 1)], [new(1, 25, "金币")], [], false);
            state.Knowledge = new([], [offer], achievementRewards: []);
            state.PumpOptimization();
            Check(state.OptimizationResults.Rows.Single().Npc.BuyPrice == 25);
            state.Game.ReadCatalog = () => [Material(10, 9)];
            state.LoadItemCatalog();
            state.PumpOptimization();
            Check(state.OptimizationResults.Rows.Single().NpcSaleValue == 36);
            state.Knowledge = new([], [offer], achievementRewards: [new(111, 10)]);
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 0);
            state.Knowledge = new([], [offer]);
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 0);
            state.Knowledge = null;
            state.PumpOptimization();
            Check(state.OptimizationResults.Total == 0);
        }));
        test("Optimization shared catalog failure reports once and explicit retry restores metadata", () =>
        {
            var state = new Workspace();
            state.InitializeOptimizationHarness();
            try
            {
                state.Game.ReadCatalog = () => throw new IOException("catalog unavailable");
                state.Storage = [Bag()];
                state.Navigate(WorkspacePage.InventoryOptimization);
                state.SetInventoryOptimizationActive(true);
                state.PumpOptimization();
                Check(state.ItemCatalogFailed && !state.OptimizationBusy && state.OptimizationResults.UnknownStackItems == 1
                    && state.OptimizationError is null && state.FailureCount == 1);
                state.Game.ReadCatalog = () => [new(10, "原木", "材料", true, StackSize: 99)];
                state.LoadItemCatalog();
                state.AnalyzeInventory();
                state.PumpOptimization();
                Check(state.OptimizationResults.Total == 1);
            }
            finally
            {
                state.DisposeOptimizationHarness();
            }
        });
        test("Optimization cache maintenance invalidates in-flight data and preserves query", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "af-optimization-" + Guid.NewGuid().ToString("N"));
            var state = new Workspace();
            try
            {
                state.ConfigureCacheMaintenance(root);
                Prepare(state);
                state.OptimizationQuery = new(Text: "10");
                state.AnalyzeInventory();
                state.PumpOptimization();
                var oldResult = state.OptimizationResults;
                var old = new TaskCompletionSource<InventoryOptimizationPage>();
                state.InjectOptimization(old.Task);
                state.RequestInventoryCacheReset();
                state.ConfirmInventoryCacheReset();
                state.TickCacheMaintenance(1);
                old.SetResult(oldResult);
                state.Tick();
                Check(state.OptimizationResults.Total == 0 && state.OptimizationQuery.Text == "10");
                Check(SpinWait.SpinUntil(() =>
{
    state.TickCacheMaintenance(1);
    return !state.InventoryCacheResetBusy;
}, TimeSpan.FromSeconds(6)));
                state.Navigate(WorkspacePage.InventoryOptimization);
                state.SetInventoryOptimizationActive(true);
                state.PumpOptimization();
                Check(state.OptimizationResults.Total == 0 && state.Storage.Count == 0 && state.CacheRefreshRequests == 1);
            }
            finally
            {
                state.DisposeCacheMaintenance();
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        });
        test("Optimization disposed workspace does not accept pending success", () => WithState(state =>
        {
            var old = new TaskCompletionSource<InventoryOptimizationPage>();
            state.InjectOptimization(old.Task);
            state.SetInventoryOptimizationActive(false);
            state.DisposeOptimizationHarness();
            old.SetResult(InventoryOptimizationPage.Empty with
            {
                Total = 999
            });
            state.Tick();
            Check(state.OptimizationResults.Total == 0 && !state.OptimizationBusy);
        }));
    }
}
