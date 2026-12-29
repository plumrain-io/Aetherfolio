using Aetherfolio.Core;

internal static class GatheringNotebookBrowserTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Gathering notebook browser assertion failed.");
    }
    private static ItemGatheringSource Source(uint job = 0, string map = "A", int level = 10)
        => new(10, 1, 1, 1, "node", "job", level, null, null, 0, false, false,
            map.Length == 0 ? null : new((uint)map[0], 1, 0, 0, 0, map),
            map.Length == 0 ? GatheringLocationKind.Unknown : GatheringLocationKind.AreaReference, GatheringSchedule.Unknown)
        {
            GatheringTypeId = job,
            Area = map.Length == 0 ? null : new((uint)map[0], "", map, 1, map)
        };
    private static GatheringNotebookFact Fact(uint id = 10, string name = "矿石",
        GatheringCompletion completion = GatheringCompletion.Unknown, params ItemGatheringSource[] sources)
        => new(id, name, Array.AsReadOnly(sources), completion);

    public static void Register(Action<string, Action> test)
    {
        test("Gathering view detects replacement of later progress rows despite unchanged count and first row", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            var first = Fact(completion: GatheringCompletion.Complete);
            GatheringNotebookFact[] before = [first, Fact(20)];
            GatheringNotebookFact[] after = [first, before[1] with { Completion = GatheringCompletion.Incomplete }];
            var query = new GatheringNotebookQuery(Completion: GatheringCompletion.Incomplete);
            Check(browser.Query(before, query, [], 0).Rows.Count == 0);
            var changed = browser.Query(after, query, [], 0);
            Check(changed.Rows.Count == 1 && changed.Rows[0].ItemId == 20);
            Check(ReferenceEquals(changed, browser.Query(after, query, [], 0)));
        });
        test("Gathering map job and level filters must match the same source and retain only matching locations", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            var query = new GatheringNotebookQuery(Map: new('A'), MinLevel: 30, MaxLevel: 50, Jobs: GatheringJobMask.Botanist);
            var a = Source(0, "A", 10);
            var b = Source(2, "B", 50);
            var c = Source(2, "A", 40);
            Check(browser.Query([Fact(sources: [a, b])], query, [], 0).Rows.Count == 0);
            var result = browser.Query([Fact(sources: [a, b, c])], query, [], 0);
            Check(result.Rows.Count == 1 && result.Rows[0].Sources.SequenceEqual([c]));
        });
        test("Gathering unknown progress and missing sources do not prove a restricted job map or level", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            GatheringNotebookFact[] facts = [Fact(), Fact(20, completion: GatheringCompletion.Incomplete, sources: [Source()])];
            Check(browser.Query(facts, new(), [], 0).Rows.Count == 2);
            var incomplete = browser.Query(facts, new(Completion: GatheringCompletion.Incomplete), [], 0);
            Check(incomplete.Rows.Count == 1 && incomplete.Rows[0].ItemId == 20);
            Check(browser.Query(facts, new(Completion: GatheringCompletion.Unknown), [], 0).Rows.Count == 1);
            Check(browser.Query(facts, new(Map: new('A')), [], 0).Rows.Count == 1);
            Check(browser.Query(facts, new(MinLevel: 10, MaxLevel: 10), [], 0).Rows.Count == 1);
            Check(browser.Query(facts, new(Jobs: GatheringJobMask.Miner), [], 0).Rows.Count == 1);
            Check(browser.Query(facts, new(Jobs: GatheringJobMask.None), [], 0).Rows.Count == 0);
        });
        test("Not tracked has its own filter and retains map and location details", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            var source = Source();
            GatheringNotebookFact[] rows = [Fact(1, completion: GatheringCompletion.Incomplete),
                Fact(2, completion: GatheringCompletion.NotTracked, sources: [source]), Fact(3)];
            Check(browser.Query(rows, new(), [], 0).Rows.Count == 3);
            Check(browser.Query(rows, new(Completion: GatheringCompletion.Incomplete), [], 0).Rows.Single().ItemId == 1);
            Check(browser.Query(rows, new(Completion: GatheringCompletion.Unknown), [], 0).Rows.Single().ItemId == 3);
            var match = browser.Query(rows, new(Completion: GatheringCompletion.NotTracked, Map: new('A')), [], 0).Rows.Single();
            Check(match.ItemId == 2 && match.Sources.Single() == source);
        });
        test("Gathering map options and offered jobs rebuild for new source snapshots and clear with the page", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            GatheringNotebookFact[] first = [Fact(sources: [Source(0, "B"), Source(2, "A"), Source(0, "A")])];
            var maps = browser.Maps(first);
            Check(maps.Select(x => x.DisplayName).SequenceEqual(["A", "B"]) && ReferenceEquals(maps, browser.Maps(first)));
            Check(browser.Jobs(first) == (GatheringJobMask.Miner | GatheringJobMask.Botanist));
            GatheringNotebookFact[] next = [Fact(sources: [Source(5, "C")])];
            Check(browser.Maps(next).Select(x => x.DisplayName).SequenceEqual(["C"]) && browser.Jobs(next) == GatheringJobMask.Fisher);
            var result = browser.Query(next, new(), [], 0);
            browser.Clear();
            Check(!ReferenceEquals(result, browser.Query(next, new(), [], 0)));
            Check(browser.Maps([]).Count == 0 && browser.Jobs([]) == GatheringJobMask.None);
        });
        test("Gathering queries exclude known special-content sources by default and keep unclassified rows", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            var special = Source(0, "云冠") with
            {
                IsSpecialContentSource = true
            };
            var standard = Source(0, "森林");
            var mixed = Fact(20, sources: [special, standard]);
            GatheringNotebookFact[] facts =
            [
                Fact(10, sources: [special]),
                mixed,
                Fact(30)
            ];

            var standardOnly = browser.Query(facts, new(), [], 0);
            Check(standardOnly.Rows.Select(x => x.ItemId).SequenceEqual([20u, 30u]));
            Check(standardOnly.Rows[0].Sources.SequenceEqual([standard]));
            Check(browser.Maps(facts).Select(x => x.Territory).SequenceEqual(["森林"]));

            var allSources = browser.Query(facts, new()
            {
                IncludeSpecialSources = true
            }, [], 0);
            Check(allSources.Rows.Select(x => x.ItemId).SequenceEqual([10u, 20u, 30u]));
            Check(allSources.Rows[1].Sources.SequenceEqual([special, standard]));
            Check(browser.Maps(facts, includeSpecialSources: true)
                .Select(x => x.Territory).ToHashSet().SetEquals(["森林", "云冠"]));
        });
        test("Gathering query preserves source order so table sorting stays local", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            var rows = new[]
            {
                Fact(30, "锌矿", sources: [Source(0, "钟乳洞")]),
                Fact(10, "银矿", sources: [Source(0, "森林")]),
                Fact(20, "铜矿", sources: [Source(0, "森林")]),
                Fact(40, "未知", sources: [Source(0, "")]),
                Fact(50, "无来源")
            };
            var result = browser.Query(rows, new(), [], 0);
            Check(result.Rows.Select(x => x.ItemId).SequenceEqual([30u, 10u, 20u, 40u, 50u]));
            var filtered = browser.Query(rows, new(Map: new('森')), [], 0);
            Check(filtered.Rows.Select(x => x.ItemId).SequenceEqual([10u, 20u]));
        });
        test("Gathering territory filtering includes known areas without coordinates but never guesses a floor", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            var unknownFloor = Source() with
            {
                Location = null,
                LocationKind = GatheringLocationKind.Unknown,
                Area = new(10, "大陆", "洞窟")
            };
            var knownFloor = unknownFloor with
            {
                Area = new(10, "大陆", "洞窟", 20, "洞窟", "下层")
            };
            GatheringNotebookFact[] facts = [Fact(sources: [unknownFloor, knownFloor])];
            Check(browser.Query(facts, new(Map: new(10)), [], 0).Rows.Single().Sources.Count == 2);
            Check(browser.Query(facts, new(Map: new(10, 20)), [], 0).Rows.Single().Sources.SequenceEqual([knownFloor]));
            Check(browser.Query(facts, new(Map: new(10, 21)), [], 0).Rows.Count == 0);
            Check(browser.Maps(facts).Select(x => x.Key).SequenceEqual([new GatheringMapKey(10), new(10, 20)]));
        });
        test("Gathering area keys distinguish identical map names in different territories", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            var first = Source() with
            {
                Area = new(10, "甲区域", "同名地图")
            };
            var second = Source() with
            {
                Area = new(11, "乙区域", "同名地图")
            };
            GatheringNotebookFact[] facts = [Fact(10, sources: [first]), Fact(20, sources: [second])];
            Check(browser.Maps(facts).Count == 2);
            Check(browser.Query(facts, new(Map: new(11)), [], 0).Rows.Single().ItemId == 20);
        });
        test("Gathering options and sorting preserve region territory and subarea hierarchy", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            ItemGatheringSource In(GatheringArea area) => Source() with
            {
                Location = null,
                LocationKind = GatheringLocationKind.Unknown,
                Area = area
            };
            GatheringNotebookFact[] facts =
            [
                Fact(10, "乙", sources: [In(new(1, "B区域", "A地图"))]),
                Fact(20, "甲", sources: [In(new(2, "A区域", "B地图"))]),
                Fact(30, "下层", sources: [In(new(3, "A区域", "A地图", 31, "A地图", "下层"))]),
                Fact(40, "上层", sources: [In(new(3, "A区域", "A地图", 30, "A地图", "上层"))])
            ];
            var maps = browser.Maps(facts);
            Check(maps.Select(x => x.Key).SequenceEqual(
                [new GatheringMapKey(3), new(3, 30), new(3, 31), new(2), new(1)]));
            Check(maps[1].Hierarchy == "A区域 › A地图 › 上层");
            Check(browser.Query(facts, new(), [], 0).Rows.Select(x => x.ItemId)
                .SequenceEqual([10u, 20u, 30u, 40u]));
            Check(browser.Query(facts, new("B区域"), [], 0).Rows.Single().ItemId == 10);
            Check(browser.Query(facts, new("下层"), [], 0).Rows.Single().ItemId == 30);
        });
        test("Gathering type rows map to the correct gathering profession", () =>
        {
            Check(GatheringNotebookBrowser.Job(0) == GatheringJobMask.Miner);
            Check(GatheringNotebookBrowser.Job(1) == GatheringJobMask.Miner);
            Check(GatheringNotebookBrowser.Job(2) == GatheringJobMask.Botanist);
            Check(GatheringNotebookBrowser.Job(3) == GatheringJobMask.Botanist);
            Check(GatheringNotebookBrowser.Job(4) == GatheringJobMask.Fisher);
            Check(GatheringNotebookBrowser.Job(5) == GatheringJobMask.Fisher);
            Check(GatheringNotebookBrowser.Job(6) == GatheringJobMask.None);
            Check(GatheringNotebookBrowser.Profession(16) == GatheringJobMask.Miner);
            Check(GatheringNotebookBrowser.Profession(17) == GatheringJobMask.Botanist);
            Check(GatheringNotebookBrowser.Profession(18) == GatheringJobMask.Fisher);
            Check(GatheringNotebookBrowser.Profession(19) == GatheringJobMask.None);
        });
        test("Gathering pinyin shares member names and refreshes when pronunciations become available", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            GatheringNotebookFact[] facts = [Fact(name: "灵银块")];
            CatalogItem[] catalog = [new(10, "灵银块", "", true), new(20, "矿石", "", false)];
            var query = new GatheringNotebookQuery("lyinkuai");
            Check(browser.Query(facts, query, catalog, 0).Rows.Count == 0);
            var indexed = ItemNameSearchIndex.Build(catalog);
            var result = browser.Query(facts, query, indexed, 1);
            Check(result.Rows.Count == 1 && result.Rows[0].Name == "灵银块");
            foreach (var text in new[] { "lingyink", "yink", "LYK", "l*yinkuai" })
                Check(browser.Query(facts, new(text), indexed, 1).Rows.Count == 1);
            Check(browser.Query(facts, new("矿石"), indexed, 1).Rows.Count == 0);
            Check(browser.Query(facts, query, [], 2).Rows.Count == 0);
        });
        test("Gathering default queries avoid catalog scans and phonetic queries reuse their member index", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            GatheringNotebookFact[] facts = [Fact(name: "灵银块")];
            var catalog = new CountingCatalog(ItemNameSearchIndex.Build(
                [new(10, "灵银块", "", true), new(20, "矿石", "", false)]));
            Check(browser.Query(facts, new(), catalog, 1).Rows.Count == 1);
            Check(browser.Query(facts, new("灵银"), catalog, 1).Rows.Count == 1);
            Check(catalog.Enumerations == 0);
            Check(browser.Query(facts, new("lyinkuai"), catalog, 1).Rows.Count == 1);
            Check(browser.Query(facts, new("yink"), catalog, 1).Rows.Count == 1);
            Check(catalog.Enumerations == 1);
            Check(browser.Query(facts, new("LYK"), catalog, 2).Rows.Count == 1);
            Check(catalog.Enumerations == 2);
            browser.Clear();
            Check(browser.Query(facts, new("l*yinkuai"), catalog, 2).Rows.Count == 1);
            Check(catalog.Enumerations == 3);
        });
        test("Gathering invalid regex and oversized searches stay local and recover after editing", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            GatheringNotebookFact[] facts = [Fact()];
            var invalid = browser.Query(facts, new("["), [], 0);
            Check(invalid.ErrorCode == "gatheringNotebook.invalidRegex" && invalid.Rows.Count == 0);
            Check(ReferenceEquals(invalid, browser.Query(facts, new("["), [], 0)));
            Check(browser.Query(facts, new(new string('a', 513)), [], 0).ErrorCode == "search.tooLong");
            Check(browser.Query(facts, new("矿石"), [], 0).Rows.Count == 1);
        });
        test("Gathering regex timeout discards any matched prefix and does not escape the query boundary", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            GatheringNotebookFact[] facts = [Fact(name: "safe"), Fact(20, new string('a', 10_000) + "!")];
            var result = browser.Query(facts, new("^safe$|^(a+)+$"), [], 0);
            Check(result.ErrorCode == "search.regexTimeout" && result.Rows.Count == 0);
            Check(browser.Query(facts, new("safe"), [], 0).Rows.Count == 1);
        });
        test("Gathering whole query deadline discards partial results and caches failure until filters change", () =>
        {
            var clock = new TestClock { Step = TimeSpan.FromMilliseconds(10).Ticks };
            var browser = new GatheringNotebookBrowser(clock);
            var facts = Enumerable.Range(1, 10).Select(x => Fact((uint)x)).ToArray();
            var result = browser.Query(facts, new(), [], 0);
            Check(result.ErrorCode == "gatheringNotebook.queryTimeout" && result.Rows.Count == 0);
            clock.Step = 0;
            Check(ReferenceEquals(result, browser.Query(facts, new(), [], 0)));
            browser.Clear();
            Check(browser.Query(facts, new(), [], 0).Rows.Count == facts.Length);
        });
        test("Gathering cancelled queries including cache hits never publish success", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            GatheringNotebookFact[] facts = [Fact()];
            browser.Query(facts, new(), [], 0);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            try
            {
                browser.Query(facts, new(), [], 0, cancel.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            throw new Exception("Expected cancellation.");
        });
        test("Gathering oversized snapshots do not expose truncated maps or query rows", () =>
        {
            var browser = new GatheringNotebookBrowser(new TestClock());
            var facts = Enumerable.Repeat(Fact(), GatheringNotebookBrowser.MaximumItems + 1).ToArray();
            Check(browser.Maps(facts).Count == 0);
            Check(browser.Query(facts, new(), [], 0).ErrorCode == "gatheringNotebook.dataTooLarge");
            GatheringNotebookFact[] manySources = [Fact(sources: Enumerable.Repeat(Source(), 100_001).ToArray())];
            Check(browser.Maps(manySources).Count == 0 && browser.Jobs(manySources) == GatheringJobMask.None);
            Check(browser.Query(manySources, new(), [], 0).Rows.Count == 0);
            Check(browser.Query(manySources, new(), [], 0).ErrorCode == "gatheringNotebook.dataTooLarge");
        });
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
        public int Count => items.Count;
        public CatalogItem this[int index] => items[index];
        public IEnumerator<CatalogItem> GetEnumerator()
        {
            Enumerations++;
            return items.GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
