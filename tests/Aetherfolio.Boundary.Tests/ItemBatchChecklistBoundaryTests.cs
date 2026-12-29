using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Infrastructure
{
    // 周边会话/草稿调度为测试替身；预览、保存、清单、后台接收与磁盘写入均链接真实产品实现。
    public sealed partial class Workspace
    {
        private PersonalDataStore? store;
        public bool CanSave
        {
            get; set;
        }
        public bool Recovered
        {
            get; private set;
        }
        public bool PolicyDirty
        {
            get; set;
        }
        public int PolicyLoads
        {
            get; private set;
        }
        private void LoadPolicy()
        {
            PolicyLoads++;
            PolicyDirty = false;
            ItemInformation.LoadPolicy(Personal);
        }
        public PersonalDataStore ConfigureBatchStore(string root)
        {
            Directory.CreateDirectory(root);
            store = new(Path.Combine(root, "personal-data.json"));
            store.Save(Personal);
            CanSave = true;
            return store;
        }
        public void ReplacePersonalForBatch() => Personal = PersonalDataEditor.SaveChanges(Personal, _ => { }, _ => { });
        public void ResetBatchChecklistForSession()
        {
            PersonalScopeRevision++;
            CancelItemBatch();
            ResetOrganizationChecklist();
            ResetInventoryOptimization();
        }
    }
}

