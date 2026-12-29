using System.Text.Json;

using Aetherfolio.Core;

internal static class ItemDescriptionSearchTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Description search is opt in and does not read descriptions for name or exact ID matches", () =>
        {
            var browser = Browser();
            var calls = 0;
            string? Read(uint id)
            {
                calls++;
                return id == 10 ? "这条鱼是湖中之王。" : null;
            }
            var query = Query("之王");
            Check(browser.Query(query, readDescription: Read).Total == 0 && calls == 0);
            Check(browser.Query(query with
            {
                Text = "10",
                Options = new(IncludeDescription: true)
            },
                readDescription: Read).Rows.Single().Item.Id == 10 && calls == 0);
            Check(browser.Query(query with
            {
                Text = "湖鱼",
                Options = new(IncludeDescription: true)
            },
                readDescription: Read).Rows.Single().Item.Id == 10);
            // 名称未匹配的其他物品仍会检查其描述；目标物品10无需读取。
            Check(calls == 1);
        });

        test("Description regex finds named fish and reuses one transient text across quality variants", () =>
        {
            var browser = Browser();
            var reads = new List<uint>();
            var result = browser.Query(Query("湖中.*之王") with
            {
                Options = new(IncludeDescription: true)
            },
                readDescription: id =>
                {
                    reads.Add(id);
                    return id == 10 ? "这条鱼是湖中之王。" : "";
                });
            Check(result.Total == 1 && result.Rows.Single().Item.Id == 10);
            Check(result.MatchingItems.SetEquals([new(10), new(10, true)]));
            Check(reads.SequenceEqual([10u, 20u]));
        });

        test("Description keywords combine name and description while keeping quality and attributes mandatory", () =>
        {
            var browser = Browser();
            var query = Query("湖鱼 之王") with
            {
                UseRegex = false,
                Options = new(IncludeDescription: true),
                Quality = ItemQualityFilter.Hq
            };
            var result = browser.Query(query, readDescription: _ => "湖中之王");
            Check(result.Rows.Single().Key == new ItemKey(10, true));
            Check(browser.Query(query with
            {
                Text = "湖鱼 不存在"
            }, readDescription: _ => "湖中之王").Total == 0);
            Check(browser.Query(query with
            {
                Options = new(Tradable: true, IncludeDescription: true)
            },
                readDescription: _ => "湖中之王").Total == 0);
        });

        test("Description cancellation stops scans and a later query reads fresh text without retaining the reader", () =>
        {
            var browser = Browser();
            var query = Query("之王") with
            {
                Options = new(IncludeDescription: true)
            };
            using var cancellation = new CancellationTokenSource();
            var cancelled = false;
            try
            {
                browser.Query(query, cancellation.Token, _ =>
                {
                    cancellation.Cancel();
                    return "之王";
                });
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            Check(cancelled);
            Check(browser.Query(query, readDescription: _ => "普通鱼").Total == 0);
            Check(browser.Query(query, readDescription: id => id == 10 ? "之王" : null).Total == 1);
        });

        test("Description option survives filter snapshots while older snapshots keep it disabled", () =>
        {
            var query = Query("之王") with
            {
                Options = new(IncludeDescription: true)
            };
            var filter = ItemBrowseFilter.FromQuery(query);
            var restored = JsonSerializer.Deserialize<ItemBrowseFilter>(JsonSerializer.Serialize(filter))!;
            Check(restored.Options?.IncludeDescription == true
                && SavedItemFilterRegistry.Equivalent(filter, restored)
                && !SavedItemFilterRegistry.Equivalent(filter, filter with
                {
                    Options = new()
                }));
            Check(JsonSerializer.Deserialize<ItemSearchOptions>("{}")?.IncludeDescription == false);
        });
    }

    private static ItemBrowser Browser()
        => new([new(10, "湖鱼", "水产品", true), new(20, "河鱼", "水产品", false)],
            new("test", "test", DataQuality.Unknown), [], new());

    private static ItemBrowseQuery Query(string text)
        => new(text, Scope: ItemBrowseScope.Catalog, Source: InventorySourceFilter.All, UseRegex: true);

    private static void Check(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Item description search assertion failed.");
    }
}
