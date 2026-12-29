using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

internal static class VendorLocationRowsTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Vendor table renders and locally filters the exact entry job category in both languages", () =>
        {
            var index = new ItemKnowledgeIndex([], [Offer(1) with
            {
                EntryRoutes = new([new([new(VendorConditionKind.ClassJobCategory, 33, "生产职业")])])
            }]);
            var row = Build(index).Rows.Single();
            Check(row.HasCondition && row.Condition.Contains("入口职业类别：生产职业"));
            var english = new TextLocalizer(UiText.LoadAll());
            Check(english.SetLocale("en-US"));
            Check(VendorLocationRows.Build(index, new(10), english, _ => "Item", "生产职业").Rows.Single()
                .Condition.Contains("Entry job category: 生产职业"));
        });
        test("Vendor table preserves exact HQ outputs quantities multi-locations and unknown positions", () =>
        {
            var index = new ItemKnowledgeIndex([], [Offer(1) with { Receives = [new(new(10), 2)],
                Locations = [new(1, 2, 10, 0, 20, "地区一"), new(1, 3, 10, 0, 20, "地区二")] },
                Offer(2) with { Receives = [new(new(10, true), 3)], Conditional = true, Kind = VendorKind.Exchange },
                Offer(3) with { Receives = [new(new(11), 1)], Costs = [new(10, 5, "输入道具")] }]);
            var nq = Build(index).Rows;
            Check(nq.Count == 2 && nq.All(x => x.Quantity == 2 && x.NpcId == 1 && !x.HasCondition));
            Check(nq.Select(x => x.Location!.MapId).SequenceEqual([2u, 3u]));
            var hq = Build(index, hq: true).Rows.Single();
            Check(hq.NpcId == 2 && hq.Location is null && hq.Quantity == 3 && hq.HasCondition);
            Check(hq.Kind == VendorKind.Exchange);
            Check(hq.Condition == "解锁／资格待核实" && nq[0].Condition == "无已知条件");
            var coverage = Build(index, hq: true).Coverage;
            Check(coverage.UnknownLocationRows == 1 && coverage.ConditionalRows == 1
                && coverage.KindRows[VendorKind.Exchange] == 1);
        });
        test("Vendor table presents disposal exchanges as acquired outputs with their consumed item cost", () =>
        {
            var cost = ItemVendorOfferFactory.FromDisposalShopEntry(4, "失物管理人", 8, "回收装备",
                20, 10, 2, "旧装备", [new(1, 2, 10, 0, 20, "地区")])!;
            Check(cost.Kind == VendorKind.Exchange && cost.Receives.Single().Item == new ItemKey(10));
            Check(cost.Costs.Single().ItemId == 20 && cost.Costs.Single().Quantity == 1 && cost.Conditional);
            var index = new ItemKnowledgeIndex([], [cost]);
            var acquired = Build(index).Rows.Single();
            Check(acquired.Npc == "失物管理人" && acquired.Shop == "回收装备" && acquired.Quantity == 2);
            Check(acquired.Cost == "物品20 × 1" && acquired.HasCondition && acquired.Location?.Place == "地区");
            Check(acquired.Kind == VendorKind.Exchange && Build(index).Coverage.ConditionalRows == 1);
            Check(ItemVendorOfferFactory.FromDisposalShopEntry(4, "NPC", 8, "Shop", 20, 0, 2, "Cost", []) is null);
            Check(ItemVendorOfferFactory.FromDisposalShopEntry(4, "NPC", 8, "Shop", 20, 10, 0, "Cost", []) is null);
            var hqCost = ItemVendorOfferFactory.FromDisposalShopEntry(4, "失物管理人", 8, "回收装备",
                20, 10, 2, "旧装备", [])! with
            {
                Receives = [new(new(10, true), 2)]
            };
            Check(Build(new([], [hqCost])).Rows.Count == 0);
            Check(Build(new([], [hqCost]), hq: true).Rows.Single().Quantity == 2);
        });
        test("Vendor costs display and locally filter HQ requirements independently from output quality", () =>
        {
            var index = new ItemKnowledgeIndex([], [Offer(1) with
            {
                Kind = VendorKind.Exchange,
                Costs = [new(20, 5, "") { IsHQ = true }, new(28, 100, "")],
            }]);
            foreach (var locale in new[] { "zh-CN", "en-US" })
            {
                var text = new TextLocalizer(UiText.LoadAll());
                Check(text.SetLocale(locale));
                var row = VendorLocationRows.Build(index, new(10), text, id => "Item" + id, "HQ").Rows.Single();
                if (row.Cost != "Item20 HQ × 5 + Item28 × 100")
                    throw new Exception($"Unexpected {locale} cost: {row.Cost}");
                Check(VendorLocationRows.Build(index, new(10, true), text, id => "Item" + id).Rows.Count == 0);
            }
        });
        test("Vendor table never promotes unresolved currency and retains a missing item name as an ID", () =>
        {
            var index = new ItemKnowledgeIndex([], [Offer(1) with { Costs = [new(99, 5, "不可靠名称", false), new(88, 2, "")] }]);
            var lookedUp = new List<uint>();
            var row = VendorLocationRows.Build(index, new(10), Text(), id =>
{
    lookedUp.Add(id);
    return null;
}).Rows.Single();
            Check(lookedUp.SequenceEqual([88u]) && row.Cost == "兑换货币尚未解析 × 5 + #88 × 2");
            Check(Build(new([], [Offer(1) with { Costs = [] }])).Rows.Single().Cost == Text().T("common.unknown"));
        });
        test("Collectable vendor rows pair each reward quantity with its exact range and both quest requirements", () =>
        {
            var use = Collectable() with
            {
                ShopQuestId = 4,
                ShopQuest = "商店任务",
                RequiredQuestId = 5,
                RequiredQuest = "条目任务"
            };
            var index = new ItemKnowledgeIndex([], [], collectables: [use]);
            var rows = Build(index).Rows;
            Check(rows.Count == 3 && rows.Select(x => x.Quantity).SequenceEqual([2L, 3L, 5L]));
            Check(rows[0].Condition.StartsWith("收藏价值 100–199", StringComparison.Ordinal));
            Check(rows[1].Condition.StartsWith("收藏价值 200–299", StringComparison.Ordinal));
            Check(rows[2].Condition.StartsWith("收藏价值 ≥ 300", StringComparison.Ordinal));
            Check(rows.All(x => x.Condition.Contains("商店解锁：商店任务") && x.Condition.Contains("前置任务：条目任务")
                && x.Cost == "交付 物品20 × 1（收藏品）" && x.Location is null && x.HasCondition));
            Check(Build(index, hq: true).Rows.Count == 0);
            var missingTier = Build(new([], [], collectables: [use with { HighCollectability = 0,
                Reward = new(CollectableRewardKind.Item, 10, 2, 3, 0) }])).Rows;
            Check(missingTier.Count == 2 && missingTier[1].Condition.StartsWith("收藏价值 ≥ 200", StringComparison.Ordinal));
        });
        test("Vendor filtering searches NPC shop location costs and conditions without mixing acquisition with currency uses", () =>
        {
            var offer = Offer(1) with
            {
                Npc = "商人Alpha",
                Shop = "商店Beta",
                Conditional = true,
                Locations = [new(1, 1, 0, 0, 0, "地区Gamma")]
            };
            var index = new ItemKnowledgeIndex([], [offer]);
            foreach (var query in new[] { "ALPHA", "beta", "gamma", "物品1", "资格", "  Alpha  " })
                Check(Build(index, query).Rows.Count == 1);
            Check(Build(index, "不存在").Rows.Count == 0);
        });
        test("Gil shop references preserve all quest and achievement names without asserting eligibility", () =>
        {
            var offer = Offer(1) with
            {
                Conditions =
            [
                new(VendorConditionKind.ShopQuest, 1, "商店任务"),
                new(VendorConditionKind.ItemQuest, 2, "条目任务甲"),
                new(VendorConditionKind.ItemQuest, 3, "条目任务乙"),
                new(VendorConditionKind.Achievement, 4, "成就Alpha")
            ]
            };
            var index = new ItemKnowledgeIndex([], [offer]);
            var row = Build(index).Rows.Single();
            Check(row.HasCondition && row.Condition == "商店关联任务：商店任务\n条目关联任务：条目任务甲\n"
                + "条目关联任务：条目任务乙\n条目关联成就：成就Alpha");
            foreach (var query in new[] { "商店任务", "条目任务甲", "条目任务乙", "ALPHA" })
                Check(Build(index, query).Rows.Count == 1);
            Check(Build(index, hq: true).Rows.Count == 0 && Build(index).Coverage.ConditionalRows == 1);
            Check(Build(new([], [offer with { Receives = [new(new(10, true), 1)] }]), "成就Alpha", hq: true)
                .Rows.Single().HasCondition);
        });
        test("Vendor references retain unknown names as IDs and use the requested display language", () =>
        {
            var index = new ItemKnowledgeIndex([], [Offer(1) with { Conditions =
                [new(VendorConditionKind.ShopQuest, 20, ""), new(VendorConditionKind.Achievement, 30, "  ")] }]);
            Check(Build(index).Rows.Single().Condition
                == "商店关联任务：#20\n条目关联成就：#30");
            var text = new TextLocalizer(UiText.LoadAll());
            Check(text.SetLocale("en-US"));
            var row = VendorLocationRows.Build(index, new(10), text, _ => null).Rows.Single();
            Check(row.Condition == "Shop quest reference: #20\nEntry achievement reference: #30");
            Check(VendorLocationRows.Build(index, new(10), text, _ => null, "ACHIEVEMENT").Rows.Count == 1);
            Check(Build(index, "#30").Rows.Count == 1);
        });
        test("Special shop rows retain all condition levels and distinguish duty unlock from completion", () =>
        {
            var references = new VendorConditionReference[]
            {
                new(VendorConditionKind.ShopQuest, 20, "关联任务"),
                new(VendorConditionKind.ItemQuest, 20, "关联任务"),
                new(VendorConditionKind.Achievement, 20, "关联成就"),
                new(VendorConditionKind.DutyUnlock, 20, "关联副本"),
                new(VendorConditionKind.State, 21, ""),
                new(VendorConditionKind.Festival, 22, "庆典 #3")
            };
            var offer = Offer(1) with
            {
                Kind = VendorKind.Exchange,
                Conditional = true,
                Receives = [new(new(10), 2), new(new(10, true), 1)],
                Conditions = references
            };
            var complete = offer with
            {
                ShopId = 2,
                Conditions = references.Select(x =>
                x.Kind == VendorConditionKind.DutyUnlock ? x with
                {
                    Kind = VendorConditionKind.DutyCompletion
                } : x).ToArray()
            };
            var index = new ItemKnowledgeIndex([], [offer, complete]);
            var rows = Build(index).Rows;
            Check(rows.Count == 2 && rows.All(x => x.HasCondition && x.Kind == VendorKind.Exchange
                && x.Quantity == 2 && x.Condition.StartsWith("商店关联任务：关联任务\n条目关联任务：关联任务\n条目关联成就：关联成就\n")));
            Check(Build(index, "副本解锁条件").Rows.Single().Condition.Contains("副本解锁条件：关联副本"));
            Check(Build(index, "副本完成条件").Rows.Single().Condition.Contains("副本完成条件：关联副本"));
            var stateRows = Build(index, "游戏状态条件").Rows;
            Check(stateRows.Count == 2 && stateRows.All(x => x.Condition.Contains("游戏状态条件：#21")));
            var festivalRows = Build(index, "节庆条件").Rows;
            Check(festivalRows.Count == 2 && festivalRows.All(x => x.Condition.Contains("节庆条件：庆典 #3")));
            var hqRows = Build(index, "关联副本", hq: true).Rows;
            Check(hqRows.Count == 2 && hqRows.All(x => x.Quantity == 1));
            Check(Build(index).Coverage.ConditionalRows == 2);
        });
        test("Special shop missing duty names stay searchable by ID and English condition labels", () =>
        {
            var index = new ItemKnowledgeIndex([], [Offer(1) with { Kind = VendorKind.Exchange, Conditional = true,
                Conditions = [new(VendorConditionKind.DutyUnlock, 50, "")] },
                Offer(2) with { Kind = VendorKind.Exchange, Conditional = true,
                    Conditions = [new(VendorConditionKind.DutyCompletion, 60, "")] },
                Offer(3) with { Kind = VendorKind.Exchange, Conditional = true }]);
            var text = new TextLocalizer(UiText.LoadAll());
            Check(text.SetLocale("en-US"));
            var unlock = VendorLocationRows.Build(index, new(10), text, _ => null, "UNLOCK CONDITION").Rows.Single();
            var complete = VendorLocationRows.Build(index, new(10), text, _ => null, "COMPLETION CONDITION").Rows.Single();
            Check(unlock.Condition == "Duty unlock condition: #50");
            Check(complete.Condition == "Duty completion condition: #60");
            Check(Build(index, "#60").Rows.Count == 1);
            var unknown = Build(index).Rows.Single(x => x.NpcId == 3);
            Check(unknown.HasCondition && unknown.Condition == Text().T("info.vendorConditionRequired"));
        });
        test("Company condition rows preserve faction-specific names and render Free Company rank numbers", () =>
        {
            var index = new ItemKnowledgeIndex([], [
                Offer(1) with { Kind = VendorKind.CompanySeals, Conditions = [
                    new(VendorConditionKind.GrandCompany, 1, "黑涡团"),
                    new(VendorConditionKind.GrandCompanyRank, 1, "二等漩兵")] },
                Offer(2) with { Kind = VendorKind.CompanySeals, Conditions = [
                    new(VendorConditionKind.GrandCompany, 2, "双蛇党"),
                    new(VendorConditionKind.GrandCompanyRank, 1, "二等牙兵")] },
                Offer(3) with { Kind = VendorKind.CompanyCredits, Conditions = [
                    new(VendorConditionKind.FreeCompanyRank, 8, "")] }]);
            Check(Build(index).Rows.Count == 3 && Build(index).Rows.All(x => x.HasCondition));
            var maelstrom = Build(index, "二等漩兵").Rows.Single();
            Check(maelstrom.NpcId == 1 && maelstrom.Condition == "大国防联军：黑涡团\n军衔条件：二等漩兵");
            Check(Build(index, "双蛇党").Rows.Single().NpcId == 2);
            Check(Build(index, "部队等级要求：8").Rows.Single().Condition == "部队等级要求：8");
            var text = new TextLocalizer(UiText.LoadAll());
            Check(text.SetLocale("en-US"));
            Check(VendorLocationRows.Build(index, new(10), text, _ => null, "GRAND COMPANY RANK").Rows.Count == 2);
            Check(VendorLocationRows.Build(index, new(10), text, _ => null, "FREE COMPANY").Rows.Single()
                .Condition == "Free Company rank required: 8");
        });
        test("Vendor table separates alternative entry quests and keeps direct routes explicitly unverified", () =>
        {
            var routes = new VendorEntryRoutes([
                new([new(VendorConditionKind.EntryQuest, 10, "入口甲")]),
                new([new(VendorConditionKind.EntryQuest, 20, "")]), new([])]);
            var index = new ItemKnowledgeIndex([], [Offer(1) with { EntryRoutes = routes }]);
            var row = Build(index).Rows.Single();
            Check(row.HasCondition && row.Condition.Contains("入口 1：入口关联任务：入口甲"));
            Check(row.Condition.Contains("入口 2：入口关联任务：#20") && row.Condition.Contains("入口 3：入口条件未知"));
            Check(!row.Condition.Contains("解锁／资格待核实") && Build(index, "入口甲").Rows.Count == 1);
            Check(Build(index, "#20").Rows.Count == 1 && Build(index, "无匹配").Rows.Count == 0);
            var text = new TextLocalizer(UiText.LoadAll());
            Check(text.SetLocale("en-US"));
            var english = VendorLocationRows.Build(index, new(10), text, _ => "", "Entry 2").Rows.Single();
            Check(english.Condition.Contains("Entry 2: Entry quest reference: #20"));
        });
        test("Collectable vendor entry quests stay attached to the matching NPC and survive coverage gaps", () =>
        {
            var use = Collectable() with
            {
                Vendors = [
                new(7, "交付员甲", []) { EntryRoutes = new([new([new(VendorConditionKind.EntryQuest, 10, "入口甲")])]) },
                new(8, "交付员乙", []) { EntryRoutes = new([], true) }]
            };
            var index = new ItemKnowledgeIndex([], [], collectables: [use]);
            var rows = Build(index, "入口甲").Rows;
            Check(rows.Count == 3 && rows.All(x => x.NpcId == 7 && x.Condition.Contains("入口关联任务：入口甲")));
            var partial = Build(index, "入口记录不完整").Rows;
            Check(partial.Count == 3 && partial.All(x => x.NpcId == 8 && x.HasCondition));
            var ordinary = new ItemKnowledgeIndex([], [Offer(1) with { EntryRoutes = new([], true) }]);
            Check(Build(ordinary).Rows.Single().Condition.Contains("入口记录不完整"));
        });
        test("Vendor failures preserve independently known collectable sources including unknown NPCs and absent trailing tiers", () =>
        {
            var use = Collectable() with
            {
                Vendors = [],
                HighCollectability = 0,
                Reward = new(CollectableRewardKind.Item, 10, 2, 3, 0)
            };
            var index = new ItemKnowledgeIndex([], [Offer(1)], vendorDataAvailable: false, collectables: [use], collectableDataAvailable: false);
            var rows = Build(index).Rows;
            Check(rows.Count == 3 && rows[0].NpcId == 1 && rows[0].Cost == "物品1 × 5");
            var collectableRows = rows.Where(x => x.NpcId == 0).ToArray();
            Check(collectableRows.Length == 2 && collectableRows.All(x => x.Npc == Text().T("common.unknown") && x.Location is null));
            Check(collectableRows[1].Condition == "收藏价值 ≥ 200");
        });
        test("Vendor table bounds retained rows explicitly and a narrower filter can still reach later offers", () =>
        {
            var index = new ItemKnowledgeIndex([], Enumerable.Range(1, VendorLocationRows.MaximumRows + 2).Select(i => Offer((uint)i)));
            var result = Build(index);
            Check(result.HasMore && result.Rows.Count == VendorLocationRows.MaximumRows);
            var lastName = "商人" + (VendorLocationRows.MaximumRows + 2);
            var filtered = Build(index, lastName);
            Check(!filtered.HasMore && filtered.Rows.Single().Npc == lastName);
            Check(!Build(new([], Enumerable.Range(1, VendorLocationRows.MaximumRows).Select(i => Offer((uint)i)))).HasMore);
        });
    }

    private static ItemVendorOffer Offer(uint id) => new(id, "商人" + id, id, "商店", VendorKind.Gil,
        [new(new(10), 1)], [new(1, 5, "金币")], [], false);
    private static ItemCollectableUse Collectable() => new(20, 1, "收藏品兑换", "", 50, 60, 100, 200, 300,
        0, "", 0, "", new(CollectableRewardKind.Item, 10, 2, 3, 5), [new(7, "交付员", [])]);
    private static VendorLocationResult Build(ItemKnowledgeIndex index, string filter = "", bool hq = false)
        => VendorLocationRows.Build(index, new(10, hq), Text(), id => "物品" + id, filter);
    private static TextLocalizer Text() => new(UiText.Resources);
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Vendor table data assertion failed.");
    }
}
