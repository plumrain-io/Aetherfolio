using System.Collections;

using Aetherfolio.Core;

internal static class LocalTableProjectionTests
{
    private sealed class CountedRows(params int[] values) : IReadOnlyList<int>
    {
        public int Reads
        {
            get; private set;
        }
        public int Count => values.Length;
        public int this[int index] => values[index];

        public IEnumerator<int> GetEnumerator()
        {
            Reads++;
            return ((IEnumerable<int>)values).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static IReadOnlyList<LocalTableColumn<int>> Columns()
        => [new("value", x => x.ToString(), (a, b) => a.CompareTo(b))];

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<object> ObserveTemporaryFacts(
        LocalTableProjection<int> projection, IReadOnlyList<int> source, LocalTableStateModel table)
    {
        var facts = new object();
        projection.Get(source, table,
            () => [new("value", x => facts.GetHashCode().ToString(), (a, b) => a.CompareTo(b))],
            factsSource: facts);
        return new(facts);
    }

    private static void Check(bool condition)
    {
        if (!condition)
        {
            throw new Exception("Local table projection assertion failed.");
        }
    }

    public static void Register(Action<string, Action> test)
    {
        test("Local table projection reuses stable frames without scanning rows or creating columns", () =>
        {
            var source = new CountedRows(3, 1, 2);
            var projection = new LocalTableProjection<int>();
            var table = new LocalTableStateModel();
            var factories = 0;
            IReadOnlyList<LocalTableColumn<int>> Factory()
            {
                factories++;
                return Columns();
            }
            var first = projection.Get(source, table, Factory);
            for (var frame = 0; frame < 120; frame++)
            {
                Check(ReferenceEquals(first, projection.Get(source, table, Factory)));
            }
            Check(source.Reads == 1 && factories == 1);
        });

        test("Local table projection invalidates for sorting filtering clearing and replacement snapshots", () =>
        {
            var source = new CountedRows(3, 1, 2);
            var projection = new LocalTableProjection<int>();
            var table = new LocalTableStateModel();
            Check(projection.Get(source, table, Columns).SequenceEqual([3, 1, 2]));
            table.AcceptSortSpecs([new("value", 0, false)], true);
            Check(projection.Get(source, table, Columns).SequenceEqual([1, 2, 3]));
            table.SetFilter("value", "-2");
            Check(projection.Get(source, table, Columns).SequenceEqual([1, 3]));
            table.ReconcileFilters([]);
            Check(projection.Get(source, table, Columns).SequenceEqual([1, 2, 3]));
            table.ReconcileSorts([]);
            Check(projection.Get(source, table, Columns).SequenceEqual([3, 1, 2]));
            Check(projection.Get(new CountedRows(8), table, Columns).SequenceEqual([8]));
        });

        test("Local table projection observes external facts and releases its cached rows", () =>
        {
            var source = new CountedRows(1, 2);
            var projection = new LocalTableProjection<int>();
            var table = new LocalTableStateModel();
            var visible = 1;
            IReadOnlyList<LocalTableColumn<int>> Factory()
                => [new("value", x => x == visible ? "yes" : "no", (a, b) => a.CompareTo(b))];
            table.SetFilter("value", "yes");
            Check(projection.Get(source, table, Factory, 1).SequenceEqual([1]));
            visible = 2;
            Check(projection.Get(source, table, Factory, 2).SequenceEqual([2]));
            var beforeRelease = projection.Get(source, table, Factory, 2);
            projection.Release();
            var afterRelease = projection.Get(source, table, Factory, 2);
            Check(!ReferenceEquals(beforeRelease, afterRelease) && afterRelease.SequenceEqual([2]));
        });

        test("Failed table projection cannot publish a new input with stale rows", () =>
        {
            var source = new CountedRows(1);
            var projection = new LocalTableProjection<int>();
            var table = new LocalTableStateModel();
            projection.Get(source, table, Columns);
            table.SetFilter("value", "2");
            try
            {
                projection.Get(source, table, () => throw new InvalidOperationException());
                throw new Exception("Projection should fail.");
            }
            catch (InvalidOperationException)
            {
            }
            Check(projection.Get(source, table, Columns).Count == 0);
        });

        test("Local table projection distinguishes equal revisions on different tables and presentation contexts", () =>
        {
            var source = new CountedRows(1, 2);
            var projection = new LocalTableProjection<int>();
            var firstTable = new LocalTableStateModel();
            var secondTable = new LocalTableStateModel();
            firstTable.SetFilter("value", "1");
            secondTable.SetFilter("value", "2");
            Check(firstTable.Revision == secondTable.Revision);
            Check(projection.Get(source, firstTable, Columns).SequenceEqual([1]));
            Check(projection.Get(source, secondTable, Columns).SequenceEqual([2]));
            var beforeContext = projection.Get(source, secondTable, Columns, context: "zh-CN");
            Check(ReferenceEquals(beforeContext, projection.Get(source, secondTable, Columns, context: "zh-CN")));
            Check(!ReferenceEquals(beforeContext, projection.Get(source, secondTable, Columns, context: "en-US")));
        });

        test("Local table projection changes column eligibility when the responsive layout changes", () =>
        {
            var source = new CountedRows(1, 2);
            var table = new LocalTableStateModel();
            var projection = new LocalTableProjection<int>();
            table.SetFilter("node", "visible");
            IReadOnlyList<LocalTableColumn<int>> Wide()
                => [new("node", x => x == 1 ? "visible" : "other", (a, b) => a.CompareTo(b))];
            Check(projection.Get(source, table, Wide, 0).SequenceEqual([1]));
            var compact = projection.Get(source, table, Columns, 1);
            Check(compact.SequenceEqual([1, 2]));
            Check(ReferenceEquals(compact, projection.Get(source, table, Columns, 1)));
            Check(projection.Get(source, table, Wide, 0).SequenceEqual([1]));
        });

        test("Local table pages reuse stable frames and page changes do not rescan the source", () =>
        {
            var source = new CountedRows(Enumerable.Range(1, 120).ToArray());
            var projection = new LocalTableProjection<int>();
            var table = new LocalTableStateModel();
            var factories = 0;
            IReadOnlyList<LocalTableColumn<int>> Factory()
            {
                factories++;
                return Columns();
            }
            var first = projection.GetPage(source, table, Factory, 0, 35);
            Check(first.Page == 0 && first.PageCount == 4 && first.Total == 120);
            Check(first.Rows.SequenceEqual(Enumerable.Range(1, 35)));
            for (var frame = 0; frame < 120; frame++)
            {
                Check(ReferenceEquals(first, projection.GetPage(source, table, Factory, 0, 35)));
            }
            var last = projection.GetPage(source, table, Factory, int.MaxValue, 35);
            Check(last.Page == 3 && last.Rows.SequenceEqual(Enumerable.Range(106, 15)));
            Check(source.Reads == 1 && factories == 1);
        });

        test("Local table pages follow header changes immediately and clamp after filtering", () =>
        {
            var source = new CountedRows(3, 1, 2);
            var projection = new LocalTableProjection<int>();
            var table = new LocalTableStateModel();
            Check(projection.GetPage(source, table, Columns, 1, 2).Rows.SequenceEqual([2]));
            table.AcceptSortSpecs([new("value", 0, true)], true);
            Check(projection.GetPage(source, table, Columns, 1, 2).Rows.SequenceEqual([1]));
            table.SetFilter("value", "-2");
            var filtered = projection.GetPage(source, table, Columns, 1, 2);
            Check(filtered.Page == 0 && filtered.PageCount == 1 && filtered.Total == 2);
            Check(filtered.Rows.SequenceEqual([3, 1]));
            table.SetFilter("value", "absent");
            var empty = projection.GetPage(source, table, Columns, 1, 2);
            Check(empty.Page == 0 && empty.PageCount == 1 && empty.Total == 0 && empty.Rows.Count == 0);
        });

        test("Local table pages release old snapshots and reject invalid page sizes", () =>
        {
            var source = new CountedRows(1, 2);
            var projection = new LocalTableProjection<int>();
            var table = new LocalTableStateModel();
            var first = projection.GetPage(source, table, Columns, -1, int.MaxValue);
            Check(first.Page == 0 && first.PageCount == 1 && first.Rows.SequenceEqual([1, 2]));
            projection.Release();
            Check(!ReferenceEquals(first, projection.GetPage(source, table, Columns, 0, int.MaxValue)));
            Check(source.Reads == 2);
            var replacement = projection.GetPage(new CountedRows(8), table, Columns, 0, int.MaxValue);
            Check(replacement.Total == 1 && replacement.Rows.SequenceEqual([8]));
            foreach (var size in new[] { 0, -1 })
            {
                try
                {
                    projection.GetPage(source, table, Columns, 0, size);
                    throw new Exception("Invalid page size should fail.");
                }
                catch (ArgumentOutOfRangeException)
                {
                }
            }
        });

        test("Crafting list projection replaces edited quantities and invalidates changed recipe facts", () =>
        {
            IReadOnlyList<CraftingListEntry> entries = [new(1, 2), new(2, 1)];
            var table = new LocalTableStateModel();
            var projection = new LocalTableProjection<CraftingListEntry>();
            var names = new Dictionary<uint, string> { [1] = "原木", [2] = "矿石" };
            IReadOnlyList<LocalTableColumn<CraftingListEntry>> Columns()
                =>
                [
                    new("item", x => names[x.RecipeId],
                        (a, b) => StringComparer.Ordinal.Compare(names[a.RecipeId], names[b.RecipeId])),
                    new("crafts", x => x.Crafts.ToString(), (a, b) => a.Crafts.CompareTo(b.Crafts))
                ];
            table.AcceptSortSpecs([new("crafts", 0, true)], true);
            var first = projection.Get(entries, table, Columns, 1, "zh-CN");
            Check(first.Select(x => x.RecipeId).SequenceEqual([1u, 2u]));
            Check(ReferenceEquals(first, projection.Get(entries, table, Columns, 1, "zh-CN")));
            entries = [entries[0] with { Crafts = 1 }, entries[1] with { Crafts = 3 }];
            Check(projection.Get(entries, table, Columns, 1, "zh-CN")
                .Select(x => x.RecipeId).SequenceEqual([2u, 1u]));
            table.SetFilter("item", "原木");
            Check(projection.Get(entries, table, Columns, 1, "zh-CN").Single().RecipeId == 1);
            names[2] = "原木加工材";
            Check(projection.Get(entries, table, Columns, 2, "zh-CN").Count == 2);
            entries = [entries[1]];
            Check(projection.Get(entries, table, Columns, 2, "zh-CN").Single().RecipeId == 2);
            projection.Release();
            Check(projection.Get(entries, table, Columns, 2, "zh-CN").Single().Crafts == 3);
        });

        test("Recipe notebook projection filters and sorts by the specific master recipe book", () =>
        {
            IReadOnlyList<RecipeBrowserRow> recipes =
            [
                new(1, new(101), "Item A", 0, "Carpenter", 10, null, GoalProgress.Unknown,
                    RecipeKind.Master, false) { NotebookCategory = RecipeNotebookCategory.Master, NotebookName = "Master Recipes I" },
                new(2, new(102), "Item B", 0, "Carpenter", 20, null, GoalProgress.Unknown,
                    RecipeKind.Master, false) { NotebookCategory = RecipeNotebookCategory.Master, NotebookName = "Master Recipes II" },
                new(3, new(103), "Item C", 0, "Carpenter", 30, null, GoalProgress.Unknown,
                    RecipeKind.Standard, true) { NotebookCategory = RecipeNotebookCategory.LevelBased }
            ];
            var table = new LocalTableStateModel();
            var projection = new LocalTableProjection<RecipeBrowserRow>();
            IReadOnlyList<LocalTableColumn<RecipeBrowserRow>> Columns() =>
            [
                new("notebook", x => x.NotebookName,
                    (a, b) => StringComparer.Ordinal.Compare(a.NotebookName, b.NotebookName))
            ];
            table.SetFilter("notebook", "Master Recipes II");
            Check(projection.Get(recipes, table, Columns).Single().RecipeId == 2);
            table.SetFilter("notebook", "");
            table.AcceptSortSpecs([new("notebook", 0, true)], true);
            Check(projection.Get(recipes, table, Columns).Select(x => x.RecipeId).SequenceEqual([2u, 1u, 3u]));
        });

        test("Material table follows knowledge publication failure retry and release without rescanning stable frames", () =>
        {
            IReadOnlyList<DirectMaterialRequirement> source = [new(new(10), 3), new(new(20), 5)];
            var projection = new LocalTableProjection<DirectMaterialRequirement>();
            var table = new LocalTableStateModel();
            ItemKnowledgeIndex? knowledge = null;
            var failed = false;
            var resolutions = 0;
            string Describe(DirectMaterialRequirement row)
            {
                resolutions++;
                if (knowledge is null)
                    return failed ? "unavailable" : "loading";
                return MaterialSourceResolver.Resolve(row.Item, knowledge).RecipeSources.Count > 0
                    ? "recipe" : "other";
            }
            IReadOnlyList<LocalTableColumn<DirectMaterialRequirement>> Columns()
                => [new("source", Describe, (a, b) => StringComparer.Ordinal.Compare(Describe(a), Describe(b)))];
            IReadOnlyList<DirectMaterialRequirement> Get()
                => projection.Get(source, table, Columns, failed ? 1 : 0, "en-US", knowledge);
            table.SetFilter("source", "recipe");
            Check(Get().Count == 0);
            knowledge = new([new(1, 10, 1, "Carpenter", 1, [])], []);
            var loaded = Get();
            Check(loaded.Single().Item.ItemId == 10);
            var before = resolutions;
            for (var frame = 0; frame < 120; frame++)
            {
                Check(ReferenceEquals(loaded, Get()));
            }
            Check(resolutions == before);
            knowledge = new([new(2, 20, 1, "Blacksmith", 1, [])], []);
            Check(Get().Single().Item.ItemId == 20);
            knowledge = null;
            Check(Get().Count == 0);
            table.SetFilter("source", "unavailable");
            Check(Get().Count == 0);
            failed = true;
            Check(Get().Count == 2);
            failed = false;
            Check(Get().Count == 0);
            table.SetFilter("source", "loading");
            Check(Get().Count == 2);
            source = [new(new(30), 7)];
            Check(Get().Single().RequiredQuantity == 7);
            projection.Release();
            Check(Get().Single().Item.ItemId == 30);
        });

        test("External table facts are weakly observed and column callbacks are not retained", () =>
        {
            var projection = new LocalTableProjection<int>();
            var source = new CountedRows(1, 2);
            var table = new LocalTableStateModel();
            table.SetFilter("value", "-absent");
            var weak = ObserveTemporaryFacts(projection, source, table);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Check(!weak.TryGetTarget(out _));
            // 已回收的旧事实与“无事实”仍是不同输入，必须重建。
            var reads = source.Reads;
            projection.Get(source, table, Columns);
            Check(source.Reads == reads + 1);
            GC.KeepAlive(projection);
            GC.KeepAlive(source);
            GC.KeepAlive(table);
        });

        test("Local pages rebuild when the external facts identity changes or disappears", () =>
        {
            var source = new CountedRows(1, 2);
            var projection = new LocalTableProjection<int>();
            var table = new LocalTableStateModel();
            var firstFacts = new object();
            var secondFacts = new object();
            var first = projection.GetPage(source, table, Columns, 0, 1, factsSource: firstFacts);
            Check(ReferenceEquals(first,
                projection.GetPage(source, table, Columns, 0, 1, factsSource: firstFacts)));
            var second = projection.GetPage(source, table, Columns, 0, 1, factsSource: secondFacts);
            Check(!ReferenceEquals(first, second));
            var absent = projection.GetPage(source, table, Columns, 0, 1);
            Check(!ReferenceEquals(second, absent) && absent.Rows.SequenceEqual([1]));
            Check(source.Reads == 3);
        });

        test("Tag projection follows inventory evidence without retaining obsolete usage", () =>
        {
            var personal = new PersonalData();
            var tag = TagRegistry.Create(personal, "材料");
            TagRegistry.Assign(personal, new(10), [tag.Id]);
            var table = new LocalTableStateModel();
            var projection = new LocalTableProjection<TagDefinition>();
            var snapshot = new InventorySnapshot("current", "current", DataQuality.Stale);
            var usage = TagRegistry.Usage(personal, snapshot);
            var evaluations = 0;
            string Held(TagDefinition row)
            {
                evaluations++;
                return usage[row.Id].HeldItems?.ToString() ?? "unknown";
            }
            IReadOnlyList<LocalTableColumn<TagDefinition>> Columns()
                => [new("held", Held, (a, b) => StringComparer.Ordinal.Compare(Held(a), Held(b)))];
            IReadOnlyList<TagDefinition> Get()
                => projection.Get(personal.TagDefinitions, table, Columns, factsSource: usage);
            table.SetFilter("held", "1");
            Check(Get().Count == 0);
            snapshot = new("current", "current", DataQuality.Fresh,
                new Dictionary<ItemKey, long> { [new(10)] = 3 }, true);
            usage = TagRegistry.Usage(personal, snapshot);
            var loaded = Get();
            Check(loaded.Single().Id == tag.Id);
            var before = evaluations;
            for (var frame = 0; frame < 120; frame++)
                Check(ReferenceEquals(loaded, Get()));
            Check(evaluations == before);
            usage = TagRegistry.Usage(personal, new("current", "current", DataQuality.Fresh));
            Check(Get().Count == 0);
            table.SetFilter("held", "unknown");
            Check(Get().Single().Id == tag.Id);
            personal = PersonalDataEditor.SaveChanges(personal,
                data => TagRegistry.Rename(data, tag.Id, "常用材料"), _ => { });
            usage = TagRegistry.Usage(personal, snapshot);
            table.SetFilter("held", "");
            Check(Get().Single().Name == "常用材料");
        });
    }
}
