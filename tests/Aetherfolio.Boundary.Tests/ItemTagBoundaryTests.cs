using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

// 事务、过滤和门禁链接真实Workspace.ItemTags；详情加载仅用计数替身观测调用。
static class ItemTagBoundaryTests
{
    private static readonly ItemKey Nq = new(10), Hq = new(10, true);
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item tag boundary assertion failed.");
    }
    private static void WithState(Action<Workspace, PersonalDataStore> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-item-tag-boundary-" + Guid.NewGuid().ToString("N"));
        var state = new Workspace();
        state.InitializeOptimizationHarness();
        try
        {
            var store = state.ConfigureBatchStore(root);
            run(state, store);
        }
        finally
        {
            state.DisposeOptimizationHarness();
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    public static void Register(Action<string, Action> test)
    {
        test("Policy quantity submission rejects new unrealistic totals and preserves unchanged legacy totals", () => WithState((state, store) =>
        {
            state.OpenItemInformation(new(10, "原木", "材料", true), false);
            state.Retain = UserInputLimits.InventoryQuantity + 1;
            Check(!state.SavePolicy() && state.NoticeKey == "ui.item.invalidRetain" && state.Personal.Items.Count == 0);
            state.Retain = UserInputLimits.InventoryQuantity;
            Check(state.SavePolicy());
            state.Personal.Items.Single().RetainQuantity = long.MaxValue;
            store.Save(state.Personal);
            state.Retain = long.MaxValue;
            state.Protected = true;
            Check(state.SavePolicy() && store.Load().Data.Items.Single().RetainQuantity == long.MaxValue);
            state.Retain = long.MaxValue - 1;
            Check(!state.SavePolicy() && store.Load().Data.Items.Single().RetainQuantity == long.MaxValue);
        }));
        test("Policy note submission rejects new oversized notes while preserving previously saved notes", () => WithState((state, store) =>
        {
            var item = new Aetherfolio.Game.ItemFact(10, "原木", "材料", true);
            state.OpenItemInformation(item, false);
            state.Note = new string('注', UserInputLimits.ItemNote + 1);
            Check(!state.SavePolicy() && state.NoticeKey == "ui.item.invalidNote" && state.Personal.Items.Count == 0);
            state.Note = new string('注', UserInputLimits.ItemNote);
            Check(state.SavePolicy() && store.Load().Data.Items.Single().Note.Length == UserInputLimits.ItemNote);
            state.Personal.Items.Single().Note = new string('旧', UserInputLimits.ItemNote + 100);
            store.Save(state.Personal);
            state.ItemInformation.Note = state.Personal.Items.Single().Note;
            state.Protected = true;
            Check(state.SavePolicy() && store.Load().Data.Items.Single().Note.Length == UserInputLimits.ItemNote + 100);
        }));
        test("Information policy persists exact quality and retains all draft fields on failed save", () => WithState((state, store) =>
        {
            state.OpenItemInformation(new(10, "原木", "材料", true), true);
            Check(state.CreateItemInformationTag("Keep"));
            state.Note = "HQ policy";
            state.Protected = true;
            state.Retain = 12;
            var original = state.Personal;
            var before = File.ReadAllText(store.FilePath);
            const string future = """{"schemaVersion":999,"locale":"zh-CN","items":[]}""";
            File.WriteAllText(store.FilePath, future);
            Check(!state.SavePolicy() && ReferenceEquals(original, state.Personal));
            Check(state.Tags == "Keep" && state.Note == "HQ policy" && state.Protected && state.Retain == 12);
            Check(state.ItemInformation.IsDirty(state.Personal) && File.ReadAllText(store.FilePath) == future);
            File.WriteAllText(store.FilePath, before);
            Check(state.SavePolicy() && !state.ItemInformation.IsDirty(state.Personal));
            var policy = store.Load().Data.Items.Single();
            Check(policy.Item == Hq && policy.Note == "HQ policy" && policy.IsProtected && policy.RetainQuantity == 12);
            Check(state.Personal.Items.All(x => x.Item != Nq));
        }));
        test("Information policy save enforces live scope permission input activity and disposal gates", () =>
        {
            foreach (var mode in new[] { "scope", "pause", "session", "permission", "input", "disposed" })
                WithState((state, store) =>
                {
                    state.OpenItemInformation(new Aetherfolio.Game.ItemFact(10, "原木", "材料", true));
                    state.Note = "keep draft";
                    var original = state.Personal;
                    var before = File.ReadAllText(store.FilePath);
                    if (mode == "scope")
                        state.PersonalScopeRevision++;
                    if (mode == "pause")
                        state.PauseForQuick();
                    if (mode == "session")
                        state.LogoutForLinks();
                    if (mode == "permission")
                        state.CanSave = false;
                    if (mode == "input")
                        state.PolicyInputValid = false;
                    if (mode == "disposed")
                        state.StopForLinks(true);
                    Check(!state.SavePolicy() && ReferenceEquals(original, state.Personal));
                    Check(state.Note == "keep draft" && File.ReadAllText(store.FilePath) == before);
                });
        });
        test("Information tag creation persists the definition but preserves policy draft and page context", () => WithState((state, store) =>
        {
            state.OpenItemInformation(new(10, "原木", "材料", true), true);
            state.ItemInformation.Note = "unsaved";
            state.ItemInformation.Retain = 7;
            state.Query = "preserved";
            var revision = state.ItemInformation.Revision;
            Check(state.CreateItemInformationTag("New tag"));
            Check(state.Query == "preserved" && state.ItemInformation.Revision == revision
                && state.ItemInformation.Note == "unsaved" && state.ItemInformation.Retain == 7);
            Check(state.ItemInformation.Tags == "New tag" && state.Personal.Items.All(x => x.Item != Hq));
            Check(store.Load().Data.TagDefinitions.Single().Name == "New tag");
            Check(!state.CreateItemInformationTag("New tag") && state.ItemInformation.Tags == "New tag");
            state.PersonalScopeRevision++;
            Check(!state.CreateItemInformationTag("Old role") && state.Personal.TagDefinitions.Count == 1);
        }));
        test("Information tag future schema failure retains the draft without changing saved data", () => WithState((state, store) =>
        {
            state.OpenItemInformation(new(10, "原木", "材料", true), true);
            state.ItemInformation.Tags = "draft";
            state.ItemInformation.Note = "keep";
            var original = state.Personal;
            const string future = """{"schemaVersion":999,"locale":"zh-CN","items":[]}""";
            File.WriteAllText(store.FilePath, future);
            Check(!state.CreateItemInformationTag("New tag"));
            Check(ReferenceEquals(original, state.Personal) && state.ItemInformation.Tags == "draft"
                && state.ItemInformation.Note == "keep" && File.ReadAllText(store.FilePath) == future);
        }));
        test("Context tag create assign and remove stay on each calling page with queries and navigation intact", () =>
        {
            foreach (var page in new[] { WorkspacePage.InventoryOptimization, WorkspacePage.Goals, WorkspacePage.Catalog })
                WithState((state, store) =>
                {
                    state.Navigate(page);
                    state.Query = "保留物品查询";
                    state.BrowsePage = 3;
                    state.OptimizationQuery = new("保留优化查询", InventorySourceFilter.Retainers, Page: 4);
                    // 模拟页面已经提交的检索；目录初次提交会按原有规则取消“仅显示持有”。
                    state.BrowseItems(false);
                    var query = state.CurrentItemQuery();
                    var optimization = state.OptimizationQuery;
                    var history = state.NavigationHistory;
                    Check(state.CreateAndAssignItemTag(Hq, "临时整理"));
                    var tag = state.Personal.TagDefinitions.Single();
                    Check(state.SetItemTag(Nq, tag.Id, true) && state.SetItemTag(Hq, tag.Id, false));
                    Check(state.Page == page && state.CurrentItemQuery() == query
                        && state.OptimizationQuery == optimization && state.NavigationHistory == history);
                    Check(store.Load().Data.Items.Single().Item == Nq);
                });
        });
        test("Saved filter confirmation persists its frozen preview even if the live query changes", () => WithState((state, store) =>
        {
            state.Query = "木材";
            state.BrowseSource = InventorySourceFilter.All;
            state.SearchOptions = new(Tradable: true);
            state.BrowseSort = ItemBrowseSort.Quantity;
            var captured = ItemBrowseFilter.FromQuery(state.CurrentItemQuery());
            state.Query = "石材";
            state.SearchOptions = new();
            state.BrowseSource = InventorySourceFilter.Current;
            Check(state.SaveItemFilter("预览条件", captured));
            var saved = store.Load().Data.SavedFilters.Single();
            Check(saved.Filter == captured && saved.Filter.Text == "木材" && state.Query == "石材");
            var before = File.ReadAllText(store.FilePath);
            Check(state.ApplySavedFilter(saved.Id) && state.Query == "木材" && state.SearchOptions.Tradable == true);
            Check(state.Personal.SavedFilters.Count == 1 && File.ReadAllText(store.FilePath) == before);
            Check(state.SaveItemFilter("独立副本", captured) && store.Load().Data.SavedFilters.Count == 2);
            var original = state.Personal;
            before = File.ReadAllText(store.FilePath);
            Check(!state.SaveItemFilter("独立副本", captured) && ReferenceEquals(original, state.Personal));
            Check(File.ReadAllText(store.FilePath) == before);
        }));
        test("Saved filter confirmation keeps personal data gates after the preview opens", () =>
        {
            foreach (var mode in new[] { "draft", "pause", "session", "permission", "disposed" })
                WithState((state, store) =>
                {
                    Check(state.SaveItemFilter("已有", new()));
                    var captured = ItemBrowseFilter.FromQuery(state.CurrentItemQuery());
                    var original = state.Personal;
                    var before = File.ReadAllText(store.FilePath);
                    if (mode == "draft")
                        state.PolicyDirty = true;
                    if (mode == "pause")
                        state.PauseForQuick();
                    if (mode == "session")
                        state.LogoutForLinks();
                    if (mode == "permission")
                        state.CanSave = false;
                    if (mode == "disposed")
                        state.StopForLinks(true);
                    Check(!state.SaveItemFilter("新方案", captured) && ReferenceEquals(original, state.Personal));
                    Check(File.ReadAllText(store.FilePath) == before);
                });
        });
        test("Item tag workspace persists the exact quality and reloads only its selected policy", () => WithState((state, store) =>
        {
            state.SelectPolicyItem(new(10, "原木", "材料", true), true);
            Check(state.CreateAndAssignItemTag(Hq, "整理"));
            var tag = state.Personal.TagDefinitions.Single();
            var before = state.PolicyLoads;
            Check(before == 1 && store.Load().Data.Items.Single().Item == Hq);
            Check(state.SetItemTag(Nq, tag.Id, true) && state.PolicyLoads == before);
            Check(state.SetItemTag(Hq, tag.Id, false) && state.PolicyLoads == before + 1);
            Check(store.Load().Data.Items.Single().Item == Nq && state.NoticeKey == "common.saved");
        }));
        test("Item tag workspace rejects drafts paused updates missing sessions permissions and disposal", () =>
        {
            foreach (var mode in new[] { "draft", "pause", "session", "permission", "disposed" })
                WithState((state, store) =>
                {
                    Check(state.CreateAndAssignItemTag(Nq, "保留"));
                    var before = File.ReadAllText(store.FilePath);
                    var original = state.Personal;
                    var tag = original.TagDefinitions.Single();
                    if (mode == "draft")
                        state.PolicyDirty = true;
                    if (mode == "pause")
                        state.PauseForQuick();
                    if (mode == "session")
                        state.LogoutForLinks();
                    if (mode == "permission")
                        state.CanSave = false;
                    if (mode == "disposed")
                        state.StopForLinks(true);
                    Check(!state.CanEditPersonalData && !state.SetItemTag(Nq, tag.Id, false)
                        && !state.CreateAndAssignItemTag(Hq, "不能保存"));
                    Check(ReferenceEquals(state.Personal, original) && File.ReadAllText(store.FilePath) == before && state.FailureCount == 0);
                });
        });
        test("Item tag maintenance gate prevents creation and assignment without mutating disk", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "af-item-tag-maintenance-" + Guid.NewGuid().ToString("N"));
            var state = new Workspace();
            try
            {
                state.ConfigureCacheMaintenance(root);
                var store = state.ConfigureBatchStore(root);
                Check(state.CreateAndAssignItemTag(Nq, "整理"));
                var tag = state.Personal.TagDefinitions.Single();
                var before = File.ReadAllText(store.FilePath);
                state.RequestInventoryCacheReset();
                state.ConfirmInventoryCacheReset();
                Check(state.InventoryCacheResetBusy && !state.CreateAndAssignItemTag(Hq, "禁止")
                    && !state.SetItemTag(Nq, tag.Id, false) && File.ReadAllText(store.FilePath) == before);
            }
            finally
            {
                state.DisposeCacheMaintenance();
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        });
        test("Item tag future schema failure preserves memory disk and selected policy state", () => WithState((state, store) =>
        {
            state.SelectPolicyItem(new(10, "原木", "材料", true), true);
            var original = state.Personal;
            const string future = """{"schemaVersion":999,"locale":"zh-CN","items":[]}""";
            File.WriteAllText(store.FilePath, future);
            Check(!state.CreateAndAssignItemTag(Hq, "失败") && state.FailureCount == 1);
            Check(ReferenceEquals(state.Personal, original) && state.Personal.TagDefinitions.Count == 0
                && state.PolicyLoads == 0 && File.ReadAllText(store.FilePath) == future);
            File.Delete(store.FilePath);
            Check(state.CreateAndAssignItemTag(Hq, "重试") && state.PolicyLoads == 1);
        }));
        test("Item tag filtering includes retainers saddlebags and tagged missing items within the current scope", () => WithState((state, _) =>
        {
            state.Game.ReadCatalog = () => [new(10, "原木", "材料", true), new(20, "树脂", "材料", false)];
            state.Game.Snapshot = new("current", "current", DataQuality.Fresh, new Dictionary<ItemKey, long>(), true);
            state.Game.Locations = [];
            state.Storage = [
                new("retainer", 2, 10000, 25, DataQuality.Stale, false, SlotPositionKind.Storage, [new(0, Nq, 6)]),
                new("saddlebag", 0, 4000, 35, DataQuality.Stale, false, SlotPositionKind.Storage, [new(0, Hq, 2)])];
            Check(state.CreateAndAssignItemTag(Nq, "整理") && state.CreateAndAssignItemTag(Hq, "整理")
                && state.CreateAndAssignItemTag(new(20), "整理"));
            var tag = state.Personal.TagDefinitions.Single();
            state.Navigate(WorkspaceNavigation.PageForItems(ItemBrowseScope.Inventory));
            state.BrowseSource = InventorySourceFilter.Current;
            state.Query = "遗留条件";
            state.BrowseCategory = "无效分类";
            state.BrowseOwner = 9;
            state.BrowseMin = 100;
            state.LoadItemCatalog();
            Check(state.ApplyTagFilter(tag.Id, false));
            state.Pump();
            Check(state.BrowseSource == InventorySourceFilter.All && state.ItemResults.Rows.Select(x => x.Key).ToHashSet().SetEquals([Nq, Hq]));
            Check(state.ApplyTagFilter(tag.Id, true));
            state.Pump();
            Check(state.BrowseScope == ItemBrowseScope.Personal && state.ItemResults.Rows.Count == 3 && state.Query == "");
        }));
        test("Item filters respect unsaved drafts and apply an exact HQ identity across all sources", () => WithState((state, _) =>
        {
            Check(state.CreateAndAssignItemTag(Nq, "整理"));
            var tag = state.Personal.TagDefinitions.Single();
            state.Query = "原草稿";
            state.Navigate(WorkspaceNavigation.PageForItems(ItemBrowseScope.Inventory));
            state.BrowseSource = InventorySourceFilter.Retainers;
            state.BrowseOwner = 3;
            state.PolicyDirty = true;
            Check(!state.ApplyItemFilter(Hq) && !state.ApplyTagFilter(tag.Id, true) && state.NoticeKey == "browse.resolveDraftFirst");
            Check(state.Query == "原草稿" && state.BrowseOwner == 3 && state.BrowseSource == InventorySourceFilter.Retainers);
            state.PolicyDirty = false;
            state.LoadItemCatalog();
            Check(state.ApplyItemFilter(Hq));
            state.Pump();
            Check(state.Page == WorkspacePage.Catalog && state.Query == "10" && state.BrowseSource == InventorySourceFilter.All
                && state.BrowseOwner == 0 && state.BrowseQuality == ItemQualityFilter.Hq
                && state.ItemResults.Rows.Single().Key == Hq && !state.CatalogOwnedOnly.Value);
        }));
        test("Invalid item tag requests remain local without publishing a new registry", () => WithState((state, store) =>
        {
            var original = state.Personal;
            var before = File.ReadAllText(store.FilePath);
            Check(!state.CreateAndAssignItemTag(default, "有效") && !state.CreateAndAssignItemTag(Hq, " ")
                && !state.SetItemTag(default, Guid.NewGuid(), true));
            Check(!state.SetItemTag(Hq, Guid.NewGuid(), true) && state.FailureCount == 1);
            Check(!state.CreateAndAssignItemTag(Hq, "坏,标签") && state.FailureCount == 2);
            Check(ReferenceEquals(state.Personal, original) && state.PolicyLoads == 0 && File.ReadAllText(store.FilePath) == before);
        }));
    }
}
