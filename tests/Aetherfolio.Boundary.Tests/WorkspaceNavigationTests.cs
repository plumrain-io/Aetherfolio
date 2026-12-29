using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

static class WorkspaceNavigationTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Workspace navigation assertion failed.");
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
        PageNavigationHistoryTests.Register(test);
        test("Item page sizes belong to their page and reach the bounded query without navigation resets", () =>
        {
            var state = Create();
            state.Navigate(WorkspacePage.Catalog);
            state.ItemPage.PageSize = 100;
            state.BrowsePage = 4;
            Check(state.CurrentItemQuery().PageSize == 100 && state.CurrentItemQuery().Page == 4);
            state.Navigate(WorkspacePage.Personal);
            Check(state.ItemPage.PageSize == 30);
            state.ItemPage.PageSize = 60;
            state.Navigate(WorkspacePage.Catalog);
            Check(state.ItemPage.PageSize == 100 && state.BrowsePage == 4);
        });
        test("Every item page transition keeps page identity and query scope together", () =>
        {
            foreach (var from in Enum.GetValues<ItemBrowseScope>())
                foreach (var to in Enum.GetValues<ItemBrowseScope>())
                {
                    var state = Create();
                    state.Navigate(WorkspaceNavigation.PageForItems(from));
                    state.Query = "10";
                    state.BrowseSource = InventorySourceFilter.Retainers;
                    state.BrowseOwner = 3;
                    state.BrowseContainer = 10000;
                    state.Navigate(WorkspaceNavigation.PageForItems(to));
                    Check(state.IsItemPage && state.Page == WorkspaceNavigation.PageForItems(to) && state.BrowseScope == to);
                    Check(state.Query == (from == to ? "10" : ""));
                    if (from != to)
                        Check(state.BrowseSource == (to == ItemBrowseScope.Catalog ? InventorySourceFilter.All : InventorySourceFilter.Current)
                            && state.BrowseOwner == 0 && state.BrowseContainer is null);
                    else
                        Check(state.BrowseSource == InventorySourceFilter.Retainers && state.BrowseOwner == 3 && state.BrowseContainer == 10000);
                }
        });
        test("Leaving item pages remembers their scope without changing filters or selection", () =>
        {
            foreach (var scope in Enum.GetValues<ItemBrowseScope>())
            {
                var state = Create();
                state.Navigate(WorkspaceNavigation.PageForItems(scope));
                state.SelectItem(new(10, "原木", "木材", true), true);
                state.Query = "原木";
                state.BrowseTag = "保留";
                state.BrowseOwner = 4;
                foreach (var page in new[] { WorkspacePage.Overview, WorkspacePage.InventoryOptimization, WorkspacePage.Goals,
                    WorkspacePage.Retainers, WorkspacePage.Tags, WorkspacePage.Filters, WorkspacePage.Settings })
                {
                    Check(state.Navigate(page) && state.Page == page && !state.IsItemPage && state.BrowseScope == scope);
                    Check(state.Query == "原木" && state.BrowseTag == "保留" && state.BrowseOwner == 4);
                    Check(state.SelectedKey == new ItemKey(10, true));
                }
            }
        });
        test("Invalid page targets are rejected without changing the current page or item query", () =>
        {
            var state = Create();
            state.Navigate(WorkspacePage.Personal);
            state.Query = "10";
            var result = state.ItemResults;
            Check(!state.Navigate((WorkspacePage)(-1)) && !state.Navigate((WorkspacePage)999));
            Check(state.Page == WorkspacePage.Personal && state.BrowseScope == ItemBrowseScope.Personal && state.Query == "10");
            Check(ReferenceEquals(result, state.ItemResults));
        });
        test("Late results from another item page cannot overwrite a new page query", () =>
        {
            foreach (var scope in Enum.GetValues<ItemBrowseScope>().Where(x => x != ItemBrowseScope.Inventory))
            {
                var state = Create();
                state.Navigate(WorkspacePage.Inventory);
                state.Personal.GetOrCreate(new(10)).Note = "测试标记";
                state.ReplacePersonalForBatch();
                state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display, [new(0, new ItemKey(10), 5)])];
                state.Pump(); // 先让真实索引接收新策略/库存，再注入属于该版本的迟到查询。
                var pending = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
                var oldIndex = new ItemBrowser([new(99, "旧库存", "", false)], state.Game.Snapshot, [], state.Personal);
                state.InjectBrowse(pending.Task);
                state.Navigate(WorkspaceNavigation.PageForItems(scope));
                state.Query = "10";
                state.BrowseItems();
                pending.SetResult((oldIndex, oldIndex.Query(new(Scope: ItemBrowseScope.Catalog))));
                state.Pump();
                Check(state.Page == WorkspaceNavigation.PageForItems(scope) && state.BrowseScope == scope);
                Check(state.ItemResults.Rows.Single().Key == new ItemKey(10) && state.Trace.Events.Contains("items.browse.discard"));
            }
        });
        test("Navigating away cancels delayed automatic selection while an uninterrupted search still selects", () =>
        {
            foreach (var leave in new[] { false, true })
            {
                var state = Create();
                state.Query = "20";
                state.Search();
                state.Tick(); // 启动真实查询；结果只能在下一次更新接收。
                if (leave)
                    state.Navigate(WorkspacePage.Settings);
                state.Pump();
                Check(state.Page == (leave ? WorkspacePage.Settings : WorkspacePage.Catalog));
                Check(leave ? state.SelectedItem is null : state.SelectedKey == new ItemKey(20));
            }
        });
        test("Saved filters dispatch to their exact item page and restore their own conditions", () =>
        {
            foreach (var scope in Enum.GetValues<ItemBrowseScope>())
            {
                var state = Create();
                state.Personal.GetOrCreate(new(10, true)).Note = "测试标记";
                state.ReplacePersonalForBatch();
                state.Game.Snapshot = new("test", "mock", DataQuality.Fresh, new Dictionary<ItemKey, long> { [new(10, true)] = 2 }, true);
                state.Game.Locations = [new(new(10, true))];
                state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display, [new(0, new ItemKey(10, true), 2)])];
                var saved = SavedItemFilterRegistry.Create(state.Personal, "测试筛选", ItemBrowseFilter.FromQuery(
                    new(Text: "10", Scope: scope, Quality: ItemQualityFilter.Hq, Source: InventorySourceFilter.All)));
                state.FindHeldItem(new(20));
                state.Navigate(WorkspacePage.Filters);
                state.BrowseCategory = "旧分类";
                state.BrowseOwner = 7;
                Check(state.ApplySavedFilter(saved.Id));
                state.Pump();
                Check(state.Page == WorkspaceNavigation.PageForItems(scope) && state.BrowseScope == scope);
                Check(state.Query == "10" && state.BrowseQuality == ItemQualityFilter.Hq && state.BrowseSource == InventorySourceFilter.All);
                Check(state.BrowseCategory.Length == 0 && state.BrowseOwner == 0 && state.SelectedItem is null);
                Check(state.ItemResults.Rows.Single().Key == new ItemKey(10, true));
            }
        });
        test("Saved filter draft and missing-target rejection leave navigation unchanged", () =>
        {
            var state = Create();
            var saved = SavedItemFilterRegistry.Create(state.Personal, "测试筛选", ItemBrowseFilter.FromQuery(new(Scope: ItemBrowseScope.Catalog)));
            state.Navigate(WorkspacePage.Tags);
            state.Query = "保留条件";
            state.PolicyDirty = true;
            Check(!state.ApplySavedFilter(saved.Id) && state.Page == WorkspacePage.Tags && state.Query == "保留条件");
            state.PolicyDirty = false;
            Check(!state.ApplySavedFilter(Guid.NewGuid()) && state.Page == WorkspacePage.Tags && state.Query == "保留条件");
        });
        test("Saved equipment conditions restore together and independent details preserve them", () =>
        {
            var state = Create();
            state.Game.ReadCatalog = () => [
                new(10, "无孔戒指", "戒指", true, Facts: new(90, 600, 2, 0, true, false, true, true,
                    Equipment: new((1u << (int)ItemEquipmentSlot.LeftFinger) | (1u << (int)ItemEquipmentSlot.RightFinger), 0, false))),
                new(20, "制作头饰", "头部", false, Facts: new(90, 600, 2, 0, true, false, true, true,
                    Equipment: new(1u << (int)ItemEquipmentSlot.Head, 2, true)))];
            state.LoadItemCatalog();
            state.Pump();
            var options = new ItemSearchOptions(MinLevel: 80, MaxLevel: 90, Equippable: true,
                MinMateriaSlots: 0, MaxMateriaSlots: 0, AdvancedMelding: false);
            var saved = SavedItemFilterRegistry.Create(state.Personal, "无孔戒指", new(Scope: ItemBrowseScope.Catalog,
                Quality: ItemQualityFilter.Hq, Options: options));
            state.SearchOptions = new(Equippable: true, MinMateriaSlots: 2, AdvancedMelding: true);
            Check(state.ApplySavedFilter(saved.Id));
            state.Pump();
            Check(state.SearchOptions == options && state.ItemResults.Rows.Single().Key == new ItemKey(10, true));
            Check(!state.CatalogOwnedOnly.Value);
            state.OpenItemInformation(new Aetherfolio.Game.ItemFact(20, "制作头饰", "头部", false));
            state.Pump();
            Check(state.Page == WorkspacePage.Catalog && state.SearchOptions == options
                && state.ItemResults.Rows.Single().Key == new ItemKey(10, true) && state.SelectedKey == new ItemKey(20));
            Check(state.ApplySavedFilter(saved.Id));
            state.Pump();
            state.ResetItemFilters();
            state.Pump();
            Check(state.SearchOptions == new ItemSearchOptions());
        });
        test("Left category choices own equipment scope and preserve only applicable child conditions", () =>
        {
            var state = Create();
            state.Game.ReadCatalog = () => [
                new(10, "头饰", "头部", false, Facts: new(90, 600, 2, 0, true, false, true, true), NativeCategory: new(1, "头部", 3, 1, 0, "")),
                new(20, "戒指", "戒指", false, Facts: new(80, 600, 2, 0, true, false, true, true), NativeCategory: new(2, "戒指", 4, 1, 0, "")),
                new(30, "木材", "木材", false, Facts: new(1, 1, 1, 0, true, false, false, false), NativeCategory: new(3, "木材", 6, 1, 0, "")) ];
            state.LoadItemCatalog();
            state.Pump();
            state.Navigate(WorkspacePage.Catalog);
            state.SelectItemCategory(null, "", true);
            Check(state.SearchOptions.Equippable == true && state.BrowseCategoryGroup is null && state.BrowseCategory == "");
            state.SearchOptions = new(Equippable: true, MinLevel: 80, MaxLevel: 90, MinMateriaSlots: 0,
                MaxMateriaSlots: 2, AdvancedMelding: true, Tradable: true, MinItemLevel: 500);
            var equipment = state.SearchOptions;
            state.SelectItemCategory(3, "头部");
            Check(state.SearchOptions == equipment);
            state.SelectItemCategory(4, "戒指");
            Check(state.SearchOptions == equipment);
            var saved = SavedItemFilterRegistry.Create(state.Personal, "戒指条件", ItemBrowseFilter.FromQuery(state.CurrentItemQuery()));
            state.SelectItemCategory(6, "木材");
            Check(state.BrowseCategoryGroup == 6 && state.BrowseCategory == "木材"
                && state.SearchOptions == new ItemSearchOptions(Tradable: true, MinItemLevel: 500));
            state.SelectItemCategory(null, "", false);
            Check(state.BrowseCategoryGroup is null && state.BrowseCategory == "" && state.SearchOptions.Equippable == false);
            Check(state.ApplySavedFilter(saved.Id) && state.BrowseCategoryGroup == 4 && state.BrowseCategory == "戒指" && state.SearchOptions == equipment);
            state.SelectItemCategory(null, "");
            Check(state.BrowseCategoryGroup is null && state.BrowseCategory == ""
                && state.SearchOptions == new ItemSearchOptions(Tradable: true, MinItemLevel: 500));
            state.ResetItemFilters();
            Check(state.SearchOptions == new ItemSearchOptions());
        });
        test("Equippable parent selects every equipment subtype and clears inactive child conditions", () =>
        {
            var state = Create();
            state.Game.ReadCatalog = () => [
                new(10, "制作头饰", "头部", false, Facts: new(90, 600, 2, 0, true, false, true, true,
                    Equipment: new(1u << (int)ItemEquipmentSlot.Head, 2, true))),
                new(20, "无孔戒指", "戒指", false, Facts: new(80, 600, 2, 0, true, false, true, true,
                    Equipment: new(1u << (int)ItemEquipmentSlot.RightFinger, 0, false))),
                new(30, "未知部位装备", "防具", false, Facts: new(90, 600, 2, 0, true, false, true, true)),
                new(40, "材料", "木材", false, Facts: new(1, 1, 1, 0, true, false, false, false)),
                new(50, "未知物品", "", false)];
            state.LoadItemCatalog();
            state.Pump();
            state.Navigate(WorkspacePage.Catalog);
            uint[] Query(ItemSearchOptions options)
            {
                state.SearchOptions = options;
                state.BrowseItems();
                state.Pump();
                return state.ItemResults.Rows.Select(x => x.Key.ItemId).Order().ToArray();
            }
            Check(Query(new(Equippable: true)).SequenceEqual(new uint[] { 10, 20, 30 }));
            Check(Query(new(Equippable: true, MinLevel: 85, MaxLevel: 90)).SequenceEqual(new uint[] { 10, 30 }));
            Check(Query(new(Equippable: true, MinLevel: 1, MaxLevel: 80)).SequenceEqual(new uint[] { 20 }));
            Check(Query(new(Equippable: true, MinLevel: 85, MaxLevel: 90, MinMateriaSlots: 2,
                MaxMateriaSlots: 2, AdvancedMelding: true)).SequenceEqual(new uint[] { 10 }));
            Check(Query(state.SearchOptions with
            {
                Equippable = false,
                Tradable = true
            }).SequenceEqual(new uint[] { 40 }));
            Check(state.SearchOptions == new ItemSearchOptions(Equippable: false, Tradable: true));
            Check(Query(state.SearchOptions with
            {
                Equippable = true
            }).SequenceEqual(new uint[] { 10, 20, 30 }));
            Check(Query(new(Equippable: true, MinLevel: 80, MaxLevel: 80,
                MaxMateriaSlots: 0))
                .SequenceEqual(new uint[] { 20 }));
            Check(Query(state.SearchOptions with
            {
                Equippable = null
            }).SequenceEqual(new uint[] { 10, 20, 30, 40, 50 }));
            Check(state.SearchOptions == new ItemSearchOptions());
            Query(new(Equippable: true, MinLevel: 85, MaxLevel: 90, MinItemLevel: 500, MaxItemLevel: 650, Tradable: true));
            Check(Query(state.SearchOptions with
            {
                Equippable = null
            }).SequenceEqual(new uint[] { 10, 20, 30 }));
            Check(state.SearchOptions == new ItemSearchOptions(MinItemLevel: 500, MaxItemLevel: 650, Tradable: true));
            foreach (var (options, expected) in new (ItemSearchOptions, uint[])[]
            {
                (new(), [10, 20, 30, 40, 50]), (new(Equippable: true), [10, 20, 30]), (new(Equippable: false), [40])
            })
            {
                var saved = SavedItemFilterRegistry.Create(state.Personal, "范围" + state.Personal.SavedFilters.Count,
                    new(Scope: ItemBrowseScope.Catalog, Options: options));
                Query(new(Equippable: true, MinMateriaSlots: 2));
                Check(state.ApplySavedFilter(saved.Id));
                state.Pump();
                Check(state.SearchOptions == options && state.ItemResults.Rows.Select(x => x.Key.ItemId).Order().SequenceEqual(expected));
            }
        });
    }
}
