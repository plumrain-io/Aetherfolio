using System.Diagnostics;

using Aetherfolio.Core;

static class ItemBrowserTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item browser assertion failed.");
    }
    private static readonly CatalogItem[] Catalog = [new(2, "火之碎晶", "水晶", false), new(10, "白桦 原木", "木材", true), new(20, "白桦 木材", "木材", true)];
    private static InventorySnapshot Snapshot(DataQuality quality = DataQuality.Fresh, bool complete = true)
        => new("test", "private-owner", quality, new Dictionary<ItemKey, long> { [new(10)] = 23, [new(10, true)] = 7 }, complete);
    private static ItemBrowser Browser(PersonalData? data = null, InventorySnapshot? snapshot = null)
        => new(Catalog, snapshot ?? Snapshot(), [new(new(10), 2), new(new(10, true), 1)], data ?? new());
    private static ItemBrowseQuery All => new(Scope: ItemBrowseScope.Catalog);

    public static void Register(Action<string, Action> test)
    {
        test("Owned catalog includes each known source without adding absent quality variants", () =>
        {
            StorageContainer[] storage = [
                new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display, [new(0, new ItemKey(10), 23)]),
                new("retainer", 1, 12999, 175, DataQuality.Stale, true, SlotPositionKind.Unknown, [new(0, new ItemKey(20), 4)]),
                new("saddlebag", 0, 4000, 35, DataQuality.Stale, true, SlotPositionKind.Display, [new(0, new ItemKey(10, true), 7)])];
            var browser = new ItemBrowser(Catalog, Snapshot(), [new(new(10), 1)], new(), storage);
            var query = All with
            {
                Source = InventorySourceFilter.All,
                OwnedOnly = true
            };
            var page = browser.Query(query);
            Check(page.Rows.Select(x => x.Key).SequenceEqual([new ItemKey(10), new(20)]));
            Check(page.MatchingItems.SetEquals([new ItemKey(10), new(10, true), new(20)]));
            Check(page.Rows[0].CatalogQualities is { MatchesNq: true, MatchesHq: true, MatchedQuantity: 30 });
            Check(browser.Query(query with
            {
                Source = InventorySourceFilter.Retainers
            }).Rows.Single().Key == new ItemKey(20));
            Check(browser.Query(query with
            {
                Source = InventorySourceFilter.Saddlebags
            }).Rows.Single().Key == new ItemKey(10, true));
            Check(browser.Query(query with
            {
                Owner = 2
            }).Total == 0);
            Check(browser.Query(query with
            {
                OwnedOnly = false
            }).Rows.Any(x => x.Key == new ItemKey(2)));
        });
        test("Owned catalog requires known positive quantity and presence even when a policy exists", () =>
        {
            var personal = new PersonalData();
            personal.GetOrCreate(new(20)).Tags = ["收藏"];
            var query = All with
            {
                OwnedOnly = true
            };
            Check(Browser(personal, Snapshot(DataQuality.Unavailable)).Query(query).Total == 0);
            Check(new ItemBrowser(Catalog, Snapshot(), [], personal).Query(query).Total == 0);
            var owned = Browser(personal).Query(query).Rows.Single();
            Check(owned.Key == new ItemKey(10) && owned.CatalogQualities is { Nq.Count.Quantity: 23, Hq.Count.Quantity: 7 });
            Check(Browser(personal).Query(query with
            {
                OwnedOnly = false
            }).Rows.Any(x => x.Key == new ItemKey(20)));
        });
        test("Inventory browser aggregates slot presence by item and keeps HQ separate", () =>
        {
            var browser = new ItemBrowser(Catalog, Snapshot(), [new(new(10), 1), new(new(10), 1), new(new(10, true), 1)], new());
            var result = browser.Query(new());
            Check(result.Total == 2 && result.Rows[0].Key == new ItemKey(10) && result.Rows[0].Slots == 2);
            Check(result.Rows[0].Count.Quantity == 23 && result.Rows[1].Key == new ItemKey(10, true) && result.Rows[1].Count.Quantity == 7);
        });
        test("Catalog search supports Chinese multiword AND and exact numeric identity", () =>
        {
            var browser = Browser();
            Check(browser.Query(All with
            {
                Text = "白桦\u3000原木"
            }).Total == 1);
            Check(browser.Query(All with
            {
                Text = "2"
            }).Rows.Single().Key == new ItemKey(2));
            Check(browser.Query(All with
            {
                Text = "10 原木",
                Quality = ItemQualityFilter.Hq
            }).Rows.Single().Key == new ItemKey(10, true));
            Check(browser.Query(All with
            {
                Text = "白桦 不存在"
            }).Total == 0);
        });
        test("Numeric regex-mode queries select exact identity and preserve other filters", () =>
        {
            var browser = new ItemBrowser([new(10, "原木", "材料", true), new(110, "10号家具", "家具", false)],
                Snapshot(), [], new());
            var query = All with
            {
                UseRegex = true,
                Text = " 0010 "
            };
            var exact = browser.Query(query);
            Check(exact.Rows.Single().Key == new ItemKey(10));
            Check(exact.MatchingItems.SetEquals([new ItemKey(10), new(10, true)]));
            Check(browser.Query(query with
            {
                Quality = ItemQualityFilter.Hq
            }).Rows.Single().Key == new ItemKey(10, true));
            Check(browser.Query(query with
            {
                Category = "家具"
            }).Total == 0);
            Check(browser.Query(query with
            {
                Text = "0"
            }).Total == 0);
            Check(browser.Query(query with
            {
                Text = "10号"
            }).Rows.Single().Key.ItemId == 110);
        });
        test("Tags combine with category quality policy and text without searching notes", () =>
        {
            var personal = new PersonalData();
            var profile = personal.GetOrCreate(new(10, true));
            profile.Tags = ["Craft", "木工", "craft"];
            profile.IsProtected = true;
            profile.Note = "private-note-search";
            var browser = Browser(personal);
            var result = browser.Query(All with
            {
                Text = "cRAFt 白桦",
                Category = "木材",
                Tag = "CRAFT",
                Quality = ItemQualityFilter.Hq,
                Policy = ItemPolicyFilter.Protected
            });
            Check(result.Total == 1 && result.Rows[0].Tags.Count == 2);
            Check(browser.Query(All with
            {
                Text = "private-note-search"
            }).Total == 0);
            Check(browser.Query(All with
            {
                Tag = "cra"
            }).Total == 0);
            Check(browser.Query(All with
            {
                Category = "水晶",
                Tag = "Craft"
            }).Total == 0);
        });
        test("Catalog paging retains more than 80 matches and has deterministic ties", () =>
        {
            var catalog = Enumerable.Range(1, 205).Reverse().Select(id => new CatalogItem((uint)id, "相同名称", "材料", true));
            var browser = new ItemBrowser(catalog, Snapshot(), [], new());
            var keys = new List<ItemKey>();
            for (var i = 0; i < 7; i++)
            {
                var page = browser.Query(All with
                {
                    Sort = ItemBrowseSort.Name,
                    Page = i
                });
                Check(page.Total == 205 && page.PageCount == 7 && page.Page == i);
                Check(page.MatchingItems.Count == 410 && page.Rows.All(x => x.CatalogQualities is { MatchesNq: true, MatchesHq: true }));
                keys.AddRange(page.Rows.Select(x => x.Key));
            }
            Check(keys.Count == 205 && keys.Distinct().Count() == 205 && keys[0].ItemId == 1 && keys[^1].ItemId == 205);
            Check(browser.Query(All with
            {
                Page = int.MaxValue
            }).Page == 6);
            Check(browser.Query(All with
            {
                Page = -1
            }).Page == 0);
        });
        test("Changing filters clamps a now empty last page", () =>
        {
            var page = Browser().Query(All with
            {
                Text = "missing",
                Page = 500
            });
            Check(page.Total == 0 && page.Page == 0 && page.PageCount == 1 && page.Rows.Count == 0);
        });
        test("Catalog quality grouping preserves exact matching policies locations and full holdings", () =>
        {
            var personal = new PersonalData();
            personal.GetOrCreate(new(10)).Tags = ["普通"];
            personal.GetOrCreate(new(10, true)).Tags = ["精选"];
            personal.GetOrCreate(new(10, true)).IsProtected = true;
            StorageContainer[] storage = [
                new("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Display,
                    [new(0, new ItemKey(10), 23), new(1, new ItemKey(10, true), 7)]),
                new("retainer", 1, 12999, 175, DataQuality.Stale, true, SlotPositionKind.Unknown,
                    [new(0, new ItemKey(10), 40), new(1, new ItemKey(10, true), 9)])];
            var browser = new ItemBrowser(Catalog, Snapshot(), [new(new(10), 1), new(new(10, true), 1)], personal, storage);
            var result = browser.Query(All with
            {
                Tag = "精选",
                Source = InventorySourceFilter.Retainers
            });
            var row = result.Rows.Single();
            var pair = row.CatalogQualities!;
            var nqRow = pair.Nq!;
            var hqRow = pair.Hq!;
            Check(row.Key == new ItemKey(10, true) && result.MatchingItems.SetEquals([new ItemKey(10, true)]));
            Check(pair is { MatchesNq: false, MatchesHq: true, MatchedQuantity: 9 } && pair.Matching(false) is null);
            Check(hqRow.IsProtected && nqRow.Tags.Single() == "普通" && !nqRow.IsProtected);
            Check(nqRow.Count.Quantity == 40 && hqRow.Count.Quantity == 9);
            Check(row.Locations.All(x => x.Source == "retainer" && x.Item == row.Key));
            Check(nqRow.Holdings.Current.Quantity == 23 && hqRow.Holdings.Current.Quantity == 7);
            Check(nqRow.Holdings.RetainersKnownQuantity == 40 && hqRow.Holdings.RetainersKnownQuantity == 9);
            Check(browser.Query(All with
            {
                Quality = ItemQualityFilter.Hq
            }).Rows.All(x => x.Key.IsHQ
                && x.CatalogQualities is { MatchesNq: false, MatchesHq: true }));
            var personalRows = browser.Query(new(Scope: ItemBrowseScope.Personal));
            Check(personalRows.Rows.Select(x => x.Key).SequenceEqual([new ItemKey(10), new(10, true)])
                && personalRows.Rows.All(x => x.CatalogQualities is null));
        });
        test("Catalog preserves unknown quality and source counts without turning them into zero", () =>
        {
            var snapshot = new InventorySnapshot("test", "test", DataQuality.Fresh,
                new Dictionary<ItemKey, long> { [new(10)] = 23 }, false);
            var browser = new ItemBrowser(Catalog, snapshot, [new(new(10), 1)], new());
            var rows = browser.Query(All).Rows;
            Check(rows.Single(x => x.Item.Id == 2).CatalogQualities is { Hq: null });
            var pair = rows.Single(x => x.Item.Id == 10).CatalogQualities!;
            Check(pair is { Nq.Count.Quantity: 23, Hq.Count.Quantity: null, MatchedQuantity: null });
            Check(pair.Nq!.Holdings.RetainersKnownQuantity is null && pair.Hq!.Holdings.Current.Quantity is null);
            var nq = browser.Query(All with
            {
                Text = "10",
                Quality = ItemQualityFilter.Nq
            }).Rows.Single().CatalogQualities!;
            Check(nq.MatchedQuantity == 23 && !nq.MatchesHq && nq.Hq!.Count.Quantity is null);
        });
        test("Unknown unavailable and partial missing counts never produce zero or excess", () =>
        {
            var personal = new PersonalData();
            personal.GetOrCreate(new(20)).RetainQuantity = 4;
            foreach (var quality in new[] { DataQuality.Unknown, DataQuality.Unavailable })
            {
                var browser = Browser(personal, Snapshot(quality));
                Check(browser.Query(new()).Total == 0);
                Check(browser.Query(All).Rows.All(x => x.Count.Quantity is null && x.ExcessQuantity is null && x.RetainShortage is null));
            }
            var row = Browser(personal, Snapshot(complete: false)).Query(All with
            {
                Text = "20",
                Quality = ItemQualityFilter.Nq
            }).Rows.Single();
            Check(row.Count.Quantity is null && row.RetainShortage is null);
            Check(Browser(personal).Query(All with
            {
                Policy = ItemPolicyFilter.Shortage
            }).Total == 1);
        });
        test("Stale counts remain visible but cannot create organizing suggestions", () =>
        {
            var data = new PersonalData();
            data.GetOrCreate(new(10)).RetainQuantity = 5;
            var browser = Browser(data, Snapshot(DataQuality.Stale));
            var row = browser.Query(new()).Rows.First();
            Check(row.Count.Quantity == 23 && row.ExcessQuantity is null && row.RetainShortage is null);
            Check(browser.Query(All with
            {
                Policy = ItemPolicyFilter.Excess
            }).Total == 0);
        });
        test("Tag-only and protected profiles never suggest all items are excess", () =>
        {
            var data = new PersonalData();
            data.GetOrCreate(new(10)).Tags = ["收藏"];
            Check(Browser(data).Query(All with
            {
                Policy = ItemPolicyFilter.Excess
            }).Total == 0);
            data.GetOrCreate(new(10)).RetainQuantity = 5;
            Check(Browser(data).Query(All with
            {
                Policy = ItemPolicyFilter.Excess
            }).Rows.Single().ExcessQuantity == 18);
            data.GetOrCreate(new(10)).IsProtected = true;
            Check(Browser(data).Query(All with
            {
                Policy = ItemPolicyFilter.Excess
            }).Total == 0);
        });
        test("Personal view includes absent items and preserves missing catalog identities", () =>
        {
            var data = new PersonalData();
            data.GetOrCreate(new(999, true)).Note = "remember";
            data.GetOrCreate(new(2)); // 空策略不应污染个人标记视角。
            var page = Browser(data).Query(All with
            {
                Scope = ItemBrowseScope.Personal
            });
            Check(page.Total == 1 && page.Rows[0].Key == new ItemKey(999, true));
            Check(page.Rows[0].Item.Name == "#999" && page.Rows[0].Count.Quantity == 0);
        });
        test("Index freezes catalog presence and policy inputs", () =>
        {
            var data = new PersonalData();
            var profile = data.GetOrCreate(new(10));
            profile.Tags = ["before"];
            profile.RetainQuantity = 5;
            var catalog = Catalog.ToList();
            var slots = new List<InventoryPresence> { new(new(10), 2) };
            var browser = new ItemBrowser(catalog, Snapshot(), slots, data);
            catalog.Clear();
            slots.Clear();
            profile.Tags[0] = "after";
            profile.IsProtected = true;
            profile.RetainQuantity = 100;
            var row = browser.Query(new()).Rows.Single();
            Check(row.Tags.Single() == "before" && !row.IsProtected && row.ExcessQuantity == 18 && row.Slots == 2);
        });
        test("Quantity and excess sorting put known values first with stable identity ties", () =>
        {
            var data = new PersonalData();
            data.GetOrCreate(new(10)).RetainQuantity = 20;
            data.GetOrCreate(new(10, true)).RetainQuantity = 1;
            var browser = Browser(data, Snapshot(complete: false));
            Check(browser.Query(All with
            {
                Sort = ItemBrowseSort.Quantity
            }).Rows[0].Key == new ItemKey(10));
            var rows = browser.Query(All with
            {
                Sort = ItemBrowseSort.Excess
            }).Rows;
            Check(rows[0].Key == new ItemKey(10) && rows[0].CatalogQualities is { MatchedQuantity: 30, MatchedExcess: 9 });
            Check(rows[^1].Count.Quantity is null);
            var inventory = browser.Query(new(Sort: ItemBrowseSort.Excess)).Rows;
            Check(inventory[0].Key == new ItemKey(10, true) && inventory[0].ExcessQuantity == 6 && inventory[1].ExcessQuantity == 3);
        });
        test("Retain long maximum cannot overflow difference arithmetic", () =>
        {
            var data = new PersonalData();
            data.GetOrCreate(new(10)).RetainQuantity = long.MaxValue;
            var row = Browser(data).Query(All with
            {
                Text = "10",
                Quality = ItemQualityFilter.Nq
            }).Rows.Single();
            Check(row.RetainShortage == long.MaxValue - 23 && row.ExcessQuantity == 0);
        });
        test("Failed policy edit or persistence keeps original state including nested tags", () =>
        {
            var data = new PersonalData();
            var original = data.GetOrCreate(new(10));
            original.Tags = ["original"];
            original.Note = "keep";
            var threw = false;
            try
            {
                _ = PersonalDataEditor.SaveChanges(data, candidate =>
{
    candidate.Items[0].Tags[0] = "changed";
    candidate.Items.Clear();
}, _ => throw new IOException("simulated"));
            }
            catch (IOException)
            {
                threw = true;
            }
            Check(threw && data.Items.Count == 1 && original.Tags.Single() == "original" && original.Note == "keep");
        });
        test("Successful policy persistence changes only selected quality and reloads from disk", () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "Aetherfolio-browser-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new PersonalDataStore(Path.Combine(directory, "personal.json"));
                var data = new PersonalData();
                data.GetOrCreate(new(10)).Tags = ["nq"];
                TagRegistry.Create(data, "nq");
                TagRegistry.Create(data, "hq");
                var saved = PersonalDataEditor.SaveChanges(data, candidate =>
{
    var policy = candidate.GetOrCreate(new(10, true));
    policy.Tags = ["hq"];
    policy.RetainQuantity = 9;
}, store.Save);
                Check(data.Items.Count == 1 && saved.Items.Count == 2);
                var loaded = store.Load().Data;
                Check(loaded.Items.Single(x => x.Item == new ItemKey(10)).Tags.Single() == "nq");
                Check(loaded.Items.Single(x => x.Item.IsHQ).RetainQuantity == 9);
            }
            finally
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, true);
            }
        });
        test("Unsaved policy detection ignores tag formatting but preserves quality and note differences", () =>
        {
            var data = new PersonalData();
            var policy = data.GetOrCreate(new(10));
            policy.Tags = ["Craft", "木工"];
            policy.Note = "keep";
            policy.IsProtected = true;
            policy.RetainQuantity = 8;
            Check(PersonalDataEditor.Matches(data, new(10), " 木工，craft,CRAFT ", "keep", true, 8));
            Check(!PersonalDataEditor.Matches(data, new(10, true), "木工,craft", "keep", true, 8));
            Check(!PersonalDataEditor.Matches(data, new(10), "木工,craft", "changed", true, 8));
            Check(!PersonalDataEditor.Matches(data, new(10), "木工,craft", "keep", true, 9));
            Check(PersonalDataEditor.Matches(data, new(20), " ,， ", "", false, 0));
        });
        test("Large synthetic catalog retains every item and quality identity with bounded grouped pages", () =>
        {
            var timer = Stopwatch.StartNew();
            var browser = new ItemBrowser(Enumerable.Range(1, 50000).Select(id => new CatalogItem((uint)id, "测试材料" + id, "合成素材", id % 2 == 0)), Snapshot(), [], new());
            var indexMs = timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            var page = browser.Query(All with
            {
                Text = "测试材料",
                Page = 1666
            });
            Check(page.Total == 50000 && page.PageCount == 1667 && page.Rows.Count == 20 && page.Rows[^1].Key == new ItemKey(50000));
            Check(page.MatchingItems.Count == 75000 && page.Rows[^1].CatalogQualities is { MatchesNq: true, MatchesHq: true });
            Console.WriteLine($"INFO synthetic catalog: items={page.Total} variants={page.MatchingItems.Count} indexMs={indexMs:F2} queryMs={timer.Elapsed.TotalMilliseconds:F2}");
        });
        test("Browser trace cannot leak queries tags notes owner or raw inventory", () =>
        {
            var listener = new Capture();
            CoreTrace.Source.Listeners.Add(listener);
            try
            {
                var data = new PersonalData();
                data.GetOrCreate(new(10)).Tags = ["private-tag"];
                data.Items[0].Note = "private-note";
                Browser(data).Query(All with
                {
                    Text = "private-query"
                });
                var text = string.Join("\n", listener.Messages);
                Check(text.Contains("items.query.complete") && !text.Contains("private-") && !text.Contains("23"));
            }
            finally
            {
                CoreTrace.Source.Listeners.Remove(listener);
                listener.Dispose();
            }
        });
        test("Invalid page sizes fail before allocating unbounded results", () =>
        {
            foreach (var size in new[] { 0, -1, 101, int.MaxValue })
            {
                var threw = false;
                try
                {
                    Browser().Query(All with
                    {
                        PageSize = size
                    });
                }
                catch (ArgumentOutOfRangeException)
                {
                    threw = true;
                }
                Check(threw);
            }
        });
    }
    private sealed class Capture : TraceListener
    {
        public List<string> Messages { get; } = [];
        public override void Write(string? message)
        {
        }
        public override void WriteLine(string? message)
        {
        }
        public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id, string? message) => Messages.Add(message ?? "");
    }
}
