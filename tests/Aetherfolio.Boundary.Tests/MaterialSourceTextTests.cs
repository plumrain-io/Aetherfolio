using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

internal static class MaterialSourceTextTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Community gathering references remain distinct from game nodes in Chinese and English exports", () =>
        {
            var source = Source(GatheringSchedule.NoTimeRestriction) with
            {
                Location = new(1, 1, 0, 0, 0, "地图"),
                LocationKind = GatheringLocationKind.CommunityNodeReference
            };
            var knowledge = new ItemKnowledgeIndex([], [], gathering: [source]);
            var text = new TextLocalizer(UiText.LoadAll());
            Require(string.Join('\n', MaterialSourceText.Export(new(10), knowledge, false, text, _ => "")).Contains("参考位置"));
            text.SetLocale("en-US");
            Require(string.Join('\n', MaterialSourceText.Export(new(10), knowledge, false, text, _ => "")).Contains("Reference position"));
            Require(text.T(GatheringLocationText.Key(GatheringLocationKind.Node)) == "Node position");
        });
        test("Gathering detail text distinguishes unknown unrestricted all-day and next-day windows", () =>
        {
            var text = Text();
            Require(GatheringScheduleText.Format(GatheringSchedule.Unknown, text) == "ET 时段未知");
            Require(GatheringScheduleText.Format(GatheringSchedule.NoTimeRestriction, text) == "时段限制：无");
            var timed = GatheringSchedule.Create(GatheringScheduleKind.Timed, [new(1320, 180), new(600, 120)]);
            Require(GatheringScheduleText.Format(timed, text) == "ET 10:00–12:00 / 22:00–01:00（次日）");
            Require(GatheringScheduleText.Format(GatheringSchedule.Create(GatheringScheduleKind.Ephemeral, [new(1200, 240)]), text)
                == "ET 20:00–24:00");
            Require(GatheringScheduleText.Format(GatheringSchedule.Create(GatheringScheduleKind.Ephemeral, [new(0, 1440)]), text)
                == "ET 全天");
        });
        test("Gathering list shows ET windows and preserves minutes midnight and next-day boundaries", () =>
        {
            var timed = GatheringSchedule.Create(GatheringScheduleKind.Timed,
                [new(0, 120), new(630, 90), new(1320, 180)]);
            var result = GatheringScheduleText.Summary([Source(timed)], Text());
            Require(result.Restricted && result.Text == "00–02 / 10:30–12 / 22–01（次日）");
            var filterText = GatheringScheduleText.SummarySearchText([Source(timed)], Text(), "Timed:0000/120");
            Require(filterText.Contains(result.Text, StringComparison.Ordinal)
                && filterText.Contains("Timed:0000/120", StringComparison.Ordinal));
            Require(LocalTableQuery.MatchesFilter(filterText, "00-02"),
                "ASCII hyphen ET query should match the displayed en-dash range.");
            Require(LocalTableQuery.MatchesFilter(filterText, "00 – 02"),
                "Spaced en-dash ET query should match the displayed range.");
            var tenToTwelve = GatheringSchedule.Create(GatheringScheduleKind.Timed, [new(600, 120)]);
            var tenToTwelveText = GatheringScheduleText.SummarySearchText([Source(tenToTwelve)], Text(), "");
            Require(LocalTableQuery.MatchesFilter(tenToTwelveText, "10-12"),
                "10-12 should match a whole-hour ET range.");
            var english = new TextLocalizer(UiText.LoadAll());
            Require(english.SetLocale("en-US"));
            var englishSearchText = GatheringScheduleText.SummarySearchText([Source(timed)], english, "Timed:0000/120");
            Require(englishSearchText.StartsWith("00–02 / 10:30–12 / 22–01 (next day)", StringComparison.Ordinal),
                "Unexpected English ET filter text: " + englishSearchText);
            var midnight = GatheringSchedule.Create(GatheringScheduleKind.Ephemeral, [new(1200, 240)]);
            Require(GatheringScheduleText.Summary([Source(midnight)], Text()).Text == "20–24");
            var allDay = GatheringSchedule.Create(GatheringScheduleKind.Ephemeral, [new(0, 1440)]);
            Require(GatheringScheduleText.Summary([Source(allDay)], Text()) == ("全天", true));
        });
        test("Gathering list distinguishes missing times from unrestricted sources", () =>
        {
            Require(GatheringScheduleText.Summary([], Text()) == ("未知", false));
            Require(GatheringScheduleText.Summary([Source(GatheringSchedule.Unknown)], Text()) == ("未知", false));
            Require(GatheringScheduleText.Summary([Source(GatheringSchedule.NoTimeRestriction)], Text()) == ("不限时", false));
            var english = new TextLocalizer(UiText.LoadAll());
            english.SetLocale("en-US");
            Require(GatheringScheduleText.Summary([], english).Text == "Unknown");
            Require(GatheringScheduleText.Summary([Source(GatheringSchedule.NoTimeRestriction)], english).Text == "Unrestricted");
        });
        test("Gathering list prioritizes timed sources without merging schedules from different places", () =>
        {
            var timed = GatheringSchedule.Create(GatheringScheduleKind.Timed, [new(0, 120)]);
            var same = GatheringSchedule.Create(GatheringScheduleKind.Timed, [new(0, 120)]);
            var other = GatheringSchedule.Create(GatheringScheduleKind.Timed, [new(720, 120)]);
            var sources = new[] { Source(GatheringSchedule.NoTimeRestriction), Source(timed), Source(same), Source(other) };
            Require(GatheringScheduleText.Summary(sources, Text()) == ("00–02 · +2", true));
            var english = new TextLocalizer(UiText.LoadAll());
            english.SetLocale("en-US");
            var crossing = GatheringSchedule.Create(GatheringScheduleKind.Timed, [new(1320, 180)]);
            Require(GatheringScheduleText.Summary([Source(crossing)], english) == ("22–01 (next day)", true));
            Require(GatheringScheduleText.Format(crossing, english).Contains("22:00–01:00 (next day)"));
        });
        test("Gathering export preserves locations with unknown times and formats only four source rows", () =>
        {
            var timed = GatheringSchedule.Create(GatheringScheduleKind.Timed, [new(0, 120), new(720, 120)]);
            var sources = Enumerable.Range(1, 6).Select(i => new ItemGatheringSource(10, (uint)i, (uint)i, 1,
                "节点" + i, "采矿", 100, null, null, 0, false, false, new(1, 1, 0, 0, 0, "测试地区"),
                GatheringLocationKind.AreaReference, i == 1 ? GatheringSchedule.Unknown : timed));
            var knowledge = new ItemKnowledgeIndex([], [], gathering: sources);
            var lines = MaterialSourceText.Export(new(10), knowledge, false, Text(), _ => throw new Exception("Unexpected item lookup."));
            Require(lines.Single(x => x.Contains("节点1")).Contains("测试地区 · 区域位置 · ET 时段未知"));
            Require(lines.Single(x => x.Contains("节点2")).Contains("00:00–02:00 / 12:00–14:00"));
            Require(lines.Count(x => x.Contains("节点等级")) == MaterialSourceText.EntriesPerKind);
            Require(lines.Any(x => x.Contains("另有 2 条未展开")) && knowledge.Gathering(10).Count == 6);
            Require(lines.All(x => !x.Contains("[info.") && !x.Contains("[plan.")));
        });
        test("Gathering export preserves timing when coordinates or the map floor are unknown", () =>
        {
            var source = new ItemGatheringSource(10, 1, 2, 3, "地区", "采矿", 100, null, null, 0, false, false,
                null, GatheringLocationKind.Unknown, GatheringSchedule.Create(GatheringScheduleKind.Timed, [new(0, 120)]));
            var text = Join(new([], [], gathering: [source]), false);
            Require(text.Contains("位置未知") && text.Contains("00:00–02:00") && !text.Contains("区域位置"));
        });
        test("Material export separates quality and preserves vendor conditions, yield and unknown costs", () =>
        {
            var knowledge = new ItemKnowledgeIndex(
                [new(1, 10, 3, "刻木匠", 40, [], true), new(2, 10, 2, "炼金术士", 20, [], false)],
                [new(1, "兑换商", 1, "条件兑换", VendorKind.Exchange, [new(new(10, true), 2)],
                    [new(20, 5, "代币"), new(null, 1, "", false)], [new(1, 1, 0, 0, 0, "测试地区")], true),
                 new(2, "商人", 2, "普通商店", VendorKind.Gil, [new(new(10), 1)], [], [], false)]);
            var lines = MaterialSourceText.Export(new(10, true), knowledge, false, Text(), id => "物品" + id);
            var hq = lines.Single(x => x.Contains("兑换商"));
            Require(hq.Contains("物品10 HQ × 2") && hq.Contains("物品20 × 5")
                && hq.Contains("兑换货币尚未解析") && hq.Contains("测试地区") && hq.Contains("条件"));
            Require(lines.Any(x => x.Contains("每次产出 3") && x.Contains("可制作HQ：是")));
            Require(lines.Any(x => x.Contains("仅 NQ 可制作的配方（1）")));
            Require(lines.Any(x => x.Contains("其他品质商店记录（1）")));
            Require(lines.Single(x => x.Contains("普通商店")).Contains("物品10 NQ × 1"));
            Require(lines.All(x => !x.Contains("[plan.") && !x.Contains("[info.")));
        });
        test("Material export retains HQ hand-in requirements without changing the acquired item quality", () =>
        {
            var offer = new ItemVendorOffer(1, "兑换商", 1, "秘籍兑换", VendorKind.Exchange,
                [new(new(10), 1)], [new(20, 1, "") { IsHQ = true }], [], true);
            var index = new ItemKnowledgeIndex([], [offer]);
            foreach (var locale in new[] { "zh-CN", "en-US" })
            {
                var text = new TextLocalizer(UiText.LoadAll());
                Require(text.SetLocale(locale));
                var lines = MaterialSourceText.Export(new(10), index, false, text, id => "Item" + id);
                var line = lines.Single(x => x.Contains("兑换商"));
                if (!line.Contains("Item20 HQ × 1") || !line.Contains("Item10 NQ × 1"))
                    throw new Exception($"Unexpected {locale} cost export: {line}");
            }
        });
        test("Material export formats only the bounded number of offers in each group", () =>
        {
            var offers = Enumerable.Range(1, 20).Select(i => new ItemVendorOffer((uint)i, "商人" + i, (uint)i,
                "商店", VendorKind.Gil, [new(new(10), 1)], [new(20, i, "代币")], [], false));
            var knowledge = new ItemKnowledgeIndex([], offers);
            var calls = 0;
            var lines = MaterialSourceText.Export(new(10), knowledge, false, Text(), id =>
{
    calls++;
    return "物品" + id;
});
            Require(calls == MaterialSourceText.EntriesPerKind * 2);
            Require(lines.Count(x => x.Contains("商人")) == MaterialSourceText.EntriesPerKind);
            Require(lines.Any(x => x.Contains("另有 16 条未展开")));
        });
        test("Material export includes bounded targeted venture options and source disclaimers", () =>
        {
            var ventures = Enumerable.Range(1, 6).Select(i => new ItemVentureSource((uint)i, 10,
                "矿工", 50, 2, 60, 0, 300, new[] { 5, 7, 10 }));
            var knowledge = new ItemKnowledgeIndex([], [], ventures: ventures);
            var text = Join(knowledge, false);
            Require(text.Contains("雇员目标探险（6）") && text.Contains("矿工 · 等级 50 · 探险币 2")
                && text.Contains("数量档位 5 / 7 / 10") && text.Contains("另有 2 条未展开"));
            Require(!text.Contains("[plan.") && !text.Contains("[info."));
        });
        test("Material export includes bounded collectable reward sources and preserves quality and missing tiers", () =>
        {
            var uses = Enumerable.Range(1, 6).Select(i => new ItemCollectableUse((uint)(20 + i), (uint)i,
                "兑换点" + i, "", 80, 80, 6300, 7500, 0, 1, "前置任务", 0, "",
                new(CollectableRewardKind.Item, 10, 1, 2, 0)));
            var knowledge = new ItemKnowledgeIndex([], [], collectables: uses);
            var calls = 0;
            var lines = MaterialSourceText.Export(new(10), knowledge, false, Text(), id =>
{
    calls++;
    return "物品" + id;
});
            var exported = string.Join('\n', lines);
            Require(calls == MaterialSourceText.EntriesPerKind && lines.Count(x => x.Contains("兑换点")) == 4);
            Require(exported.Contains("收藏品兑换（6）") && exported.Contains("交付 物品21 × 1")
                && exported.Contains("收藏价值 ≥ 6,300 → 奖励 1") && exported.Contains("收藏价值 ≥ 7,500 → 奖励 2")
                && exported.Contains("前置任务与资格待核验") && exported.Contains("另有 2 条未展开"));
            Require(!exported.Contains("收藏价值 ≥ 0") && !exported.Contains("[plan."));
            Require(MaterialSourceResolver.Resolve(new(10), knowledge).HasEvidence);
            Require(MaterialSourceResolver.Resolve(new(10, true), knowledge).CollectableSources.Count == 0);
            Require(MaterialSourceText.Export(new(10, true), knowledge, false, Text(), id => id.ToString()).All(x => !x.Contains("兑换点")));
            var partial = new ItemKnowledgeIndex([], [], collectables: uses, collectableDataAvailable: false);
            var partialText = Join(partial, false);
            Require(partialText.Contains("收藏品兑换（?）") && partialText.Contains("部分收藏品交付或奖励尚未解析") && partialText.Contains("兑换点1"));
        });
        test("Material export distinguishes loading, failure, unavailable coverage and empty evidence", () =>
        {
            var loading = Join(null, false);
            var failure = Join(null, true);
            Require(loading.Contains("来源索引加载中") && !loading.Contains("无记录"));
            Require(failure.Contains("来源索引不可用") && !failure.Contains("无记录"));
            var partial = Join(new([], [], vendorDataAvailable: false, gatheringDataAvailable: false, fishingDataAvailable: false,
                ventureDataAvailable: false), false);
            Require(partial.Contains("商店（?）") && partial.Contains("采集（?）") && partial.Contains("钓场（?）"));
            Require(!partial.Contains("商店（0）") && !partial.Contains(Text().T("info.noGathering")));
            var empty = Join(new([], []), false);
            Require(empty.Contains("商店（0）") && empty.Contains(Text().T("info.noVendor")));
            Require(empty.Contains(Text().T("info.noGathering")));
        });
    }

    private static TextLocalizer Text() => new(UiText.Resources);
    private static ItemGatheringSource Source(GatheringSchedule schedule)
        => new(10, 1, 2, 3, "节点", "采矿", 100, null, null, 0, false, false,
            null, GatheringLocationKind.Unknown, schedule);
    private static string Join(ItemKnowledgeIndex? knowledge, bool failed)
        => string.Join('\n', MaterialSourceText.Export(new(10), knowledge, failed, Text(), id => id.ToString()));
    private static void Require(bool condition, string? message = null)
    {
        if (!condition)
            throw new Exception(message ?? "Material source export assertion failed.");
    }
}
