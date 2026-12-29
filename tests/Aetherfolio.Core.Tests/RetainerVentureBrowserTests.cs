using System.Collections;
using System.Runtime.CompilerServices;

using Aetherfolio.Core;

internal static class RetainerVentureBrowserTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Retainer venture browser assertion failed.");
    }
    private static ItemVentureSource Task(uint id = 1, uint item = 10, int level = 10, uint job = 16, bool known = true)
        => new(id, item, "job", level, 1, 60, 0, 30, [5, 10])
        {
            ClassJobIds = [job],
            JobRequirementsKnown = known
        };
    private static ItemKnowledgeIndex Knowledge(params ItemVentureSource[] tasks) => new([], [], ventures: tasks);
    private static RetainerVentureQuery Scope(byte job = 16, byte level = 10, string text = "")
        => new(text, true, new(job, level));
    private static CatalogItem Item(uint id = 10, string name = "灵银块") => new(id, name, "", true);

    public static void Register(Action<string, Action> test)
    {
        test("Venture view follows job and level updates for the same selected retainer", () =>
        {
            var browser = new RetainerVentureBrowser(new TestClock());
            var knowledge = Knowledge(Task(), Task(2, 20, 20), Task(3, 30, 1, 17));
            CatalogItem[] items = [Item(), Item(20), Item(30)];
            Check(browser.Query(knowledge, items, 0, Scope()).Rows.Select(x => x.Source.TaskId).SequenceEqual([1u]));
            Check(browser.Query(knowledge, items, 0, Scope(level: 20)).Rows.Select(x => x.Source.TaskId).SequenceEqual([1u, 2u]));
            Check(browser.Query(knowledge, items, 0, Scope(17, 20)).Rows.Single().Source.TaskId == 3);
            Check(browser.Query(knowledge, items, 0, Scope(level: 1)).Rows.Count == 0);
        });
        test("Venture eligibility requires known job and level without guessing equipment or unlocks", () =>
        {
            var browser = new RetainerVentureBrowser(new TestClock());
            var tasks = new[] { Task() with { RequiredGathering = 9999 }, Task(2, known: false),
                Task(3, job: 17), Task(4, level: 11) };
            var knowledge = Knowledge(tasks);
            CatalogItem[] items = [Item()];
            var result = browser.Query(knowledge, items, 0, Scope());
            Check(result.Rows.Single().Source.RequiredGathering == 9999);
            Check(result.Rows.Select(x => x.Source.TaskId).SequenceEqual(
                RetainerVentureCatalog.ForRetainer(tasks, new(16, 10)).Select(x => x.TaskId)));
            Check(browser.Query(knowledge, items, 0, new()).Rows.Count == 4);
            Check(browser.Query(knowledge, items, 0, new(LimitToRetainer: true)).Rows.Count == 0);
            Check(browser.Query(knowledge, items, 0, Scope(8)).Rows.Count == 0);
        });
        test("Venture empty and unknown results are cached and avoid repeated catalog enumeration", () =>
        {
            var browser = new RetainerVentureBrowser(new TestClock());
            var knowledge = Knowledge(Task());
            var items = new CountingCatalog([Item(20)]);
            var unknown = new RetainerVentureQuery(LimitToRetainer: true);
            var result = browser.Query(knowledge, items, 0, unknown);
            Check(ReferenceEquals(result, browser.Query(knowledge, items, 0, unknown)) && items.Enumerations == 0);
            result = browser.Query(knowledge, items, 0, Scope());
            Check(result.Rows.Count == 0 && items.Enumerations == 1);
            Check(ReferenceEquals(result, browser.Query(knowledge, items, 0, Scope())));
            Check(browser.Query(knowledge, items, 0, new("missing")).Rows.Count == 0 && items.Enumerations == 1);
            var empty = Knowledge();
            Check(browser.Query(empty, items, 0, new()).Rows.Count == 0 && items.Enumerations == 1);
        });
        test("Venture members rebuild for knowledge catalog and pronunciation revisions and clear", () =>
        {
            var browser = new RetainerVentureBrowser(new TestClock());
            var knowledge = Knowledge(Task());
            var items = new CountingCatalog([Item()]);
            var result = browser.Query(knowledge, items, 0, new());
            Check(result.Rows.Count == 1 && items.Enumerations == 1);
            Check(ReferenceEquals(result, browser.Query(knowledge, items, 0, new())));
            Check(browser.Query(knowledge, items, 1, new()).Rows.Count == 1 && items.Enumerations == 2);
            var changed = Knowledge(Task(2, level: 20));
            Check(browser.Query(changed, items, 1, Scope()).Rows.Count == 0 && items.Enumerations == 3);
            Check(browser.Query(changed, [Item(20)], 1, new()).Rows.Count == 0);
            browser.Clear();
            Check(browser.Query(knowledge, items, 1, new()).Rows.Count == 1 && items.Enumerations == 4);
        });
        test("Venture search supports exact ID regex mixed pinyin and new game names", () =>
        {
            var browser = new RetainerVentureBrowser(new TestClock());
            var knowledge = Knowledge(Task(), Task(2, 20));
            CatalogItem[] plain = [Item(), Item(20, "矿石")];
            Check(browser.Query(knowledge, plain, 0, new("lyinkuai")).Rows.Count == 0);
            var indexed = ItemNameSearchIndex.Build(plain);
            foreach (var text in new[] { "lyinkuai", "LYK", "l*yinkuai", "lingyink", "yink", "^灵.*块$", "10" })
                Check(browser.Query(knowledge, indexed, 1, new(text)).Rows.Single().Item.Name == "灵银块");
            Check(browser.Query(knowledge, indexed, 1, new("1")).Rows.Count == 0);
            Check(browser.Query(knowledge, [Item(name: "新名称")], 2, new("灵银块")).Rows.Count == 0);
            Check(browser.Query(knowledge, [Item(name: "新名称")], 2, new("新名称")).Rows.Count == 1);
        });
        test("Venture invalid expressions and timeouts never publish partial results or repeat each frame", () =>
        {
            var clock = new TestClock();
            var browser = new RetainerVentureBrowser(clock);
            var knowledge = Knowledge(Task());
            var items = new CountingCatalog([Item()]);
            var invalid = browser.Query(knowledge, items, 0, new("["));
            Check(invalid.Rows.Count == 0 && invalid.ErrorCode == "search.invalidRegex");
            Check(ReferenceEquals(invalid, browser.Query(knowledge, items, 0, new("["))));
            Check(items.Enumerations == 0);
            clock.Step = TimeSpan.FromMilliseconds(10).Ticks;
            var timed = browser.Query(knowledge, items, 0, new());
            Check(timed.Rows.Count == 0 && timed.ErrorCode == "retainer.ventureQueryTimeout");
            clock.Step = 0;
            Check(ReferenceEquals(timed, browser.Query(knowledge, items, 0, new())));
            browser.RetryQuery();
            Check(browser.Query(knowledge, items, 0, new()).Rows.Count == 1);
            Check(browser.Query(knowledge, items, 0, new(new string('a', 513))).ErrorCode == "search.tooLong");
        });
        test("Venture query cancellation is honored before cached results and permits a clean retry", () =>
        {
            var browser = new RetainerVentureBrowser(new TestClock());
            var knowledge = Knowledge(Task());
            CatalogItem[] items = [Item()];
            _ = browser.Query(knowledge, items, 0, new());
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try
            {
                browser.Query(knowledge, items, 0, new(), cancelled.Token);
                throw new Exception("Cancellation ignored.");
            }
            catch (OperationCanceledException) { }
            Check(browser.Query(knowledge, items, 0, Scope()).Rows.Count == 1);
        });
        test("Venture directory limits reject oversized or unavailable data instead of truncating", () =>
        {
            var browser = new RetainerVentureBrowser(new TestClock());
            var huge = Knowledge(Enumerable.Range(1, RetainerVentureBrowser.MaximumTasks + 1)
                .Select(x => Task((uint)x)).ToArray());
            var result = browser.Query(huge, [Item()], 0, new());
            Check(result.Rows.Count == 0 && result.ErrorCode == "retainer.ventureDataTooLarge");
            var items = new CountingCatalog(Enumerable.Repeat(Item(), RetainerVentureBrowser.MaximumCatalogItems + 1).ToArray());
            Check(browser.Query(Knowledge(Task()), items, 0, new()).ErrorCode == "retainer.ventureDataTooLarge"
                && items.Enumerations == 0);
            var unavailable = new ItemKnowledgeIndex([], [], ventureDataAvailable: false);
            Check(browser.Query(unavailable, [], 0, new()).ErrorCode == "info.venturesUnavailable");
        });
        test("Venture page retains member rows without retaining the full knowledge and item catalogs", () =>
        {
            var browser = new RetainerVentureBrowser(new TestClock());
            var keys = BindTemporaryCatalogs(browser);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Check(!keys.Knowledge.IsAlive && !keys.Catalog.IsAlive && !keys.UnrelatedItem.IsAlive);
            GC.KeepAlive(browser);
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Knowledge, WeakReference Catalog, WeakReference UnrelatedItem) BindTemporaryCatalogs(RetainerVentureBrowser browser)
    {
        var knowledge = Knowledge(Task());
        CatalogItem[] items = [Item(), Item(20, "unrelated")];
        Check(browser.Query(knowledge, items, 0, new()).Rows.Count == 1);
        return (new(knowledge), new(items), new(items[1]));
    }

    private sealed class TestClock : TimeProvider
    {
        private long timestamp;
        public long Step
        {
            get; set;
        }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp()
        {
            var value = timestamp;
            timestamp += Step;
            return value;
        }
    }
    private sealed class CountingCatalog(IReadOnlyList<CatalogItem> items) : IReadOnlyList<CatalogItem>
    {
        public int Enumerations
        {
            get; private set;
        }
        public CatalogItem this[int index] => items[index];
        public int Count => items.Count;
        public IEnumerator<CatalogItem> GetEnumerator()
        {
            Enumerations++;
            return items.GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
