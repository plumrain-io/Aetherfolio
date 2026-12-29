using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

static class ItemSearchSubmissionTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item search submission assertion failed.");
    }
    private static Workspace Create(IReadOnlyList<CatalogItem>? catalog = null)
    {
        var state = new Workspace();
        state.Navigate(WorkspacePage.Catalog);
        state.Game.ReadCatalog = () => catalog ?? [new(10, "原木", "木材", true), new(20, "HQ原木", "木材", false),
            new(30, "原木HQ", "木材", true)];
        state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display,
            [new(0, new ItemKey(10), 5), new(1, new ItemKey(10, true), 2), new(2, new ItemKey(30, true), 1)])];
        state.LoadItemCatalog();
        state.Pump();
        return state;
    }
    public static void Register(Action<string, Action> test)
    {
        test("Lowercase HQ remains part of a pinyin query while an uppercase HQ suffix filters quality", () =>
        {
            var state = Create([new(10, "优惠券", "杂货", true), new(20, "雨伞", "杂货", false)]);
            state.BrowseQuality = ItemQualityFilter.Any;
            state.AllowItemNames(true);
            state.PumpItemNames();
            state.Query = "yhq";
            state.SubmitItemSearch();
            state.Pump();
            Check(state.Query == "yhq" && state.BrowseQuality == ItemQualityFilter.Any
                && state.ItemResults.Total == 1 && state.ItemResults.Rows.Single().Item.Name == "优惠券");

            state.Query = "y";
            state.SubmitItemSearch();
            state.Pump();
            Check(state.BrowseQuality == ItemQualityFilter.Any && state.ItemResults.Total == 2);

            state.Query = "yHQ";
            state.SubmitItemSearch();
            state.Pump();
            Check(state.Query == "y" && state.BrowseQuality == ItemQualityFilter.Hq
                && state.ItemResults.Total == 1 && state.ItemResults.Rows.Single().Key == new ItemKey(10, true));
        });
        test("Find held without HQ includes both qualities and HQ navigation restricts explicitly", () =>
        {
            var state = Create();
            state.FindHeldItem(new(10));
            state.Pump();
            Check(state.BrowseQuality == ItemQualityFilter.Any && state.ItemResults.Total == 2
                && state.ItemResults.Rows.Any(x => x.Key.IsHQ) && state.ItemResults.Rows.Any(x => !x.Key.IsHQ));
            state.FindHeldItem(new(10, true));
            state.Pump();
            Check(state.BrowseQuality == ItemQualityFilter.Hq && state.ItemResults.Rows.Single().Key == new ItemKey(10, true));
            state.Query = "^原木$";
            state.SubmitItemSearch();
            state.Pump();
            Check(state.BrowseQuality == ItemQualityFilter.Any && state.ItemResults.Total == 2);
            state.Query = "10 HQ";
            state.SubmitItemSearch();
            state.Pump();
            Check(state.BrowseQuality == ItemQualityFilter.Hq && state.ItemResults.Rows.Single().Key.IsHQ);
            state.BrowseItems(false);
            state.Pump();
            Check(state.BrowseQuality == ItemQualityFilter.Hq);
        });
        test("Owned explicit unsuffixed query clears previous HQ but refresh preserves manual quality", () =>
        {
            var state = Create();
            state.SearchOwnedItems("10 HQ");
            state.PumpOwned();
            Check(state.OwnedQuality == ItemQualityFilter.Hq && state.OwnedResults.Rows.Single().Key.IsHQ);
            state.SearchOwnedItems("10");
            state.PumpOwned();
            Check(state.OwnedQuality == ItemQualityFilter.Any && state.OwnedResults.Total == 2);
            state.OwnedQuality = ItemQualityFilter.Nq;
            state.SearchOwnedItems();
            state.PumpOwned();
            Check(state.OwnedQuality == ItemQualityFilter.Nq && !state.OwnedResults.Rows.Single().Key.IsHQ);
        });
        test("Main HQ submission keeps regex exact ID and visible game metadata with quality identity", () =>
        {
            var state = Create();
            state.Query = "^原木$ HQ";
            state.SubmitItemSearch();
            state.Pump();
            Check(state.Query == "^原木$" && state.BrowseQuality == ItemQualityFilter.Hq && !state.CatalogOwnedOnly.Value);
            var row = state.ItemResults.Rows.Single();
            Check(row.Key == new ItemKey(10, true) && row.Item.Name == "原木" && row.Item.Category == "木材");
            state.Query = "10 HQ";
            state.Search();
            state.Pump();
            Check(state.Query == "10" && state.Selected == new ItemKey(10, true));
            state.BrowseQuality = ItemQualityFilter.Nq;
            state.Query = "hq";
            state.SubmitItemSearch();
            state.Pump();
            Check(state.Query == "hq" && state.BrowseQuality == ItemQualityFilter.Nq
                && state.ItemResults.Rows.All(x => !x.Key.IsHQ) && state.ItemResults.Total == 2);
        });
        test("Main refresh does not parse a normalized HQ-ending name again or override manual quality", () =>
        {
            var state = Create();
            state.Query = "原木HQHQ";
            state.SubmitItemSearch();
            state.Pump();
            Check(state.Query == "原木HQ" && state.ItemResults.Rows.Single().Key == new ItemKey(30, true));
            state.Storage = state.Storage.ToArray();
            state.Pump();
            state.BrowsePage = 5;
            state.BrowseItems(false);
            state.Pump();
            Check(state.Query == "原木HQ" && state.ItemResults.Rows.Single().Key == new ItemKey(30, true));
            state.BrowseQuality = ItemQualityFilter.Nq;
            state.BrowseItems();
            state.Pump();
            Check(state.Query == "原木HQ" && state.ItemResults.Rows.Single().Key == new ItemKey(30));
        });
        test("Quick HQ query is independent keeps link identity across refresh and resets per session", () =>
        {
            var state = Create();
            state.Query = "主页面";
            state.OwnedQuality = ItemQualityFilter.Nq;
            state.SearchQuickItems("10 HQ");
            state.PumpQuick();
            var row = state.QuickResults.Rows.Single();
            Check(state.QuickQuery == "10" && state.QuickQuality == ItemQualityFilter.Hq && row.Key == new ItemKey(10, true));
            state.RequestItemLink(row.Key);
            state.TickLinks();
            Check(state.PrintedLinks.Single() == new ItemKey(10, true));
            Check(state.Query == "主页面" && state.OwnedQuality == ItemQualityFilter.Nq && state.BrowseQuality == ItemQualityFilter.Any);
            state.SearchQuickItems("原木HQHQ");
            state.PumpQuick();
            state.LoadItemCatalog();
            state.Pump();
            state.SearchQuickItems(resetPage: false);
            state.PumpQuick();
            Check(state.QuickQuery == "原木HQ" && state.QuickResults.Rows.Single().Key == new ItemKey(30, true));
            state.QuickQuality = ItemQualityFilter.Nq;
            state.SearchQuickItems("HQ");
            state.PumpQuick();
            Check(state.QuickQuery == "HQ" && state.QuickQuality == ItemQualityFilter.Nq && state.QuickResults.Total == 2);
            state.SearchQuickItems("10 HQ");
            state.PumpQuick();
            state.ResetQuickForSession();
            state.PumpQuick();
            Check(state.QuickQuery == "" && state.QuickQuality == ItemQualityFilter.Nq && state.QuickResults.Total == 0);
        });
        test("Quick quality change rejects pending results from the previous quality", () =>
        {
            var state = Create();
            state.SearchQuickItems("10");
            state.PumpQuick();
            var index = new ItemBrowser(state.Game.ReadCatalog(), state.Game.Snapshot, [], new());
            var oldPage = state.QuickResults;
            var pending = new TaskCompletionSource<(ItemBrowser, ItemBrowsePage)>();
            state.InjectQuick(pending.Task);
            state.SearchQuickItems("10 HQ");
            pending.SetResult((index, oldPage));
            state.PumpQuick();
            Check(state.QuickResults.Rows.Single().Key == new ItemKey(10, true) && state.Trace.Events.Contains("items.quick.discard"));
        });
        test("Owned HQ submission filters holdings without reparsing refresh or changing other windows", () =>
        {
            var state = Create();
            state.SearchQuickItems("20");
            state.PumpQuick();
            state.SearchOwnedItems("^原木$ HQ");
            state.PumpOwned();
            Check(state.OwnedQuery == "^原木$" && state.OwnedQuality == ItemQualityFilter.Hq
                && state.OwnedResults.Rows.Single().Key == new ItemKey(10, true));
            Check(state.OwnedResults.Rows.Single().Count.Quantity == 2 && state.QuickQuery == "20" && state.BrowseQuality == ItemQualityFilter.Any);
            state.SearchOwnedItems("30 HQ");
            state.PumpOwned();
            Check(state.OwnedResults.Rows.Single().Key == new ItemKey(30, true));
            state.SearchOwnedItems("原木HQHQ");
            state.PumpOwned();
            state.Storage = state.Storage.ToArray();
            state.PumpOwned();
            state.OwnedPage = 5;
            state.SearchOwnedItems(resetPage: false);
            state.PumpOwned();
            Check(state.OwnedQuery == "原木HQ" && state.OwnedResults.Rows.Single().Key == new ItemKey(30, true));
            state.OwnedQuality = ItemQualityFilter.Any;
            state.SearchOwnedItems("hq");
            state.PumpOwned();
            Check(state.OwnedQuery == "hq" && state.OwnedQuality == ItemQualityFilter.Any
                && state.OwnedResults.Rows.Single().Key == new ItemKey(30, true));
            state.ResetOwnedForSession();
            state.PumpOwned();
            Check(state.OwnedQuery == "" && state.OwnedQuality == ItemQualityFilter.Any);
        });
    }
}
