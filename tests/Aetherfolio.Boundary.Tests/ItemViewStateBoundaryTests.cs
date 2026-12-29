using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        // 会话与个人数据装载为测试边界；捕获、恢复及写入链接产品实现。
        public void SwitchItemViewForTests(string root, ulong owner)
        {
            FlushItemViewState();
            ReleaseItemViewState();
            session.Observe(owner != 0, owner != 0, owner);
            PersonalScopeRevision++;
            partitions = new(root);
            Personal = owner == 0 ? new() : partitions.OpenCurrent(owner).Load().Data;
            ResetItemFilters(requestBrowse: false);
            LoadItemViewState(owner);
        }
        public bool ItemViewRetainsState => itemViewStore is not null || pendingItemView is not null || persistedItemView is not null;
        public void FinishItemViewForTests()
        {
            FlushItemViewState();
            ReleaseItemViewState();
            SetItemBrowserActive(false);
            background.Stop(TimeSpan.FromSeconds(2));
        }
    }
}

static class ItemViewStateBoundaryTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item view boundary assertion failed.");
    }
    private static void WithState(Action<Workspace, CharacterDataPartition, string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-view-boundary-" + Guid.NewGuid().ToString("N"));
        var state = new Workspace();
        try
        {
            run(state, new(root), root);
        }
        finally
        {
            state.FinishItemViewForTests();
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
    public static void Register(Action<string, Action> test)
    {
        test("Item view restores matching page and records the actual page clamped by latest result", () => WithState((state, parts, root) =>
        {
            var query = new ItemBrowseQuery("10", ItemBrowseScope.Catalog, Page: 5, OwnedOnly: true);
            var store = parts.OpenItemView(1);
            store.Save(ItemBrowseFilter.FromQuery(query), ItemViewPageCursor.Capture(query));
            state.Navigate(WorkspacePage.Catalog);
            state.SwitchItemViewForTests(root, 1);
            Check(state.BrowsePage == 5);
            state.Pump();
            state.FlushItemViewState();
            Check(state.ItemResults.Total == 1 && state.BrowsePage == 0 && store.Load().Cursor!.Page == 0);
        }));
        test("Item view page capture follows pagination and resets before capturing changed query", () => WithState((state, parts, root) =>
        {
            state.SwitchItemViewForTests(root, 1);
            state.Query = "10";
            state.BrowsePage = 7;
            state.BrowseItems(false);
            state.FlushItemViewState();
            Check(parts.OpenItemView(1).Load().Cursor!.Page == 7);
            state.Query = "changed";
            state.BrowseItems();
            state.FlushItemViewState();
            var loaded = parts.OpenItemView(1).Load();
            Check(state.BrowsePage == 0 && loaded.Cursor!.Page == 0 && loaded.Filter!.Text == "changed");
        }));
        test("Item view page cannot cross a changed held-only scope or character boundary", () =>
        {
            foreach (var boundary in new[] { "scope", "held", "character" })
                WithState((state, parts, root) =>
            {
                var query = new ItemBrowseQuery("10", ItemBrowseScope.Catalog, Page: 4, OwnedOnly: true);
                parts.OpenItemView(1).Save(ItemBrowseFilter.FromQuery(query), ItemViewPageCursor.Capture(query));
                state.Navigate(boundary == "scope" ? WorkspacePage.Inventory : WorkspacePage.Catalog);
                if (boundary == "held")
                    state.CatalogOwnedOnly.Set(false);
                state.BrowsePage = 8;
                state.SwitchItemViewForTests(root, boundary == "character" ? 2ul : 1ul);
                Check(state.BrowsePage == 0);
            });
        });
        test("Item view explicit filter reset clears page even without submitting a query", () => WithState((state, _, root) =>
        {
            state.SwitchItemViewForTests(root, 1);
            state.BrowsePage = 9;
            state.ResetItemFilters(requestBrowse: false);
            Check(state.BrowsePage == 0);
        }));
        test("Item view restore does not navigate away from recipe or achievement page", () =>
        {
            foreach (var page in new[] { WorkspacePage.Goals, WorkspacePage.Achievements })
                WithState((state, parts, root) =>
                {
                    var filter = new ItemBrowseFilter("灵银", ItemBrowseScope.Catalog, Quality: ItemQualityFilter.Hq,
                        Options: new(Equippable: true, MaxLevel: 90), UseRegex: true);
                    parts.OpenItemView(1).Save(filter);
                    state.Navigate(page);
                    state.SwitchItemViewForTests(root, 1);
                    Check(state.Page == page && state.Query == "灵银" && state.BrowseQuality == ItemQualityFilter.Hq
                        && state.SearchOptions == filter.Options);
                });
        });
        test("Item view restored scope follows active item page and never restores retainer alias", () =>
        {
            foreach (var scope in Enum.GetValues<ItemBrowseScope>())
                WithState((state, parts, root) =>
                {
                    parts.OpenItemView(1).Save(new("10", ItemBrowseScope.Personal, Source: InventorySourceFilter.Retainers,
                        Container: 10000, UseRegex: true));
                    state.Navigate(WorkspaceNavigation.PageForItems(scope));
                    state.BrowseOwner = 9;
                    state.SwitchItemViewForTests(root, 1);
                    Check(state.BrowseScope == scope && state.IsItemPage && state.BrowseOwner == 0
                        && state.BrowseContainer == 10000 && state.Query == "10" && state.BrowsePage == 0);
                });
        });
        test("Item view restore preserves saved catalog owned-only preference", () =>
        {
            foreach (var owned in new[] { false, true })
                WithState((state, parts, root) =>
                {
                    parts.OpenItemView(1).Save(new("10", ItemBrowseScope.Catalog, Quality: ItemQualityFilter.Hq));
                    state.Navigate(WorkspacePage.Catalog);
                    state.CatalogOwnedOnly.Set(owned);
                    state.SwitchItemViewForTests(root, 1);
                    Check(state.CatalogOwnedOnly.Value == owned);
                });
        });
        test("Item view captures browsed state and writes only on flush with duplicate writes suppressed", () => WithState((state, parts, root) =>
        {
            state.SwitchItemViewForTests(root, 1);
            var store = parts.OpenItemView(1);
            state.Query = "10";
            state.BrowseOwner = 7;
            state.BrowseItems();
            Check(!File.Exists(store.FilePath));
            state.Query = "not submitted";
            state.FlushItemViewState();
            Check(store.Load().Filter!.Text == "10");
            var stamp = DateTime.UtcNow.AddHours(-1);
            File.SetLastWriteTimeUtc(store.FilePath, stamp);
            state.FlushItemViewState();
            Check(File.GetLastWriteTimeUtc(store.FilePath) == stamp && !File.Exists(store.BackupPath));
        }));
        test("Item view switch writes pending old state only to old role and new role starts clean", () => WithState((state, parts, root) =>
        {
            state.SwitchItemViewForTests(root, 1);
            state.Query = "角色一";
            state.BrowseItems();
            state.SwitchItemViewForTests(root, 2);
            Check(parts.OpenItemView(1).Load().Filter!.Text == "角色一" && state.Query.Length == 0
                && parts.OpenItemView(2).Load().Filter is null);
            state.Query = "角色二";
            state.BrowseItems();
            state.FlushItemViewState();
            state.SwitchItemViewForTests(root, 1);
            Check(state.Query == "角色一" && parts.OpenItemView(2).Load().Filter!.Text == "角色二");
        }));
        test("Item view logout releases view state and cannot write new anonymous changes", () => WithState((state, parts, root) =>
        {
            state.SwitchItemViewForTests(root, 1);
            state.Query = "old";
            state.BrowseItems();
            state.SwitchItemViewForTests(root, 0);
            Check(!state.ItemViewRetainsState);
            state.Query = "anonymous";
            state.BrowseItems();
            state.FlushItemViewState();
            Check(parts.OpenItemView(1).Load().Filter!.Text == "old");
        }));
        test("Item view clears deleted tags but preserves existing registered tags", () =>
        {
            foreach (var exists in new[] { false, true })
                WithState((state, parts, root) =>
                {
                    parts.OpenCurrent(1).Save(new()
                    {
                        TagDefinitions = exists ? [new(Guid.NewGuid(), "整理")] : []
                    });
                    parts.OpenItemView(1).Save(new(Tag: "整理"));
                    state.SwitchItemViewForTests(root, 1);
                    Check(state.BrowseTag == (exists ? "整理" : ""));
                });
        });
        test("Item view corrupt or future files do not prevent personal data or browsing and remain untouched", () =>
        {
            foreach (var future in new[] { false, true })
                WithState((state, parts, root) =>
                {
                    parts.OpenCurrent(1).Save(new()
                    {
                        TagDefinitions = [new(Guid.NewGuid(), "保留")]
                    });
                    var store = parts.OpenItemView(1);
                    store.Save(new("old"));
                    var broken = future ? File.ReadAllText(store.FilePath).Replace("\"schemaVersion\":1", "\"schemaVersion\":2") : "{";
                    File.WriteAllText(store.FilePath, broken);
                    state.SwitchItemViewForTests(root, 1);
                    Check(!state.ItemViewRetainsState && state.Personal.TagDefinitions.Single().Name == "保留");
                    state.Query = "10";
                    state.BrowseItems();
                    state.Pump();
                    state.FlushItemViewState();
                    Check(state.ItemResults.Total == 1 && File.ReadAllText(store.FilePath) == broken);
                });
        });
        test("Item view invalid range edits keep last usable snapshot and page release frees result objects", () => WithState((state, parts, root) =>
        {
            state.SwitchItemViewForTests(root, 1);
            state.Query = "10";
            state.BrowseItems();
            state.Pump();
            state.BrowseMin = 10;
            state.BrowseMax = 1;
            state.BrowseItems();
            state.FlushItemViewState();
            Check(parts.OpenItemView(1).Load().Filter!.MinQuantity is null);
            state.SetItemBrowserActive(false);
            Check(!state.ItemBrowserRetainsDerivedInputs && state.ItemViewRetainsState);
        }));
    }
}
