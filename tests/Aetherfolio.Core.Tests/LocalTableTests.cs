using Aetherfolio.Core;

internal static class LocalTableTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Local table assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Local table filters the loaded snapshot without changing its source", () =>
        {
            var rows = new[] { new Row("云冠群岛", "矿工", 90), new Row("森林", "园艺工", 80) };
            var columns = Columns();
            var filtered = LocalTableQuery.Apply(rows, columns,
                new Dictionary<string, string> { ["map"] = "森林" });
            Check(filtered.Count == 1 && filtered[0].Map == "森林");
            Check(rows.Length == 2 && rows[0].Map == "云冠群岛");
        });

        test("Local table supports ascending and descending multi-column sorting", () =>
        {
            var rows = new[]
            {
                new Row("Forest", "矿工", 90, 2),
                new Row("Forest", "矿工", 80, 1),
                new Row("Islands", "园艺工", 70, 3)
            };
            var columns = Columns();
            var ascending = LocalTableQuery.Apply(rows, columns, sorts:
                [new LocalTableSort("map", 0, false), new LocalTableSort("level", 1, false)]);
            Check(ascending.Select(x => x.Id).SequenceEqual([1, 2, 3]));
            var descending = LocalTableQuery.Apply(rows, columns, sorts:
                [new LocalTableSort("map", 0, true), new LocalTableSort("level", 1, true)]);
            Check(descending.Select(x => x.Id).SequenceEqual([3, 2, 1]));
        });

        test("Local table keeps stable order when there is no active sort", () =>
        {
            var rows = new[] { new Row("A", "矿工", 1, 2), new Row("A", "矿工", 1, 1) };
            var result = LocalTableQuery.Apply(rows, Columns(),
                sorts: [new LocalTableSort("map", 0, false)]);
            Check(result.Select(x => x.Id).SequenceEqual([2, 1]));
        });

        test("Local table filters support positive terms and exclusions", () =>
        {
            Check(LocalTableQuery.MatchesFilter("云冠群岛 / 森林", "森林"));
            Check(!LocalTableQuery.MatchesFilter("云冠群岛 / 森林", "森林 -云冠"));
            Check(LocalTableQuery.MatchesFilter("云冠群岛", "-森林"));
            Check(!LocalTableQuery.MatchesFilter("云冠群岛", "云冠 -群岛"));
            Check(LocalTableQuery.MatchesFilter("云冠群岛", "-"));
        });

        test("Local table prepared filters preserve whitespace exclusions nulls and multiple columns", () =>
        {
            var rows = new[]
            {
                new Row("FOREST / 河流", "矿工", 90, 1),
                new Row("Forest / 云冠", "矿工", 90, 2),
                new Row("Forest / 河流", "园艺工", 90, 3),
                new Row("沙漠 / 河流", "矿工", 90, 4)
            };
            var filters = new Dictionary<string, string>
            {
                ["map"] = " \tforest\u3000河流  -云冠 - ",
                ["job"] = "矿 -园艺",
                ["unknown"] = "不存在"
            };
            Check(LocalTableQuery.Apply(rows, Columns(), filters).Select(row => row.Id).SequenceEqual([1]));
            Check(LocalTableQuery.MatchesFilter(null, "-云冠 -"));
            Check(!LocalTableQuery.MatchesFilter(null, "forest"));
            Check(LocalTableQuery.MatchesFilter("", " \t - \u3000"));
            Check(!LocalTableQuery.MatchesFilter("--", "--"));
        });

        test("Local table filtering does not allocate token arrays or substrings per row", () =>
        {
            var rows = Enumerable.Range(0, 4096).ToArray();
            LocalTableColumn<int>[] columns =
                [new("name", _ => "Silver ingot normal", (a, b) => a.CompareTo(b))];
            var filters = new Dictionary<string, string> { ["name"] = "silver ingot -hq -" };
            LocalTableQuery.Apply(rows, columns, filters);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var result = LocalTableQuery.Apply(rows, columns, filters);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(result.SequenceEqual(rows));
            if (allocated > 128 * 1024)
            {
                throw new Exception($"Filtering 4096 rows allocated {allocated} bytes; tokens should be prepared once per column.");
            }
        });

        test("Local table state store roundtrips filters and multi-column sort without row data", () =>
        {
            WithStore(path =>
            {
                var store = new LocalTableStateStore(path);
                Check(store.Capture(new LocalTableStateSnapshot("gathering.notebook",
                    new Dictionary<string, string> { ["map"] = "森林", ["job"] = "-云冠" },
                    [new("level", 0, true), new("map", 1, false)], 4)));
                Check(!store.Capture(new LocalTableStateSnapshot("gathering.notebook",
                    new Dictionary<string, string> { ["map"] = "森林", ["job"] = "-云冠" },
                    [new("level", 0, true), new("map", 1, false)], 4)));
                Check(store.Flush());
                var reloaded = new LocalTableStateStore(path);
                Check(reloaded.TryGet("gathering.notebook", out var state));
                Check(state.Filters["map"] == "森林" && state.Filters["job"] == "-云冠");
                Check(state.Sorts.SequenceEqual([new LocalTableSort("level", 0, true), new LocalTableSort("map", 1, false)]));
                Check(state.Page == 4);
                var json = File.ReadAllText(path);
                Check(json.Contains("gathering.notebook", StringComparison.Ordinal)
                    && !json.Contains("\"rows\"", StringComparison.OrdinalIgnoreCase));
            });
        });

        test("Local table state store is bounded and isolates table keys", () =>
        {
            WithStore(path =>
            {
                var store = new LocalTableStateStore(path);
                for (var i = 0; i < LocalTableStateStore.MaximumTables + 5; i++)
                    store.Capture(new LocalTableStateSnapshot("table-" + i,
                        new Dictionary<string, string> { ["column"] = i.ToString() }, []));
                Check(store.Snapshot().Count == LocalTableStateStore.MaximumTables);
                Check(store.TryGet("table-0", out var first) && first.Filters["column"] == "0");
                Check(!store.TryGet("table-32", out _));
            });
        });

        test("Local table state store refuses future schema without overwriting it", () =>
        {
            WithStore(path =>
            {
                File.WriteAllText(path, """{"schemaVersion":99,"tables":[],"future":true}""");
                var store = new LocalTableStateStore(path);
                Check(store.IsReadOnly && !store.Capture(new LocalTableStateSnapshot("items",
                    new Dictionary<string, string>(), Array.Empty<LocalTableSort>())));
                Check(File.ReadAllText(path).Contains("\"schemaVersion\":99", StringComparison.Ordinal));
            });
        });

        test("Local table state store keeps a valid backup when replacing a corrupt primary", () =>
        {
            WithStore(path =>
            {
                var store = new LocalTableStateStore(path);
                store.Capture(new LocalTableStateSnapshot("items",
                    new Dictionary<string, string> { ["name"] = "first" }, Array.Empty<LocalTableSort>()));
                store.Capture(new LocalTableStateSnapshot("items",
                    new Dictionary<string, string> { ["name"] = "second" }, Array.Empty<LocalTableSort>()));
                Check(store.Flush());
                store.Capture(new("items", new Dictionary<string, string> { ["name"] = "fourth" }, []));
                Check(store.Flush());
                var backup = File.ReadAllText(path + ".bak");
                File.WriteAllText(path, "{broken");
                var recovered = new LocalTableStateStore(path);
                Check(recovered.TryGet("items", out var state) && state.Filters["name"] == "second");
                recovered.Capture(new LocalTableStateSnapshot("items",
                    new Dictionary<string, string> { ["name"] = "third" }, Array.Empty<LocalTableSort>()));
                Check(recovered.Flush());
                Check(File.ReadAllText(path + ".bak") == backup);
                Check(new LocalTableStateStore(path).TryGet("items", out var latest)
                    && latest.Filters["name"] == "third");
            });
        });
    }

    private static IReadOnlyList<LocalTableColumn<Row>> Columns() =>
    [
        new("map", x => x.Map, (a, b) => string.CompareOrdinal(a.Map, b.Map)),
        new("job", x => x.Job, (a, b) => string.CompareOrdinal(a.Job, b.Job)),
        new("level", x => x.Level.ToString(), (a, b) => a.Level.CompareTo(b.Level)),
    ];

    private sealed record Row(string Map, string Job, int Level, int Id = 0);

    private static void WithStore(Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-table-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(Path.Combine(root, "tables.json"));
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
