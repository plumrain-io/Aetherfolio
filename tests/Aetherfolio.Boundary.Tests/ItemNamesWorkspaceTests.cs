using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public void AllowItemNames(bool allowed) => SetItemNamesActivity(allowed);
        public CancellationToken InjectItemNames(Task<IReadOnlyList<CatalogItem>> task)
        {
            itemNamesInput = itemCatalog;
            itemNamesTask = task;
            itemNamesCancellation = new();
            return itemNamesCancellation.Token;
        }
        public void DisposeItemNamesForTest()
        {
            disposed = true;
            StopItemNames();
            background.Stop(TimeSpan.FromSeconds(2));
        }
        public void PumpItemNames()
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!ItemNamesReady || ItemsBusy || QuickBusy || OwnedBusy)
            {
                Tick();
                if (timer.Elapsed > TimeSpan.FromSeconds(5))
                    throw new TimeoutException("Pronunciation search did not settle.");
                Task.Delay(1).GetAwaiter().GetResult();
            }
        }
    }
}
static class ItemNamesWorkspaceTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Pronunciation workspace assertion failed.");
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
        test("Idle pronunciation build reissues main quick and owned queries against one game catalog", () =>
        {
            var state = Create();
            state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true,
                SlotPositionKind.Display, [new(0, new ItemKey(10), 5)])];
            state.Query = "ym";
            state.Search();
            state.SearchQuickItems("yuanmu");
            state.SearchOwnedItems("ym");
            state.AllowItemNames(true);
            state.PumpItemNames();
            Check(state.ItemResults.Rows.Single().Item.Id == 10 && state.QuickResults.Rows.Single().Item.Id == 10);
            Check(state.OwnedResults.Rows.Single().Key == new ItemKey(10));
            Check(state.ItemResults.Rows.Single().Item.Name == "原木" && state.Query == "ym");
            var builds = state.Trace.Events.Count(x => x == "items.names.accept");
            state.AllowItemNames(false);
            state.Tick();
            state.AllowItemNames(true);
            state.PumpItemNames();
            Check(state.Trace.Events.Count(x => x == "items.names.accept") == builds);
            state.DisposeItemNamesForTest();
        });
        test("Activity cancels pending pronunciation work discards completed result and idle retries", () =>
        {
            var state = Create();
            var pending = new TaskCompletionSource<IReadOnlyList<CatalogItem>>();
            state.AllowItemNames(true);
            var token = state.InjectItemNames(pending.Task);
            state.AllowItemNames(false);
            Check(token.IsCancellationRequested);
            pending.SetResult(ItemNameSearchIndex.Build([new(99, "错误目录", "", false)]));
            state.Tick();
            Check(!state.ItemNamesReady && !state.ItemNamesFailed);
            state.AllowItemNames(true);
            state.PumpItemNames();
            state.SearchQuickItems("ym");
            state.PumpQuick();
            Check(state.QuickResults.Rows.Single().Item.Id == 10);
            state.DisposeItemNamesForTest();
        });
        test("Main quick and owned searches accept mixed pinyin and leading or repeated wildcard gaps", () =>
        {
            var state = Create();
            state.Storage = [new("current", 0, 0, 35, DataQuality.Fresh, true,
                SlotPositionKind.Display, [new(0, new ItemKey(10), 5)])];
            state.AllowItemNames(true);
            state.PumpItemNames();
            state.Query = "y*mu";
            state.Search();
            state.SearchQuickItems("*yuanm*");
            state.SearchOwnedItems("y**mu");
            state.PumpItemNames();
            Check(state.ItemResults.Rows.Single().Item.Id == 10 && state.QuickResults.Rows.Single().Item.Id == 10);
            Check(state.OwnedResults.Rows.Single().Key == new ItemKey(10));
            Check(state.ItemResults.Rows.Single().Item.Name == "原木" && state.Query == "y*mu");
            state.DisposeItemNamesForTest();
        });
        test("Pronunciation failure is isolated and original name and ID queries remain available", () =>
        {
            var state = Create();
            state.AllowItemNames(true);
            state.InjectItemNames(Task.FromException<IReadOnlyList<CatalogItem>>(new IOException("synthetic")));
            state.Tick();
            Check(state.ItemNamesFailed && !state.ItemNamesReady && state.FailureCount == 0);
            state.SearchQuickItems("10");
            state.PumpQuick();
            Check(state.QuickResults.Rows.Single().Item.Id == 10);
            state.SearchQuickItems("原木");
            state.PumpQuick();
            Check(state.QuickResults.Rows.Single().Item.Id == 10);
            state.Tick();
            Check(state.ItemNamesFailed);
            state.DisposeItemNamesForTest();
        });
        test("Unload cancels pronunciation and a late completed task cannot publish", () =>
        {
            var state = Create();
            var pending = new TaskCompletionSource<IReadOnlyList<CatalogItem>>();
            var token = state.InjectItemNames(pending.Task);
            state.DisposeItemNamesForTest();
            Check(token.IsCancellationRequested);
            pending.SetResult([]);
            state.Tick();
            Check(!state.ItemNamesReady);
        });
    }
}
