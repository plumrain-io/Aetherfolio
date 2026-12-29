using Aetherfolio.Core;

internal static class LocalTablePreferenceTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Column visibility persists independently without changing filters sorting or projection revision", () => WithStore(path =>
        {
            var store = new LocalTableStateStore(path);
            var model = new LocalTableStateModel("items", store);
            model.SetFilter("tag", "keep");
            model.AcceptSortSpecs([new("tag", 0, true)], true);
            var revision = model.Revision;
            model.SetColumnVisible("tag", false);
            model.SetColumnVisible("id", true);
            Check(model.Revision == revision && model.Filter("tag") == "keep" && model.Sorts.Count == 1);
            Check(store.Flush());
            var restored = new LocalTableStateModel("items", new(path));
            Check(!restored.ColumnVisible("tag", true) && restored.ColumnVisible("id", false));
            restored.ResetColumns();
            Check(restored.ColumnVisible("tag", true) && restored.Filter("tag") == "keep" && restored.Sorts.Count == 1);
            restored.ClearFilters();
            Check(restored.Filters.Count == 0 && restored.Sorts.Count == 1);
        }));
        test("Table preference edits capture in memory and flush once at lifecycle boundary", () => WithStore(path =>
        {
            var store = new LocalTableStateStore(path);
            var model = new LocalTableStateModel("items", store);
            foreach (var text in new[] { "f", "fo", "for", "forest" })
                model.SetFilter("map", text);
            Check(!File.Exists(path));
            Check(store.Flush() && !store.Flush() && !File.Exists(path + ".bak"));
            Check(new LocalTableStateModel("items", new(path)).Filter("map") == "forest");
        }));

        test("Table preference clean frames preserve restored multi-sort and explicit clear persists", () => WithStore(path =>
        {
            var store = new LocalTableStateStore(path);
            store.Capture(new("items", new Dictionary<string, string>(),
                [new("map", 0, false), new("level", 1, true)]));
            store.Flush();
            var reloaded = new LocalTableStateStore(path);
            var model = new LocalTableStateModel("items", reloaded);
            for (var i = 0; i < 10; i++)
                Check(!model.AcceptSortSpecs([], dirty: false));
            Check(model.Sorts.Count == 2 && !reloaded.Flush());
            Check(model.AcceptSortSpecs([], dirty: true) && reloaded.Flush());
            Check(!new LocalTableStateStore(path).TryGet("items", out _));
        }));

        test("Table page preference roundtrips without invalidating the row projection", () => WithStore(path =>
        {
            var store = new LocalTableStateStore(path);
            var model = new LocalTableStateModel("retainer.ventures", store);
            model.SetFilter("task", "quick");
            model.AcceptSortSpecs([new("level", 0, true)], dirty: true);
            var revision = model.Revision;
            Check(model.SetPage(7) && model.Page == 7 && model.Revision == revision);
            Check(store.Flush());
            var restored = new LocalTableStateModel("retainer.ventures", new(path));
            Check(restored.Page == 7 && restored.Filter("task") == "quick"
                && restored.Sorts.Single() == new LocalTableSort("level", 0, true));
        }));

        test("Stable table selection roundtrips and clearing the only selection removes the table state", () => WithStore(path =>
        {
            var store = new LocalTableStateStore(path);
            var model = new LocalTableStateModel("main.retainer-ventures", store);
            Check(model.SetSelectedId(9876));
            Check(store.Flush());

            var reloaded = new LocalTableStateStore(path);
            var restored = new LocalTableStateModel("main.retainer-ventures", reloaded);
            Check(restored.SelectedId == 9876);
            Check(restored.SetSelectedId(null) && reloaded.Flush());
            Check(!new LocalTableStateStore(path).TryGet("main.retainer-ventures", out _));
        }));

        test("Table selection rejects zero and remains optional for schema two records", () =>
        {
            WithStore(path =>
            {
                File.WriteAllText(path,
                    """{"schemaVersion":2,"tables":[{"key":"main.retainer-ventures","filters":{},"sorts":[],"page":4}]}""");
                var model = new LocalTableStateModel("main.retainer-ventures", new(path));
                Check(model.Page == 4 && model.SelectedId is null);
            });
            WithStore(path =>
            {
                File.WriteAllText(path,
                    """{"schemaVersion":3,"tables":[{"key":"main.retainer-ventures","filters":{},"sorts":[],"page":4,"selectedId":0}]}""");
                Check(new LocalTableStateStore(path).IsReadOnly);
            });
        });

        test("Table page persists without filters or sorts and survives clearing them", () => WithStore(path =>
        {
            var store = new LocalTableStateStore(path);
            var model = new LocalTableStateModel("retainer.ventures", store);
            model.SetFilter("task", "quick");
            model.AcceptSortSpecs([new("level", 0, true)], dirty: true);
            model.SetPage(6);
            model.SetFilter("task", "");
            model.AcceptSortSpecs([], dirty: true);
            Check(store.Flush());

            var reloaded = new LocalTableStateStore(path);
            Check(reloaded.TryGet("retainer.ventures", out var saved) && saved.Page == 6
                && saved.Filters.Count == 0 && saved.Sorts.Count == 0);
            var restored = new LocalTableStateModel("retainer.ventures", reloaded);
            Check(restored.Page == 6);
            Check(restored.SetPage(0) && reloaded.Flush());
            Check(!new LocalTableStateStore(path).TryGet("retainer.ventures", out _));
        }));

        test("Table page preference reads schema one defaults and writes the upgraded schema", () => WithStore(path =>
        {
            File.WriteAllText(path,
                """{"schemaVersion":1,"tables":[{"key":"retainer.ventures","filters":{},"sorts":[]}]}""");
            var store = new LocalTableStateStore(path);
            var model = new LocalTableStateModel("retainer.ventures", store);
            Check(model.Page == 0 && model.SetPage(2) && store.Flush());
            Check(File.ReadAllText(path).Contains("\"schemaVersion\":" + LocalTableStateStore.CurrentSchemaVersion, StringComparison.Ordinal));
            Check(new LocalTableStateModel("retainer.ventures", new(path)).Page == 2);
        }));

        test("Table page preference rejects negative and oversized page indices", () =>
        {
            WithStore(path =>
            {
                var store = new LocalTableStateStore(path);
                Check(RejectsInvalidPage(store, -1));
            });
            WithStore(path =>
            {
                var store = new LocalTableStateStore(path);
                Check(RejectsInvalidPage(store, LocalTableStateStore.MaximumPageIndex + 1));
            });
        });

        test("Table filterable columns cannot discard a sort-only column", () => WithStore(path =>
        {
            var store = new LocalTableStateStore(path);
            var model = new LocalTableStateModel("items", store);
            model.SetFilter("gone", "text");
            model.AcceptSortSpecs([new("count", 0, true), new("map", 1, false)], true);
            Check(model.ReconcileFilters(["map"]) && model.Sorts.Count == 2);
            Check(model.ReconcileSorts(["count"]) && model.Sorts.Single() == new LocalTableSort("count", 0, true));
            Check(!model.ReconcileSorts(["count"]) && !model.ReconcileFilters(["map"]));
        }));

        test("Table preference limit rejects new tables without evicting accepted preferences", () => WithStore(path =>
        {
            var store = new LocalTableStateStore(path);
            for (var i = 0; i < LocalTableStateStore.MaximumTables; i++)
                Check(store.Capture(State("table-" + i, "value")));
            Check(!store.Capture(State("overflow", "value")));
            Check(store.TryGet("table-0", out _) && store.TryGet("table-31", out _));
            Check(store.Capture(new("table-0", new Dictionary<string, string>(), [])));
            Check(store.Capture(State("overflow", "value")) && store.Flush());
            Check(new LocalTableStateStore(path).TryGet("overflow", out _));
        }));

        test("Table byte limit rolls back only rejected edit and accepts smaller updates", () => WithStore(path =>
        {
            var store = new LocalTableStateStore(path);
            var count = 0;
            for (; count < LocalTableStateStore.MaximumTables; count++)
            {
                var filters = Enumerable.Range(0, 8).ToDictionary(x => "c" + x, _ => new string('材', 128));
                if (!store.Capture(new("t" + count, filters, [])))
                    break;
            }
            Check(count > 0 && count < LocalTableStateStore.MaximumTables);
            Check(!store.TryGet("t" + count, out _));
            Check(store.Capture(State("t0", "smaller")) && store.Flush());
            Check(new FileInfo(path).Length <= LocalTableStateStore.MaximumBytes);
            Check(new LocalTableStateStore(path).TryGet("t0", out var saved) && saved.Filters["map"] == "smaller");
        }));

        test("Table malformed fields cannot escape constructor or overwrite corrupt data", () =>
        {
            string[] entries =
            [
                """{"key":"","filters":{},"sorts":[]}""",
                """{"key":null,"filters":{},"sorts":[]}""",
                """{"key":"items","filters":null,"sorts":[]}""",
                """{"key":"items","filters":{},"sorts":null}""",
                """{"key":"items","filters":{},"sorts":[null]}""",
                """{"key":"items","filters":{"map":null},"sorts":[]}""",
                """{"key":"items","filters":{"map":"one","map":"two"},"sorts":[]}""",
                """{"key":"items","filters":{},"sorts":[{"key":"map","order":-1,"descending":false}]}""",
                """null"""
            ];
            foreach (var entry in entries)
                WithStore(path =>
            {
                var json = """{"schemaVersion":1,"tables":[""" + entry + "]}";
                File.WriteAllText(path, json);
                var store = new LocalTableStateStore(path);
                Check(store.IsReadOnly && !store.Capture(State("items", "new")) && !store.Flush());
                Check(File.ReadAllText(path) == json);
            });
        });

        test("Table duplicate metadata and duplicate table identities are rejected", () =>
        {
            string[] documents =
            [
                """{"schemaVersion":1,"SchemaVersion":1,"tables":[]}""",
                """{"schemaVersion":1,"tables":[],"tables":[]}""",
                """{"schemaVersion":1,"tables":[{"key":"items","filters":{},"sorts":[]},{"key":"items","filters":{},"sorts":[]}]}""",
                """{"tables":[]}""",
                """{"schemaVersion":1,"tables":null}"""
            ];
            foreach (var json in documents)
                WithStore(path =>
            {
                File.WriteAllText(path, json);
                Check(new LocalTableStateStore(path).IsReadOnly);
            });
        });

        test("Table valid primary cannot bypass future backup metadata variants", () =>
        {
            string[] schemas = ["\"schemaVersion\":99", "\"SchemaVersion\":99", "\"schemaVersion\":1,\"SCHEMAVERSION\":99"];
            foreach (var schema in schemas)
                WithStore(path =>
            {
                var store = new LocalTableStateStore(path);
                store.Capture(State("items", "old"));
                store.Flush();
                var primary = File.ReadAllText(path);
                var backup = "{" + schema + ",\"tables\":[]}";
                File.WriteAllText(path + ".bak", backup);
                var reloaded = new LocalTableStateStore(path);
                Check(reloaded.IsReadOnly && !reloaded.Capture(State("items", "new")) && !reloaded.Flush());
                Check(File.ReadAllText(path) == primary && File.ReadAllText(path + ".bak") == backup);
            });
        });

        test("Table oversized primary and backup are protected regardless of valid alternate", () =>
        {
            foreach (var oversizedPrimary in new[] { true, false })
                WithStore(path =>
            {
                var store = new LocalTableStateStore(path);
                store.Capture(State("items", "old"));
                store.Flush();
                File.Copy(path, path + ".bak");
                var target = oversizedPrimary ? path : path + ".bak";
                File.WriteAllText(target, new string(' ', LocalTableStateStore.MaximumBytes + 1));
                var primary = File.ReadAllBytes(path);
                var backup = File.ReadAllBytes(path + ".bak");
                var reloaded = new LocalTableStateStore(path);
                Check(reloaded.IsReadOnly && !reloaded.Capture(State("items", "new")));
                Check(File.ReadAllBytes(path).SequenceEqual(primary) && File.ReadAllBytes(path + ".bak").SequenceEqual(backup));
            });
        });

        test("Table metadata introduced after capture is rechecked before flush", () => WithStore(path =>
        {
            var store = new LocalTableStateStore(path);
            store.Capture(State("items", "old"));
            store.Flush();
            var primary = File.ReadAllText(path);
            store.Capture(State("items", "new"));
            var future = """{"schemaVersion":99,"tables":[]}""";
            File.WriteAllText(path + ".bak", future);
            Check(!store.Flush() && store.IsReadOnly);
            Check(File.ReadAllText(path) == primary && File.ReadAllText(path + ".bak") == future);
        }));

        test("Table temporary I/O failure retains pending state and isolates failing diagnostics", () => WithStore(path =>
        {
            var reports = 0;
            var store = new LocalTableStateStore(path, _ =>
{
    reports++;
    throw new Exception("sink");
});
            store.Capture(State("items", "old"));
            store.Flush();
            store.Capture(State("items", "new"));
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Check(!store.Flush() && !store.IsReadOnly);
                Check(!store.Flush() && reports == 1);
            }
            Check(store.Flush() && !store.Flush());
            Check(new LocalTableStateStore(path).TryGet("items", out var saved) && saved.Filters["map"] == "new");
            Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any());
        }));

        test("Table captured preferences do not retain mutable caller collections", () => WithStore(path =>
        {
            var filters = new Dictionary<string, string> { ["map"] = "old" };
            var sorts = new[] { new LocalTableSort("map", 4, true) };
            var store = new LocalTableStateStore(path);
            store.Capture(new("items", filters, sorts));
            filters["map"] = "changed";
            sorts[0] = new("level", 0, false);
            store.Flush();
            Check(new LocalTableStateStore(path).TryGet("items", out var saved)
                && saved.Filters["map"] == "old" && saved.Sorts.Single() == new LocalTableSort("map", 0, true));
        }));
    }

    private static LocalTableStateSnapshot State(string key, string text)
        => new(key, new Dictionary<string, string> { ["map"] = text }, []);
    private static bool RejectsInvalidPage(LocalTableStateStore store, int page)
    {
        try
        {
            return !store.Capture(new("invalid", new Dictionary<string, string>(), [], page));
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Table preference assertion failed.");
    }
    private static void WithStore(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-table-pref-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            run(Path.Combine(root, "table.json"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