static class ItemBatchChecklistBoundaryTests
{
    private static readonly ItemKey Nq = new(10), Hq = new(10, true);
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Batch/checklist boundary assertion failed.");
    }
    private static void WithState(Action<Workspace, PersonalDataStore> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-batch-boundary-" + Guid.NewGuid().ToString("N"));
        var state = new Workspace();
        state.InitializeOptimizationHarness();
        try
        {
            var store = state.ConfigureBatchStore(root);
            state.Navigate(WorkspaceNavigation.PageForItems(ItemBrowseScope.Catalog));
            state.Query = "原木";
            state.LoadItemCatalog();
            state.SubmitItemSearch();
            state.Pump();
            Check(state.ItemResults.Rows.Single().Key.ItemId == 10);
            run(state, store);
        }
        finally
        {
            state.DisposeOptimizationHarness();
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
    private static bool Preview(Workspace state, params ItemKey[] keys)
        => state.PreviewItemBatch(keys, BatchTagAction.Keep, [], BatchProtectionAction.Protect);
    private static void Analyze(Workspace state)
    {
        state.Game.ReadCatalog = () => [new(10, "原木", "材料", true, StackSize: 99)];
        state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display,
            [new(0, Nq, 2), new(1, Nq, 3)])];
        state.Navigate(WorkspacePage.InventoryOptimization);
        state.SetInventoryOptimizationActive(true);
        state.LoadItemCatalog();
        state.PumpOptimization();
        Check(state.OptimizationResults.Rows.Single().Key == Nq);
    }
    public static void Register(Action<string, Action> test)
    {
        test("Checklist can add a candidate beyond the original first page without rerunning analysis and still rejects changed facts", () => WithState((state, _) =>
        {
            state.Game.ReadCatalog = () => Enumerable.Range(1, 35)
                .Select(id => new CatalogItem((uint)id, "材料" + id, "材料", true, StackSize: 99)).ToArray();
            state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display,
                Enumerable.Range(1, 35).Select(id => new StorageSlot(id - 1, new ItemKey((uint)id), 1)))];
            state.Navigate(WorkspacePage.InventoryOptimization);
            state.SetInventoryOptimizationActive(true);
            state.LoadItemCatalog();
            state.PumpOptimization();
            var result = state.OptimizationResults;
            Check(result.Total == 35 && result.Rows.Count == 20 && result.AllRows.Count == 35);
            Check(state.AddOrganizationEntry(new(35)) && ReferenceEquals(result, state.OptimizationResults));
            Check(!state.AddOrganizationEntry(new(35)) && state.NoticeKey == "checklist.duplicate");
            state.Storage = [];
            Check(!state.AddOrganizationEntry(new(34)));
        }));
        test("Batch workspace refuses invisible items and unmatched qualities", () => WithState((state, _) =>
        {
            Check(!Preview(state, new ItemKey(20)) && state.NoticeKey == "batch.selectionChanged");
            state.BrowseQuality = ItemQualityFilter.Hq;
            state.BrowseItems();
            state.Pump();
            Check(!Preview(state, Nq) && !Preview(state) && state.ItemBatchPreview is null && state.FailureCount == 0);
            Check(Preview(state, Hq) && state.ItemBatchPreview!.Rows.Single().Item.Key == Hq);
        }));
        test("Batch workspace saves one transaction and reloads the selected policy", () => WithState((state, store) =>
        {
            state.Personal.GetOrCreate(Nq).Note = "保留的备注";
            state.Personal.GetOrCreate(Nq).RetainQuantity = 7;
            var original = state.Personal;
            Check(Preview(state, Nq, Hq));
            Check(state.SaveItemBatch() && state.ItemBatchPreview is null && !ReferenceEquals(original, state.Personal));
            Check(state.PolicyLoads == 1 && !original.Items[0].IsProtected && state.NoticeKey == "common.saved");
            var saved = store.Load().Data;
            Check(saved.Items.Count == 2 && saved.Items.All(x => x.IsProtected));
            Check(saved.Items.Single(x => x.Item == Nq) is { Note: "保留的备注", RetainQuantity: 7 });
            state.Pump();
        }));
        test("Batch future schema write failure leaves memory and preview intact for retry", () => WithState((state, store) =>
        {
            Check(Preview(state, Nq));
            var original = state.Personal;
            var frozen = state.ItemBatchPreview;
            const string future = """{"schemaVersion":999,"locale":"zh-CN","items":[],"tagDefinitions":[],"savedFilters":[]}""";
            File.WriteAllText(store.FilePath, future);
            Check(!state.SaveItemBatch() && state.FailureCount == 1 && ReferenceEquals(original, state.Personal));
            Check(ReferenceEquals(frozen, state.ItemBatchPreview) && state.ItemBatchIsCurrent && File.ReadAllText(store.FilePath) == future);
            File.Delete(store.FilePath);
            Check(state.SaveItemBatch() && state.Personal.Items.Single().IsProtected);
            state.Pump();
        }));
        test("Batch draft pause unavailable session and save permission gates preserve disk", () => WithState((state, store) =>
        {
            var before = File.ReadAllText(store.FilePath);
            state.BrowseItems();
            Check(!Preview(state, Nq));
            state.Pump();
            Check(Preview(state, Nq));
            state.PolicyDirty = true;
            Check(!state.SaveItemBatch());
            state.PolicyDirty = false;
            state.CanSave = false;
            Check(!state.SaveItemBatch());
            state.CanSave = true;
            state.PauseForQuick();
            Check(!state.SaveItemBatch());
            state.ResumeForQuick();
            state.LogoutForLinks();
            Check(!state.SaveItemBatch() && File.ReadAllText(store.FilePath) == before);
            Check(state.Personal.Items.Count == 0 && state.FailureCount == 0);
        }));
        test("Batch rejects obsolete personal data or character revision before disk write", () => WithState((state, store) =>
        {
            Check(Preview(state, Nq));
            state.ReplacePersonalForBatch();
            Check(!state.ItemBatchIsCurrent && !state.SaveItemBatch() && state.NoticeKey == "batch.expired");
            state.Pump();
            Check(Preview(state, Nq));
            state.PersonalScopeRevision++;
            Check(!state.SaveItemBatch() && store.Load().Data.Items.Count == 0 && state.ItemBatchPreview is null);
        }));
        test("Checklist workspace rejects stale inventory policy query and inactive analysis", () => WithState((state, _) =>
        {
            Analyze(state);
            var storage = state.Storage;
            var query = state.OptimizationQuery;
            state.Storage = state.Storage.ToArray();
            Check(!state.AddOrganizationEntry(Nq));
            state.PumpOptimization();
            state.ReplacePersonalForBatch();
            Check(!state.AddOrganizationEntry(Nq));
            state.PumpOptimization();
            state.OptimizationQuery = query with
            {
                Text = "changed"
            };
            Check(!state.AddOrganizationEntry(Nq));
            state.OptimizationQuery = query;
            Check(state.AddOrganizationEntry(Nq) && !state.AddOrganizationEntry(Nq) && state.NoticeKey == "checklist.duplicate");
            state.SetInventoryOptimizationActive(false);
            Check(!state.AddOrganizationEntry(Nq) && state.OrganizationChecklist.Entries.Count == 1);
        }));
        test("Checklist review cache follows new snapshots and session reset removes old evidence", () => WithState((state, _) =>
        {
            Analyze(state);
            Check(state.AddOrganizationEntry(Nq));
            var entry = state.OrganizationChecklist.Entries.Single();
            Check(!state.OrganizationEntryNeedsReview(entry));
            state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display, [new(0, Nq, 5)])];
            Check(state.OrganizationEntryNeedsReview(entry) && !entry.Completed);
            state.ResetBatchChecklistForSession();
            Check(state.OrganizationChecklist.Entries.Count == 0 && state.ItemBatchPreview is null);
            Check(!state.AddOrganizationEntry(Nq));
        }));
        test("Batch cache maintenance gate blocks preview and save", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "af-batch-maintenance-" + Guid.NewGuid().ToString("N"));
            var state = new Workspace();
            try
            {
                state.ConfigureCacheMaintenance(root);
                var store = state.ConfigureBatchStore(root);
                state.Navigate(WorkspaceNavigation.PageForItems(ItemBrowseScope.Catalog));
                state.Query = "原木";
                state.SubmitItemSearch();
                state.LoadItemCatalog();
                state.Pump();
                Check(Preview(state, Nq));
                var before = File.ReadAllText(store.FilePath);
                state.RequestInventoryCacheReset();
                state.ConfirmInventoryCacheReset();
                Check(state.InventoryCacheResetBusy && !state.SaveItemBatch() && !Preview(state, Nq));
                Check(File.ReadAllText(store.FilePath) == before);
            }
            finally
            {
                state.DisposeCacheMaintenance();
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        });
    }
}
