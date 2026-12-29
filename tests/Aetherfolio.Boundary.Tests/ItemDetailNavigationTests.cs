using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

static class ItemDetailNavigationTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item detail navigation assertion failed.");
    }
    private static Workspace Create()
    {
        var state = new Workspace();
        state.LoadItemCatalog();
        state.Pump();
        return state;
    }
    public static void Register(Action<string, Action> test)
    {
        test("Item page component inputs selections and result lifetime are independent", () =>
        {
            var state = Create();
            var inventory = state.GetItemPage(ItemBrowseScope.Inventory);
            var catalog = state.GetItemPage(ItemBrowseScope.Catalog);
            var personal = state.GetItemPage(ItemBrowseScope.Personal);
            inventory.BatchMode = true;
            inventory.BatchTags.Add(Guid.NewGuid());
            inventory.Checked.Add(new(10));
            inventory.ShowFilters = true;
            inventory.ScrollY = 372;
            catalog.Checked.Add(new(20));
            catalog.Query = "catalog";
            personal.Query = "personal";
            state.Navigate(WorkspacePage.Catalog);
            Check(!catalog.BatchMode && !catalog.ShowFilters && catalog.BatchTags.Count == 0);
            Check(inventory.Checked.SetEquals([new ItemKey(10)]) && inventory.ScrollY == 372);
            Check(catalog.Checked.SetEquals([new ItemKey(20)]) && personal.Query == "personal");
            state.Navigate(WorkspacePage.Inventory);
            Check(ReferenceEquals(inventory, state.ItemPage) && inventory.BatchMode && inventory.ShowFilters);
        });
        test("Recipe page leave preserves interaction while role reset removes sensitive state", () =>
        {
            var page = new RecipeBrowserViewModel
            {
                Text = "draft query",
                IngredientText = "material",
                SelectedId = 10,
                SelectedHq = true,
                ScrollY = 411,
                Dirty = true,
                Due = DateTimeOffset.MaxValue,
                Results = new([new(10, new(10), "recipe", 0, "job", 80, 600, GoalProgress.Unknown, RecipeKind.Master, false)], 1)
            };
            page.Checked.Add(10);
            page.CraftTypes.Add(3);
            page.Leave();
            Check(page.Results.Total == 0 && page.Text == "draft query" && page.IngredientText == "material"
                && page.ScrollY == 411 && page.SelectedId == 10 && page.Checked.Contains(10) && page.Dirty);
            Check(page.Due == DateTimeOffset.MinValue);
            page.Reset();
            Check(page.Text == "" && page.IngredientText == "" && page.SelectedId == 0 && !page.SelectedHq
                && page.ScrollY == 0 && page.Checked.Count == 0 && page.CraftTypes.Count == 0 && page.Error is null);
        });
        test("Information entry preserves every browser condition selection and page", () =>
        {
            foreach (var scope in Enum.GetValues<ItemBrowseScope>())
            {
                var state = Create();
                state.Navigate(WorkspaceNavigation.PageForItems(scope));
                state.Query = "[";
                state.BrowseCategory = "旧分类";
                state.BrowseCategoryGroup = 7;
                state.BrowseTag = "旧标签";
                state.BrowseSource = InventorySourceFilter.Retainers;
                state.BrowseOwner = 9;
                state.BrowseContainer = 12001;
                state.BrowseMin = 999;
                state.BrowseStatus = DataQuality.Stale;
                state.BrowsePage = 3;
                state.ItemPage.SelectedKey = new(10);
                state.ItemPage.Checked.Add(new(10));
                state.ItemPage.ScrollY = 411;
                var conditions = state.CurrentItemQuery();
                var revision = state.ItemPage.Revision;
                var events = 0;
                state.ItemInformationRequested += () => events++;
                state.OpenItemInformation(new ItemFact(20, "旧名称", "", false));
                Check(state.Page == WorkspaceNavigation.PageForItems(scope) && state.BrowseScope == scope);
                Check(state.CurrentItemQuery() == conditions && state.ItemPage.Revision == revision);
                Check(state.SelectedKey == new ItemKey(20) && state.SelectedItem!.Name == "木材");
                Check(state.ItemPage.SelectedKey == new ItemKey(10) && state.ItemPage.Checked.Contains(new(10)));
                Check(state.ItemPage.ScrollY == 411 && events == 1);
                state.Navigate(WorkspacePage.Settings);
                state.OpenItemInformation(new ItemFact(10, "原木", "木材", true), true);
                Check(state.Page == WorkspacePage.Settings && state.BrowseScope == scope && events == 2);
            }
        });
        test("Finding held is explicit navigation while later information preserves inventory", () =>
        {
            var state = Create();
            state.FindHeldItem(new(10, true));
            state.Pump();
            var conditions = state.CurrentItemQuery();
            state.OpenItemInformation(new ItemFact(20, "木材", "木材", false));
            Check(state.Page == WorkspacePage.Inventory && state.BrowseScope == ItemBrowseScope.Inventory);
            Check(state.CurrentItemQuery() == conditions && state.SelectedKey == new ItemKey(20));
        });
        test("Delayed browser results do not own independent information identity", () =>
        {
            var state = Create();
            var pending = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            var index = new ItemBrowser([new(99, "旧结果", "", false)], state.Game.Snapshot, [], state.Personal);
            state.InjectBrowse(pending.Task);
            state.OpenItemInformation(new ItemFact(20, "木材", "木材", false));
            pending.SetResult((index, index.Query(new(Scope: ItemBrowseScope.Catalog))));
            state.Pump();
            Check(state.BrowseScope == ItemBrowseScope.Inventory && state.SelectedKey == new ItemKey(20));
        });
        test("Information preserves dirty drafts across cancel failed save discard and HQ navigation", () =>
        {
            var state = Create();
            var root = Path.Combine(Path.GetTempPath(), "af-information-policy-" + Guid.NewGuid().ToString("N"));
            state.InitializeOptimizationHarness();
            try
            {
                var store = state.ConfigureBatchStore(root);
                state.SelectItem(new ItemFact(10, "原木", "木材", true));
                state.Note = "未保存内容";
                state.PolicyDirty = true;
                state.OpenItemInformation(new ItemFact(20, "木材", "木材", false));
                Check(state.SelectedKey == new ItemKey(10));
                Check(state.PendingItemSelection?.Item?.Id == 20 && state.Note == "未保存内容");
                state.CancelItemSelection();
                Check(state.PendingItemSelection is null && state.PolicyDirty && state.SelectedKey == new ItemKey(10));
                state.OpenItemInformation(new ItemFact(20, "木材", "木材", false));
                File.WriteAllText(store.FilePath, """{"schemaVersion":999,"locale":"zh-CN","items":[]}""");
                state.ContinueItemSelection(true);
                Check(state.PendingItemSelection?.Item?.Id == 20 && state.PolicyDirty && state.Note == "未保存内容");
                state.ContinueItemSelection(false);
                Check(state.PendingItemSelection is null && state.SelectedKey == new ItemKey(20) && !state.PolicyDirty);
                state.PolicyDirty = true;
                File.Delete(store.FilePath);
                store.Save(state.Personal);
                state.OpenItemInformation(new ItemFact(10, "原木", "木材", true), true);
                state.ContinueItemSelection(true);
                Check(state.PendingItemSelection is null && state.SelectedKey == new ItemKey(10, true));
            }
            finally
            {
                state.DisposeOptimizationHarness();
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        });
        test("Row selection belongs to browser while independent entry does not change it", () =>
        {
            var state = Create();
            state.SelectItem(new ItemFact(10, "原木", "木材", true));
            state.OpenItemInformation(new ItemFact(20, "木材", "木材", false));
            Check(state.ItemPage.SelectedKey == new ItemKey(10) && state.SelectedKey == new ItemKey(20));
        });
        test("Session related history quality drafts close and role reset are independent", () =>
        {
            var session = new ItemInformationSession();
            var a = new ItemFact(10, "原木", "木材", true);
            var b = new ItemFact(20, "木材", "木材", false);
            session.Reset(3);
            session.Request(a, false, ItemInformationNavigation.Entry, false);
            session.Note = "draft";
            var stamp = session.Stamp;
            session.Request(a, false, ItemInformationNavigation.Entry, true);
            Check(session.Note == "draft" && session.Stamp == stamp && session.Pending is null);
            session.Request(a, true, ItemInformationNavigation.Related, true);
            Check(session.Pending?.Hq == true && session.Key == new ItemKey(10));
            Check(!session.Resolve(true, () => false) && session.Note == "draft");
            Check(session.Resolve(false, () => throw new Exception()) && session.Key == new ItemKey(10, true));
            session.Request(b, false, ItemInformationNavigation.Related, false);
            Check(session.HistoryCount == 2);
            Check(session.Back(k => k.ItemId == 10 ? a : b, false) && session.Key == new ItemKey(10, true));
            Check(session.Back(_ => a, false) && session.Key == new ItemKey(10) && !session.CanGoBack);
            session.Request(null, false, ItemInformationNavigation.Close, true);
            Check(session.IsOpen && session.Pending?.Navigation == ItemInformationNavigation.Close);
            session.CancelPending();
            Check(session.IsOpen && session.Pending is null);
            session.Request(b, false, ItemInformationNavigation.Related, true);
            Check(!session.Resolve(true, () => { session.Reset(4); return true; }));
            Check(!session.IsOpen && session.Scope == 4 && !session.IsCurrent(stamp));
        });
        test("Session history is bounded and missing targets do not consume it", () =>
        {
            var session = new ItemInformationSession();
            for (uint id = 1; id <= 100; id++)
                session.Request(new(id, "item", "", false), false, ItemInformationNavigation.Related, false);
            Check(session.HistoryCount == 64);
            Check(!session.Back(_ => null, false) && session.HistoryCount == 64);
            session.Request(new(1000, "entry", "", false), false, ItemInformationNavigation.Entry, false);
            Check(!session.CanGoBack);
        });
        test("Session policy quality separation uses real personal data and keeps invalid input dirty", () =>
        {
            var data = new PersonalData();
            var item = new ItemFact(10, "原木", "木材", true);
            var session = new ItemInformationSession();
            session.Request(item, false, ItemInformationNavigation.Entry, false);
            session.LoadPolicy(data);
            Check(!session.IsDirty(data));
            session.Note = "NQ note";
            Check(session.IsDirty(data));
            session.Request(item, true, ItemInformationNavigation.Related, false);
            session.LoadPolicy(data);
            Check(session.Note == "" && !session.IsDirty(data));
            session.InputValid = false;
            Check(session.IsDirty(data));
        });
    }
}
