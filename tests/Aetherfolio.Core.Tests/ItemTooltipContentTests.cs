using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

internal static class ItemTooltipContentTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Tooltip content assertion failed.");
    }

    private static ItemTooltipContentSnapshot Content(string locale = "zh-CN", int limit = 50,
        bool locations = true, bool patch = false)
    {
        var text = new TextLocalizer(UiText.LoadAll());
        text.SetLocale(locale);
        var storage = new ItemTooltipHoldingsIndex([
            new("retainer", 1, 10000, 35, DataQuality.Stale, false, SlotPositionKind.Unknown,
                [new(0, new ItemKey(10), 2), new(1, new ItemKey(10, true), 3)]),
            new("retainer", 1, 10001, 35, DataQuality.Stale, false, SlotPositionKind.Display,
                [new(0, new ItemKey(10), 5)]),
            new("saddlebag", 0, 4000, 35, DataQuality.Stale, false, SlotPositionKind.Display,
                [new(0, new ItemKey(10), 4)])]);
        var inventory = new InventorySnapshot("test", "test", DataQuality.Fresh,
            new Dictionary<ItemKey, long> { [new(10)] = 1000, [new(10, true)] = 200 }, true);
        return new(inventory, storage, new IngredientPatchIndex([(10, 20, 7.2m)]),
            new Dictionary<(string, int), string>
            {
                [("current", 0)] = text.T("info.tooltipBackpack"),
                [("retainer", 1)] = "雇员 1",
                [("saddlebag", 0)] = text.T("storage.source.saddlebags")
            }, text, text.Culture, locations, limit, patch);
    }

    public static void Register(Action<string, Action> test)
    {
        test("Tooltip follows a weapon from equipped to armoury and counts two actual copies only once each", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var inventory = new InventorySnapshot("bags", "current", DataQuality.Fresh, isComplete: true);
            var names = new Dictionary<(string, int), string>
            {
                [("equipped", 0)] = text.T("storage.source.equipped"),
                [("armory", 0)] = text.T("storage.source.armory")
            };
            string Render(bool worn, bool stored)
            {
                StorageContainer gear = new("equipped", 0, 1000, 14, DataQuality.Fresh, true, SlotPositionKind.Display,
                    worn ? [new(0, new(10), 1)] : []);
                StorageContainer armory = new("armory", 0, 3500, 50, DataQuality.Fresh, true, SlotPositionKind.Storage,
                    stored ? [new(0, new(10), 1)] : []);
                var snapshot = new ItemTooltipContentSnapshot(inventory, new([armory, gear]), null, names, text, text.Culture, true, 14, false);
                return snapshot.Build(new(10))!;
            }
            var wornOnly = Render(true, false);
            Check(wornOnly.Contains("装备中 · 1") && !wornOnly.Contains("未持有") && !wornOnly.Contains("兵装库"));
            var storedOnly = Render(false, true);
            Check(storedOnly.Contains("兵装库 · 1") && !storedOnly.Contains("装备中") && !storedOnly.Contains("合计"));
            var both = Render(true, true);
            Check(both.Contains("装备中 · 1" + Environment.NewLine + "　兵装库 · 1") && both.Contains("已记录合计 · 2"));
            Check(Render(false, false).Contains(text.T("info.tooltipBackpackEmpty")));
        });
        test("Equipped search distinguishes HQ rings and complete zero from unavailable without granting bag stock or space", () =>
        {
            StorageContainer gear = new("equipped", 0, 1000, 14, DataQuality.Fresh, true, SlotPositionKind.Display,
                [new(11, new(10), 1), new(12, new(10, true), 1)]);
            var inventory = new InventorySnapshot("bags", "current", DataQuality.Fresh, isComplete: true);
            var browser = new ItemBrowser([new(10, "Ring", "Gear", true)], inventory, [], new(), [gear]);
            var row = browser.Query(new(Source: InventorySourceFilter.Equipped, Quality: ItemQualityFilter.Hq)).Rows.Single();
            Check(row.Key == new ItemKey(10, true) && row.Count.Quality == DataQuality.Fresh && row.Count.Quantity == 1
                && row.Holdings.EquippedKnownQuantity == 1 && row.Holdings.Current.Quantity == 0
                && row.Holdings.ArmoryKnownQuantity is null && row.Locations.Single().Slot == 12);
            Check(browser.Query(new(Source: InventorySourceFilter.All)).Total == 2);
            Check(browser.Query(new(Source: InventorySourceFilter.Armory)).Total == 0);
            Check(browser.Query(new(Source: InventorySourceFilter.Current)).Total == 0);
            Check(ItemHoldings.Read(new(20), inventory, [gear]).EquippedKnownQuantity == 0);
            Check(ItemHoldings.Read(new(20), inventory, []).EquippedKnownQuantity is null);
            var stale = new StorageContainer("equipped", 0, 1000, 14, DataQuality.Stale, true, SlotPositionKind.Display, gear.Slots);
            Check(ItemHoldings.Read(new(20), inventory, [stale]).EquippedKnownQuantity is null);
            Check(ItemHoldings.Read(new(10), inventory, [stale]).EquippedKnownQuantity == 1);
            Check(InventoryCapacity.Calculate([gear], []).SequenceEqual(InventoryCapacity.Calculate([], [])));
            var pair = browser.Query(new(Scope: ItemBrowseScope.Catalog, Source: InventorySourceFilter.Equipped,
                OwnedOnly: true)).Rows.Single().CatalogQualities!;
            Check(pair.MatchesNq && pair.MatchesHq && pair.Nq!.Holdings.EquippedKnownQuantity == 1
                && pair.Hq!.Holdings.EquippedKnownQuantity == 1);
            var tooltip = new ItemTooltipHoldingsIndex([gear]).Read(10, inventory).Single();
            Check(tooltip.Nq == 1 && tooltip.Hq == 1 && tooltip.Total == 2);
        });
        test("Armoury is separate from bags, contributes to owned totals and keeps estimated sale quantities separate", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var at = DateTimeOffset.UtcNow;
            var sale = RetainerMarketSnapshot.FromRoster(55, at.AddMinutes(1), 4, RetainerMarketTests.Sample(at));
            StorageContainer armory = new("armory", 0, 3300, 50, DataQuality.Fresh, true, SlotPositionKind.Storage,
                [new(0, new ItemKey(10), 1), new(1, new ItemKey(10, true), 1), new(2, new ItemKey(10), 1, true)]);
            var inventory = new InventorySnapshot("bags", "current", DataQuality.Fresh,
                new Dictionary<ItemKey, long> { [new(10)] = 2 }, true);
            var holdings = new ItemTooltipHoldingsIndex([armory, sale.Present(1)]);
            var names = new Dictionary<(string, int), string>
            {
                [("current", 0)] = "Bag",
                [("retainer", 1)] = "R1",
                [("armory", 0)] = text.T("storage.source.armory")
            };
            var result = new ItemTooltipContentSnapshot(inventory, holdings, null, names, text, text.Culture, true, 13, false).Build(new(10))!;
            Check(result.Contains("兵装库") && result.Contains("NQ 1 / HQ 1") && result.Contains("NQ 3 / HQ 1"));
            Check(result.Contains("R1 · 出售中") && result.Contains("≈12"));
        });
        test("Armoury counts support owned search, quality filters and unknown versus complete zero without adding bag capacity", () =>
        {
            var pages = ArmoryInventory.Containers.ToArray().Select(id => new StorageContainer("armory", 0, id,
                ArmoryInventory.Capacity(id), DataQuality.Fresh, true, SlotPositionKind.Storage,
                id == 3300 ? [new(1, new ItemKey(10, true), 1), new(2, new ItemKey(10, true), 1)] : [])).ToArray();
            var inventory = new InventorySnapshot("bags", "current", DataQuality.Fresh, isComplete: true);
            var browser = new ItemBrowser([new(10, "Ring", "Gear", true)], inventory, [], new(), pages);
            var row = browser.Query(new(Source: InventorySourceFilter.All)).Rows.Single();
            Check(row.Key == new ItemKey(10, true) && row.Count.Quantity == 2 && row.Holdings.ArmoryKnownQuantity == 2
                && row.Holdings.Current.Quantity == 0 && row.Holdings.RetainersKnownQuantity is null);
            Check(browser.Query(new(Source: InventorySourceFilter.Current)).Total == 0);
            Check(browser.Query(new(Source: InventorySourceFilter.Armory, MinQuantity: 2)).Rows.Single().Count.Quality == DataQuality.Fresh);
            var pair = browser.Query(new(Scope: ItemBrowseScope.Catalog, Source: InventorySourceFilter.Armory, OwnedOnly: true)).Rows.Single().CatalogQualities!;
            Check(pair.MatchesHq && !pair.MatchesNq && pair.Nq!.Holdings.ArmoryKnownQuantity == 0);
            Check(ItemHoldings.Read(new(10), inventory, pages.Skip(1)).ArmoryKnownQuantity is null);
            Check(ItemHoldings.Read(new(10, true), inventory, pages.Skip(1)).ArmoryKnownQuantity == 2);
            Check(InventoryCapacity.Calculate(pages, []).SequenceEqual(InventoryCapacity.Calculate([], [])));
        });
        test("Tooltip appends all ten retainer sale rows without merging bags or truncating with location limit", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var sales = Enumerable.Range(1, 10).Select(owner => new StorageContainer("retainer", owner, 12002, 20, DataQuality.Stale, true,
                SlotPositionKind.Storage, [new(0, new ItemKey(10), owner), new(1, new ItemKey(10, true), 2)]));
            var holdings = new ItemTooltipHoldingsIndex(sales.Append(new("retainer", 1, 12999, 175, DataQuality.Stale, false,
                SlotPositionKind.Unknown, [new(0, new ItemKey(10), 40)])));
            var names = Enumerable.Range(1, 10).ToDictionary(owner => ("retainer", owner), owner => "R" + owner);
            var snapshot = new ItemTooltipContentSnapshot(new("test", "test", DataQuality.Unknown), holdings, null, names, text, text.Culture, true, 1, false);
            var result = snapshot.Build(new(10))!;
            Check(result.Split(Environment.NewLine).Length == 12 && result.Contains("　R1 · 40"));
            Check(result.Contains("R1 · 出售中") && result.Contains("R10 · 出售中") && result.Contains("NQ 10 / HQ 2"));
            Check(result == snapshot.Build(new(10, true)) && !result.Contains("省略") && !result.Contains("已记录合计"));
            text.SetLocale("en-US");
            var english = new ItemTooltipContentSnapshot(new("test", "test", DataQuality.Unknown), holdings, null, names, text, text.Culture, true, 1, false).Build(new(10))!;
            Check(english.Contains("R10") && !english.Contains("出售中"));
        });
        test("Tooltip content displays owner totals and both qualities without bag pages or position notices", () =>
        {
            var content = Content();
            var text = content.Build(new(10))!;
            Check(text == content.Build(new(10, true)));
            Check(text.Contains("[位置与数量]"));
            Check(text.Contains("　背包 · 1,200（NQ 1,000 / HQ 200）"));
            Check(text.Contains("　雇员 1 · 10（NQ 7 / HQ 3）"));
            Check(text.Contains("　陆行鸟鞍囊 · 4"));
            Check(text.Contains("　已记录合计 · 1,214（NQ 1,011 / HQ 203）"));
            Check(!text.Contains("陆行鸟鞍囊 · 4（NQ"));
            Check(text.Split(Environment.NewLine).Length == 5);
            Check(!text.Contains("背包 1") && !text.Contains("位置未知") && !text.Contains("历史") && !text.Contains("缓存"));
        });
        test("Tooltip omits the backpack row when a complete inventory confirms zero", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var snapshot = new ItemTooltipContentSnapshot(
                new("test", "test", DataQuality.Fresh, new Dictionary<ItemKey, long>(), true),
                new([
                    new("retainer", 1, 12999, 175, DataQuality.Stale, false, SlotPositionKind.Unknown,
                        [new(0, new ItemKey(10), 7)])
                ]),
                null,
                new Dictionary<(string, int), string>
                {
                    [("current", 0)] = text.T("info.tooltipBackpack"),
                    [("retainer", 1)] = "雇员 1"
                },
                text, text.Culture, true, 13, false);
            var result = snapshot.Build(new(10))!;
            Check(result.Contains("　雇员 1 · 7"));
            Check(!result.Contains("背包") && !result.Contains(" · 0"));
        });
        test("Tooltip distinguishes confirmed empty backpack from missing quantity evidence", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var holdings = new ItemTooltipHoldingsIndex([]);
            var owners = new Dictionary<(string, int), string>();
            string Build(InventorySnapshot inventory) => new ItemTooltipContentSnapshot(inventory, holdings,
                null, owners, text, text.Culture, true, 13, false).Build(new(10))!;

            var confirmed = Build(new("test", "test", DataQuality.Fresh, isComplete: true));
            Check(confirmed == "[位置与数量]" + Environment.NewLine
                + "　" + text.T("info.tooltipBackpackEmpty") && !confirmed.Contains(" · 0"));
            var unavailable = Build(new("test", "test", DataQuality.Unavailable));
            var stale = Build(new("test", "test", DataQuality.Stale, isComplete: true));
            var partial = Build(new("test", "test", DataQuality.Fresh,
                new Dictionary<ItemKey, long> { [new(10)] = 0 }));
            Check(unavailable == "[位置与数量]" + Environment.NewLine
                + "　" + text.T("info.tooltipLocationsUnknown"));
            Check(stale == unavailable && partial == unavailable);

            text.SetLocale("en-US");
            var english = Build(new("test", "test", DataQuality.Fresh, isComplete: true));
            Check(english.Contains("Backpack confirmed empty") && !english.Contains("unknown"));
        });
        test("English tooltip preserves quality labels counts and grouped location limits", () =>
        {
            var text = Content("en-US", 1).Build(new(10))!;
            Check(text.Contains("[Locations and quantities]"));
            Check(text.Contains("　Backpack · 1,200 (NQ 1,000 / HQ 200)"));
            Check(text.Contains("　Recorded total · 1,214 (NQ 1,011 / HQ 203)"));
            Check(!text.Contains("other locations omitted"));
            Check(!text.Contains("雇员 1"));
        });
        test("Tooltip aggregate includes all recorded owned locations beyond the row display limit", () =>
        {
            var text = Content(limit: 1).Build(new(10))!;
            Check(text.Contains("　背包 · 1,200"));
            Check(!text.Contains("雇员 1 ·") && !text.Contains("陆行鸟鞍囊 ·"));
            Check(text.Contains("　已记录合计 · 1,214（NQ 1,011 / HQ 203）"));
        });
        test("Tooltip omits aggregate when there is only one owned source", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var snapshot = new ItemTooltipContentSnapshot(
                new("test", "test", DataQuality.Unknown),
                new([
                    new("retainer", 2, 10002, 35, DataQuality.Stale, false, SlotPositionKind.Display,
                        [new(0, new ItemKey(10), 6)])
                ]),
                null,
                new Dictionary<(string, int), string> { [("retainer", 2)] = "雇员 2" },
                text, text.Culture, true, 13, false);
            var result = snapshot.Build(new(10))!;
            Check(result.Contains("　雇员 2 · 6"));
            Check(!result.Contains("已记录合计"));
        });
        test("Tooltip skips an aggregate that would overflow while keeping individual source rows", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var snapshot = new ItemTooltipContentSnapshot(
                new("test", "test", DataQuality.Unknown),
                new([
                    new("retainer", 1, 10001, 35, DataQuality.Stale, false, SlotPositionKind.Display,
                        [new(0, new ItemKey(10), long.MaxValue)]),
                    new("retainer", 2, 10002, 35, DataQuality.Stale, false, SlotPositionKind.Display,
                        [new(0, new ItemKey(10, true), 1)])
                ]),
                null,
                new Dictionary<(string, int), string>
                {
                    [("retainer", 1)] = "雇员 1",
                    [("retainer", 2)] = "雇员 2"
                },
                text, text.Culture, true, 13, false);
            var result = snapshot.Build(new(10))!;
            Check(result.Contains("雇员 1") && result.Contains("雇员 2"));
            Check(!result.Contains("已记录合计"));
        });
        test("Tooltip aggregate excludes sale-list quantities when multiple owned sources exist", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var holdings = new ItemTooltipHoldingsIndex([
                new("retainer", 1, 10001, 35, DataQuality.Stale, false, SlotPositionKind.Display,
                    [new(0, new ItemKey(10), 5)]),
                new("retainer", 1, 12002, 20, DataQuality.Stale, true, SlotPositionKind.Storage,
                    [new(0, new ItemKey(10), 100)]),
                new("saddlebag", 0, 4000, 35, DataQuality.Stale, false, SlotPositionKind.Display,
                    [new(0, new ItemKey(10), 2)])
            ]);
            var snapshot = new ItemTooltipContentSnapshot(
                new("test", "test", DataQuality.Unknown), holdings, null,
                new Dictionary<(string, int), string>
                {
                    [("retainer", 1)] = "雇员 1",
                    [("saddlebag", 0)] = "鸟包"
                },
                text, text.Culture, true, 13, false);
            var result = snapshot.Build(new(10))!;
            Check(result.Contains("　已记录合计 · 7"));
            Check(result.Contains("100") && result.Contains("出售中"));
        });
        test("Tooltip shows a single quality without synthetic NQ/HQ placeholders", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var holdings = new ItemTooltipHoldingsIndex([
                new("retainer", 2, 10002, 35, DataQuality.Stale, false, SlotPositionKind.Display,
                    [new(0, new ItemKey(10, true), 6)])
            ]);
            var snapshot = new ItemTooltipContentSnapshot(
                new("test", "test", DataQuality.Unknown), holdings, null,
                new Dictionary<(string, int), string> { [("retainer", 2)] = "雇员 2" },
                text, text.Culture, true, 13, false);
            var result = snapshot.Build(new(10))!;
            Check(result.Contains("　雇员 2 · HQ 6"));
            Check(!result.Contains("NQ") && !result.Contains(" / HQ"));
        });
        test("Tooltip can show all fourteen single-character summary locations without an omission row", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var containers = Enumerable.Range(1, 10)
                .Select(owner => new StorageContainer("retainer", owner, 10_000, 35,
                    DataQuality.Stale, false, SlotPositionKind.Unknown,
                    [new(0, new ItemKey(10), owner)]))
                .Append(new StorageContainer("equipped", 0, 1000, 14, DataQuality.Fresh, true,
                    SlotPositionKind.Display, [new(0, new ItemKey(10), 1)]))
                .Append(new StorageContainer("armory", 0, 3500, 50, DataQuality.Fresh, true,
                    SlotPositionKind.Storage, [new(0, new ItemKey(10), 1)]))
                .Append(new StorageContainer("saddlebag", 0, 4000, 35, DataQuality.Stale, false,
                    SlotPositionKind.Display, [new(0, new ItemKey(10), 1)]));
            var holdings = new ItemTooltipHoldingsIndex(containers);
            var owners = Enumerable.Range(1, 10)
                .ToDictionary(owner => ("retainer", owner), owner => "雇员 " + owner);
            owners[("current", 0)] = "背包";
            owners[("equipped", 0)] = "装备中";
            owners[("armory", 0)] = "兵装库";
            owners[("saddlebag", 0)] = "鸟包";
            var snapshot = new ItemTooltipContentSnapshot(
                new("test", "test", DataQuality.Fresh, new Dictionary<ItemKey, long> { [new(10)] = 1 }, true),
                holdings, null,
                owners,
                text, text.Culture, true, 50, false);
            var result = snapshot.Build(new(10))!;
            Check(result.Split(Environment.NewLine).Length == 16);
            Check(result.Contains("　雇员 10 · 10") && result.Contains("　鸟包 · 1")
                && result.Contains("　已记录合计 · 59"));
            Check(!result.Contains("省略") && !result.Contains("omitted"));
        });
        test("Tooltip separates material version from location details and formats it as a game version", () =>
        {
            var text = Content(patch: true).Build(new(10))!;
            Check(text.Contains("　已记录合计 · 1,214（NQ 1,011 / HQ 203）" + Environment.NewLine
                + Environment.NewLine + "素材用途最高版本：7.2"));
        });
        test("Tooltip location and patch switches remain independent and missing facts stay unknown", () =>
        {
            Check(Content(locations: false).Build(new(10)) is null);
            var onlyPatch = Content(locations: false, patch: true).Build(new(10))!;
            Check(onlyPatch == "素材用途最高版本：7.2" && !onlyPatch.Contains("NQ"));
            var unknown = new ItemTooltipContentSnapshot(
                new("test", "test", DataQuality.Unknown), new([]), null, new Dictionary<(string, int), string>(),
                new TextLocalizer(UiText.Resources), System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),
                true, 10, false).Build(new(10))!;
            Check(unknown == "[位置与数量]" + Environment.NewLine + "　" + UiText.Resources["info.tooltipLocationsUnknown"]
                && !unknown.Contains("0"));
        });
    }
}
