using System.Diagnostics;
using System.Globalization;

using Aetherfolio.Core;

internal static class UiMigrationPerformanceTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Representative 63013 item catalog shares one index across three page queries", () =>
        {
            var catalog = Enumerable.Range(1, 63013)
                .Select(id => new CatalogItem((uint)id, "Material " + id, "Materials", id % 2 == 0)).ToArray();
            // 独立离线测试进程内测量，不在游戏宿主触发GC。
            var retainedBefore = GC.GetTotalMemory(true);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            var browser = new ItemBrowser(catalog, new("test", "test", DataQuality.Fresh,
                new Dictionary<ItemKey, long> { [new(42)] = 6 }, isComplete: true), [new(new(42), 1)], new());
            var indexMs = watch.Elapsed.TotalMilliseconds;
            var indexBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            var retainedIndexBytes = GC.GetTotalMemory(true) - retainedBefore;
            before = GC.GetAllocatedBytesForCurrentThread();
            watch.Restart();
            var inventory = browser.Query(new(Scope: ItemBrowseScope.Inventory));
            var directory = browser.Query(new(Text: "Material", Scope: ItemBrowseScope.Catalog, PageSize: 100));
            var personal = browser.Query(new(Scope: ItemBrowseScope.Personal));
            if (inventory.Total != 1 || directory.Total != 63013 || personal.Total != 0)
                throw new Exception("Shared item index query regression.");
            Console.WriteLine(FormattableString.Invariant($"PERF uiux.items rows={catalog.Length} indexMs={indexMs:F3} indexBytes={indexBytes} retainedIndexBytes={retainedIndexBytes} threeQueriesMs={watch.Elapsed.TotalMilliseconds:F3} queryBytes={GC.GetAllocatedBytesForCurrentThread() - before}"));
            GC.KeepAlive(browser);
        });

        test("Representative 40000 recipe projection reuses stable frames and releases derived rows", () =>
        {
            var source = Enumerable.Range(1, 40000).Select(id => new RecipeBrowserRow((uint)id, new((uint)id),
                "Recipe " + id, (uint)(id % 8), "Craft", id % 100 + 1, (uint)id,
                GoalProgress.Incomplete, RecipeKind.Standard, true)
            {
                NotebookCategory = RecipeNotebookCategory.LevelBased
            }).ToArray();
            var watch = Stopwatch.StartNew();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var result = RecipeBrowser.Query(source, new(Progress: RecipeProgressFilter.Any));
            var queryMs = watch.Elapsed.TotalMilliseconds;
            var queryBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            var table = new LocalTableStateModel();
            table.SetFilter("name", "recipe -999");
            table.AcceptSortSpecs([new("level", 0, true)], dirty: true);
            var projection = new LocalTableProjection<RecipeBrowserRow>();
            var factories = 0;
            IReadOnlyList<LocalTableColumn<RecipeBrowserRow>> Columns()
            {
                factories++;
                return [new("name", row => row.Name, (a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name)),
                    new("level", row => row.RecipeLevel.ToString(CultureInfo.InvariantCulture), (a, b) => a.RecipeLevel.CompareTo(b.RecipeLevel))];
            }
            before = GC.GetAllocatedBytesForCurrentThread();
            watch.Restart();
            var first = projection.Get(result.Rows, table, Columns);
            var projectionMs = watch.Elapsed.TotalMilliseconds;
            var projectionBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            var factory = (Func<IReadOnlyList<LocalTableColumn<RecipeBrowserRow>>>)Columns;
            before = GC.GetAllocatedBytesForCurrentThread();
            watch.Restart();
            for (var frame = 0; frame < 1000; frame++)
                if (!ReferenceEquals(first, projection.Get(result.Rows, table, factory)))
                    throw new Exception("Stable frame rebuilt projection.");
            var stableMs = watch.Elapsed.TotalMilliseconds;
            var stableBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (factories != 1 || first.Count == source.Length || first[0].RecipeLevel != 100 || stableBytes > 4096)
                throw new Exception("Local projection caching regression.");
            projection.Release();
            if (ReferenceEquals(first, projection.Get(result.Rows, table, factory)) || factories != 2)
                throw new Exception("Projection did not release derived rows.");
            Console.WriteLine(FormattableString.Invariant($"PERF uiux.recipes rows={source.Length} queryMs={queryMs:F3} queryBytes={queryBytes} projectionMs={projectionMs:F3} projectionBytes={projectionBytes} stable1000Ms={stableMs:F3} stableBytes={stableBytes}"));
        });
    }
}
