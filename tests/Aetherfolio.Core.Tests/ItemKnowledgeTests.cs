using Aetherfolio.Core;

static class ItemKnowledgeTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item knowledge assertion failed.");
    }
    private static void QueryError(Action body)
    {
        try
        {
            body();
        }
        catch (ItemQueryException)
        {
            return;
        }
        throw new Exception("Invalid query was accepted.");
    }
    private static ItemBrowser Browser()
    {
        var rows = new CatalogItem[]
        {
            new(10, "白魔杖", "双手幻杖", true, Facts: new(50, 130, 2, 2, true, false, true, true, "CNJ,WHM", "CRP"), NativeCategory: new(9, "双手幻杖", 1, 9, 19, "幻杖")),
            new(20, "原木", "木材", false, Facts: new(1, 1, 1, 0, true, false, false, false), NativeCategory: new(50, "木材", 6, 4, 50, "木材")),
            new(30, "料理", "食品", false, Facts: new(1, 50, 1, 0, false, true, false, false, "", "CUL"), NativeCategory: new(46, "食品", 5, 1, 46, "食品")),
            new(40, "药", "药品", false, Facts: new(1, 50, 1, 0, true, false, false, false, "", "ALC"), NativeCategory: new(44, "药品", 5, 0, 45, "药品")),
            new(50, "未知", "", false)
        };
        return new(rows, new("test", "test", DataQuality.Unknown), [], new());
    }
    public static void Register(Action<string, Action> test)
    {
        test("Vendor NPC map references retain sourced coordinates and validate their world projection", () =>
        {
            var references = VendorNpcLocationReferences.All;
            Check(references.Select(x => x.NpcId).Distinct().Count() == references.Count);
            Check(references.Count == 4);
            Check(references.Any(x => x.NpcId == 1006004 && x.MapId == 3 && x.MapX == 10.0f && x.MapY == 8.4f));
            Check(references.Any(x => x.NpcId == 1006005 && x.MapId == 11 && x.MapX == 11.3f && x.MapY == 14.3f));
            Check(references.Any(x => x.NpcId == 1006006 && x.MapId == 14 && x.MapX == 12.6f && x.MapY == 13.1f));
            Check(references.Any(x => x.NpcId == 1054328 && x.MapId == 11 && x.MapX == 11.4f && x.MapY == 14.3f));

            Check(VendorNpcLocationReferences.TryToWorldCoordinates(10, 8.4f, 100, -25, 40,
                out var worldX, out var worldZ));
            Check(Math.Abs(MapCoordinate(worldX, 100, -25) - 10) < 0.0001f);
            Check(Math.Abs(MapCoordinate(worldZ, 100, 40) - 8.4f) < 0.0001f);
            Check(!VendorNpcLocationReferences.TryToWorldCoordinates(float.NaN, 8.4f, 100, 0, 0, out _, out _));
            Check(!VendorNpcLocationReferences.TryToWorldCoordinates(10, 8.4f, 0, 0, 0, out _, out _));
            Check(new GameMapLocation(128, 11, 5, 0, 155, "Limsa", IsReference: true).IsReference);
            Check(!new GameMapLocation(128, 11, 5, 0, 155, "Limsa").IsReference);

            static float MapCoordinate(float world, float sizeFactor, short offset)
            {
                var trueScale = sizeFactor / 100f;
                var computedPosition = (world + offset) * trueScale;
                return 41f / trueScale * ((computedPosition + 1024f) / 2048f) + 1f;
            }
        });
        test("Venture sources freeze quantity tiers and retain alternatives without implying qualification", () =>
        {
            var tiers = new List<int> { 5, 7, 10, 12, 15 };
            var first = new ItemVentureSource(1, 10, "战斗职业", 1, 1, 60, 1, 0, tiers);
            var second = first with
            {
                TaskId = 2,
                Jobs = "采矿工",
                RequiredItemLevel = 0,
                RequiredGathering = 10
            };
            var inputs = new List<ItemVentureSource> { first, second };
            var index = new ItemKnowledgeIndex([], [], ventures: inputs);
            tiers[0] = 999;
            inputs.Clear();
            Check(index.VentureDataAvailable && index.VentureSourceCount == 2 && index.Ventures(10).Count == 2);
            Check(index.Ventures(10)[0].QuantityTiers[0] == 5 && index.Ventures(999).Count == 0);
            Check(index.Ventures(10)[1].RequiredGathering == 10);
        });
        test("Invalid venture tiers fail closed and unavailable source does not erase other knowledge", () =>
        {
            var source = new ItemVentureSource(1, 10, "采矿工", 10, 1, 60, 0, 10, new[] { 5, 10 });
            foreach (var invalid in new[] { source with { TaskId = 0 }, source with { Level = 0 },
                source with { QuantityTiers = new[] { 10, 5 } }, source with { QuantityTiers = new[] { 0 } },
                source with { QuantityTiers = Array.Empty<int>() }, source with { MaxMinutes = 0 } })
            {
                try
                {
                    _ = new ItemKnowledgeIndex([], [], ventures: [invalid]);
                    throw new Exception("Accepted invalid venture");
                }
                catch (InvalidDataException) { }
            }
            var index = new ItemKnowledgeIndex([], [], fishing: [new(10, 1, "钓场", 1, "地区", 10)],
                ventures: [source], ventureDataAvailable: false);
            Check(!index.VentureDataAvailable && index.Ventures(10).Count == 1 && index.Fishing(10).Count == 1);
        });
        test("Native category tree combines groups and subtypes while market category stays a detail fact", () =>
        {
            var index = Browser();
            var food = index.Query(new(Scope: ItemBrowseScope.Catalog, CategoryGroup: 5, Category: "食品"));
            Check(food.Total == 1 && food.Rows[0].Item.Id == 30);
            Check(food.Rows[0].Item.NativeCategory?.SearchName == "食品");
            Check(index.Query(new(Scope: ItemBrowseScope.Catalog, CategoryGroup: 6)).Rows.Single().Item.Id == 20);
            Check(index.Query(new(Scope: ItemBrowseScope.Catalog, CategoryGroup: 6, Category: "食品")).Total == 0);
            Check(index.NativeCategories.Select(x => x.Id).SequenceEqual(new uint[] { 9, 44, 46, 50 }));
        });
        test("Item Search expressions combine ranges jobs booleans and exact identity", () =>
        {
            var index = Browser();
            var result = index.Query(new("[level:50-60] [ilvl:100-150] [job:whm] [craft:CRP] [dyes:2] [tradable] [hq] [desynth]", ItemBrowseScope.Catalog));
            Check(result.Total == 1 && result.Rows[0].Item.Id == 10 && result.MatchingItems.Count == 2);
            Check(index.Query(new("[craftable:false]", ItemBrowseScope.Catalog)).Rows.Single().Item.Id == 20);
            Check(index.Query(new("30 [unique]", ItemBrowseScope.Catalog)).Rows.Single().Item.Id == 30);
            Check(index.Query(new("原木 [dyeable:false]", ItemBrowseScope.Catalog)).Rows.Single().Item.Id == 20);
        });
        test("Static item options reject unknown facts and honor negative choices", () =>
        {
            var index = Browser();
            Check(index.Query(new(Scope: ItemBrowseScope.Catalog, Options: new(Tradable: false))).Rows.Single().Item.Id == 30);
            Check(index.Query(new(Scope: ItemBrowseScope.Catalog, Options: new(MinLevel: 50, MaxLevel: 60, Equippable: true))).Total == 1);
            Check(index.Query(new(Scope: ItemBrowseScope.Catalog, Options: new(Craftable: false))).Total == 1);
        });
        test("Malformed expression unsupported operators and invalid ranges never silently match", () =>
        {
            foreach (var text in new[] { "[level:99-1]", "[level:-1]", "[level:2147483648]", "[unsupported]", "[craft:]", "[job]", "[tradable:maybe]", "[hq", "x]" })
                QueryError(() => Browser().Query(new(text, ItemBrowseScope.Catalog)));
            QueryError(() => Browser().Query(new(Scope: ItemBrowseScope.Catalog, Options: new(MinLevel: -1))));
            QueryError(() => Browser().Query(new(new string('x', 513), ItemBrowseScope.Catalog)));
        });
        test("Standard .NET regex supports grouping lookarounds and backreferences and is timeout bounded", () =>
        {
            var index = new ItemBrowser(
                [new(10, "白魔杖", "双手幻杖", true), new(20, "原木", "木材", false), new(30, "料理", "食品", false), new(40, "哈哈", "其他", false)],
                new("test", "test", DataQuality.Unavailable), [], new());
            Check(index.Query(new("^白.*杖$", ItemBrowseScope.Catalog, UseRegex: true)).Total == 1);
            Check(index.Query(new("^(原木|料理)$", ItemBrowseScope.Catalog, UseRegex: true)).Total == 2);
            Check(index.Query(new("(?<=白)魔杖", ItemBrowseScope.Catalog, UseRegex: true)).Total == 1);
            Check(index.Query(new("^(.)\\1$", ItemBrowseScope.Catalog, UseRegex: true)).Rows.Single().Item.Id == 40);
            QueryError(() => index.Query(new("[", ItemBrowseScope.Catalog, UseRegex: true)));
            var difficult = new ItemBrowser([new(99, new string('a', 10_000) + "!", "", false)],
                new("test", "test", DataQuality.Unavailable), [], new());
            QueryError(() => difficult.Query(new("^(a+)+$", ItemBrowseScope.Catalog, UseRegex: true)));
        });
        test("Reverse recipe index preserves alternative sources every ingredient and immutable inputs", () =>
        {
            var ingredients = new List<ItemIngredient> { new(10, 2), new(20, 4) };
            var recipes = new List<ItemRecipeInfo> { new(1, 30, 3, "木工", 10, ingredients), new(2, 30, 1, "炼金", 15, [new(10, 1)]) };
            var index = new ItemKnowledgeIndex(recipes, []);
            ingredients.Clear();
            recipes.Clear();
            Check(index.Sources(30).Count == 2 && index.Uses(10).Count == 2 && index.Uses(20).Count == 1);
            Check(index.Sources(30)[0].Ingredients.Count == 2 && index.Sources(30)[0].Yield == 3);
            Check(index.Sources(999).Count == 0 && index.Uses(999).Count == 0);
        });
        test("Material source resolution includes targeted ventures without changing item quality identity", () =>
        {
            var venture = new ItemVentureSource(1, 10, "采矿工", 20, 2, 60, 0, 30, new[] { 5, 10 });
            var index = new ItemKnowledgeIndex([], [], ventures: [venture]);
            var resolved = MaterialSourceResolver.Resolve(new(10, true), index);
            Check(resolved.HasEvidence && resolved.VentureDataAvailable && resolved.VentureSources.Single().TaskId == venture.TaskId);
            Check(MaterialSourceResolver.Resolve(new(11), index).VentureSources.Count == 0);
        });
        test("Vendor index preserves NPC multiple locations bundle outputs and unresolved currencies", () =>
        {
            var receives = new List<VendorReceive> { new(new(10), 2), new(new(20, true), 1) };
            var costs = new List<VendorCost> { new(30, 5, "代币"), new(null, 1, "", false) };
            var locations = new List<GameMapLocation> { new(1, 2, 10, 0, 20, "甲"), new(1, 3, 20, 0, 30, "乙") };
            var offer = new ItemVendorOffer(1, "商人", 5, "兑换", VendorKind.Exchange, receives, costs, locations, true);
            var index = new ItemKnowledgeIndex([], [offer]);
            receives.Clear();
            costs.Clear();
            locations.Clear();
            Check(index.Vendors(10).Single().Locations.Count == 2 && index.Vendors(20).Single().Receives[1].Item.IsHQ);
            Check(index.Exchanges(30).Count == 1 && index.Exchanges(1).Count == 0);
            Check(index.Vendors(10).Single().Costs.Count == 2 && index.Vendors(10).Single().Conditional);
        });
        test("Vendor index preserves HQ costs and rejects quality on unresolved or non-item currency", () =>
        {
            var hq = new VendorCost(30, 5, "材料") { IsHQ = true };
            var offer = new ItemVendorOffer(1, "商人", 5, "兑换", VendorKind.Exchange,
                [new(new(10), 1)], [hq], [], true);
            var index = new ItemKnowledgeIndex([], [offer]);
            Check(index.Vendors(10).Single().Costs.Single().IsHQ);
            Check(index.Exchanges(30).Single().Costs.Single() == hq);
            foreach (var invalid in new[]
            {
                hq with { Resolved = false },
                hq with { ItemId = null },
                hq with { ItemId = 0 }
            })
            {
                try
                {
                    _ = new ItemKnowledgeIndex([], [offer with { Costs = [invalid] }]);
                    throw new Exception("Invalid HQ cost was accepted.");
                }
                catch (InvalidDataException) { }
            }
        });
        test("Vendor entry paths freeze shared references for offers and collectables without implying current qualification", () =>
        {
            var quests = new List<VendorConditionReference> { new(VendorConditionKind.EntryQuest, 10, "入口任务") };
            var paths = new List<VendorEntryPath> { new(quests), new([]) };
            var routes = new VendorEntryRoutes(paths);
            var offer = new ItemVendorOffer(1, "商人", 2, "商店", VendorKind.Gil,
                [new(new(10), 1)], [], [], false)
            {
                EntryRoutes = routes
            };
            var use = new ItemCollectableUse(20, 1, "交付", "", 1, 10, 100, 200, 300, 0, "", 0, "",
                new(CollectableRewardKind.Item, 10, 1, 2, 3), [new(1, "商人", []) { EntryRoutes = routes }]);
            var index = new ItemKnowledgeIndex([], [offer, offer with { ShopId = 3 }], collectables: [use]);
            quests.Clear();
            paths.Clear();
            var frozen = index.Vendors(10);
            Check(frozen.All(x => x.Conditional && x.EntryRoutes.Paths.Count == 2));
            Check(frozen[0].EntryRoutes.Paths[0].Requirements.Single().Id == 10);
            Check(ReferenceEquals(frozen[0].EntryRoutes, frozen[1].EntryRoutes));
            Check(ReferenceEquals(frozen[0].EntryRoutes, index.CollectableRewards(10).Single().Vendors!.Single().EntryRoutes));
            try
            {
                ((IList<VendorEntryPath>)frozen[0].EntryRoutes.Paths).Clear();
                throw new Exception("Mutable paths.");
            }
            catch (NotSupportedException) { }
            var partial = new ItemKnowledgeIndex([], [offer with { EntryRoutes = new([], true) }]).Vendors(10).Single();
            Check(partial.Conditional && partial.EntryRoutes.Incomplete);
        });
        test("Vendor entry snapshots reject excessive paths quests and non-entry facts", () =>
        {
            var quest = new VendorConditionReference(VendorConditionKind.EntryQuest, 1, "");
            var invalid = new VendorEntryRoutes[]
            {
                new(Enumerable.Range(0, VendorEntryRoutes.MaximumPaths + 1).Select(_ => new VendorEntryPath([])).ToArray()),
                new([new(Enumerable.Repeat(quest, VendorEntryPath.MaximumRequirements + 1).ToArray())]),
                new([new([quest with { Kind = VendorConditionKind.ShopQuest }])]),
                new([new([quest with { Id = 0 }])]), new([new([quest with { Name = null! }])])
            };
            foreach (var routes in invalid)
            {
                try
                {
                    _ = new ItemKnowledgeIndex([], [new(1, "商人", 2, "商店", VendorKind.Gil,
                        [new(new(10), 1)], [], [], false) { EntryRoutes = routes }]);
                    throw new Exception("Invalid routes accepted.");
                }
                catch (InvalidDataException) { }
            }
        });
        test("Vendor condition references are frozen and cannot turn into an unconditional offer", () =>
        {
            var references = new List<VendorConditionReference>
            {
                new(VendorConditionKind.ShopQuest, 1, "商店任务"),
                new(VendorConditionKind.ItemQuest, 2, ""),
                new(VendorConditionKind.Achievement, 3, "条目成就")
            };
            var offer = new ItemVendorOffer(1, "商人", 2, "商店", VendorKind.Gil,
                [new(new(10), 1)], [new(1, 20, "金币")], [], false)
            {
                Conditions = references
            };
            var index = new ItemKnowledgeIndex([], [offer]);
            references.Clear();
            var frozen = index.Vendors(10).Single();
            Check(frozen.Conditional && frozen.Conditions.Count == 3 && frozen.Conditions[1].Name == "");
            Check(frozen.Conditions[2].Kind == VendorConditionKind.Achievement && frozen.Conditions[2].Id == 3);
            var rejected = false;
            try
            {
                ((IList<VendorConditionReference>)frozen.Conditions).Clear();
            }
            catch (NotSupportedException)
            {
                rejected = true;
            }
            Check(rejected && frozen.Conditions.Count == 3);
        });
        test("Vendor index rejects malformed or oversized static condition references", () =>
        {
            var offer = new ItemVendorOffer(1, "商人", 2, "商店", VendorKind.Gil,
                [new(new(10), 1)], [], [], true);
            foreach (IReadOnlyList<VendorConditionReference> references in new IReadOnlyList<VendorConditionReference>[]
            {
                [new(VendorConditionKind.ItemQuest, 0, "")],
                [new((VendorConditionKind)999, 1, "")],
                [new(VendorConditionKind.ShopQuest, 1, null!)],
                Enumerable.Range(1, ItemVendorOffer.MaximumConditions + 1)
                    .Select(x => new VendorConditionReference(VendorConditionKind.ItemQuest, (uint)x, "")).ToArray()
            })
            {
                var rejected = false;
                try
                {
                    _ = new ItemKnowledgeIndex([], [offer with { Conditions = references }]);
                }
                catch (InvalidDataException)
                {
                    rejected = true;
                }
                Check(rejected);
            }
        });
        test("Gathering index preserves item variants node requirements and precise locations", () =>
        {
            var sources = new List<ItemGatheringSource>
            {
                new(10, 100, 200, 300, "青磷泉", "采矿", 90, null, 700, 2, true, false, new(1, 2, 10, 0, 20, "地图甲"), GatheringLocationKind.Node, GatheringSchedule.Unknown),
                new(10, 101, 201, 301, "珊瑚礁", "捕鱼", 95, null, null, 1, false, true, new(1, 3, 30, 0, 40, "地图乙"), GatheringLocationKind.Node, GatheringSchedule.NoTimeRestriction)
            };
            var index = new ItemKnowledgeIndex([], [], gathering: sources);
            sources.Clear();
            Check(index.GatheringSourceCount == 2 && index.Gathering(10).Count == 2);
            Check(index.Gathering(10)[0].PerceptionRequired == 700 && index.Gathering(10)[0].Stars == 2);
            Check(index.Gathering(10)[1].Spearfishing && index.Gathering(10)[1].Location?.MapId == 3);
            Check(index.Gathering(999).Count == 0 && index.GatheringDataAvailable);
            var unavailable = new ItemKnowledgeIndex([], [], gatheringDataAvailable: false);
            Check(!unavailable.GatheringDataAvailable && unavailable.Gathering(10).Count == 0);
        });
        test("Fishing and collectable relationships preserve alternative sources quests and immutable inputs", () =>
        {
            var fishing = new List<ItemFishingSource>
            {
                new(10, 100, "钓场甲", 1, "地区甲", 50), new(10, 100, "钓场甲", 1, "地区甲", 50),
                new(10, 200, "钓场乙", 2, "地区乙", 90)
            };
            var collectables = new List<ItemCollectableUse>
            {
                new(20, 1, "收藏品商店", "制作", 50, 60, 100, 200, 300, 3, "条目任务", 4, "商店任务",
                    Vendors: [new(700, "摩杜纳交付员", [new(1, 2, 10, 0, 20, "摩杜纳")])]),
                new(20, 2, "另一商店", "采集", 80, 90, 500, 600, 700, 0, "", 0, "")
            };
            var index = new ItemKnowledgeIndex([], [], fishing: fishing, collectables: collectables);
            fishing.Clear();
            collectables.Clear();
            Check(index.FishingSourceCount == 2 && index.Fishing(10).Select(x => x.SpotId).SequenceEqual(new uint[] { 100, 200 }));
            Check(index.Fishing(999).Count == 0 && index.FishingDataAvailable);
            Check(index.CollectableUseCount == 2 && index.Collectables(20)[0].RequiredQuestId == 3
                && index.Collectables(20)[0].ShopQuestId == 4 && index.Collectables(20)[1].LowCollectability == 500);
            Check(index.Collectables(20)[0].Vendors?.Single().NpcId == 700
                && index.Collectables(20)[0].Vendors?.Single().Locations.Single().Place == "摩杜纳");
            Check(index.Collectables(999).Count == 0 && index.CollectableDataAvailable);
            // 收藏品价值不能冒充普通兑换货币或NQ/HQ商店，亦不生成未经核实的地图坐标。
            Check(index.Vendors(20).Count == 0 && index.Exchanges(20).Count == 0 && index.Gathering(10).Count == 0);
        });
        test("Invalid collectable NPC identities and locations are rejected", () =>
        {
            var use = new ItemCollectableUse(20, 1, "收藏品商店", "制作", 50, 60, 100, 200, 300,
                0, "", 0, "", Vendors: [new(700, "交付员", [new(1, 2, 10, 0, 20, "摩杜纳")])]);
            foreach (var invalid in new[]
            {
                use with { Vendors = [new(0, "交付员", [])] },
                use with { Vendors = [new(700, "", [])] },
                use with { Vendors = [new(700, "交付员", [new(0, 2, 10, 0, 20, "摩杜纳")])] },
                use with { Vendors = [new(700, "交付员", [new(1, 2, float.NaN, 0, 20, "摩杜纳")])] }
            })
            {
                var rejected = false;
                try
                {
                    _ = new ItemKnowledgeIndex([], [], collectables: [invalid]);
                }
                catch (InvalidDataException)
                {
                    rejected = true;
                }
                Check(rejected);
            }
        });
        test("Unavailable optional item knowledge retains independent recipes vendors and other sources", () =>
        {
            var recipe = new ItemRecipeInfo(1, 20, 1, "木工", 50, [new(10, 2)]);
            var fish = new ItemFishingSource(10, 100, "钓场", 1, "地区", 50);
            var use = new ItemCollectableUse(20, 1, "商店", "", 50, 60, 100, 200, 300, 0, "", 0, "");
            var fishingFailed = new ItemKnowledgeIndex([recipe], [], fishingDataAvailable: false, collectables: [use]);
            Check(!fishingFailed.FishingDataAvailable && fishingFailed.Fishing(10).Count == 0
                && fishingFailed.Collectables(20).Count == 1 && fishingFailed.Sources(20).Count == 1);
            var collectablesFailed = new ItemKnowledgeIndex([recipe], [], fishing: [fish], collectableDataAvailable: false);
            Check(!collectablesFailed.CollectableDataAvailable && collectablesFailed.Collectables(20).Count == 0
                && collectablesFailed.Fishing(10).Count == 1 && collectablesFailed.VendorDataAvailable);
        });
        test("Invalid fishing identities and contradictory collectability thresholds cannot enter knowledge index", () =>
        {
            var fish = new ItemFishingSource(10, 100, "钓场", 1, "地区", 50);
            foreach (var invalid in new[] { fish with { ItemId = 0 }, fish with { SpotId = 0 }, fish with { TerritoryId = 0 },
                fish with { Level = -1 }, fish with { Spot = " " }, fish with { Region = "" } })
            {
                var rejected = false;
                try
                {
                    _ = new ItemKnowledgeIndex([], [], fishing: [invalid]);
                }
                catch (InvalidDataException)
                {
                    rejected = true;
                }
                Check(rejected);
            }
            var use = new ItemCollectableUse(20, 1, "商店", "", 50, 60, 100, 200, 300, 0, "", 0, "");
            foreach (var invalid in new[] { use with { ItemId = 0 }, use with { ShopId = 0 }, use with { Shop = "" },
                use with { MinLevel = -1 }, use with { MaxLevel = 49 }, use with { LowCollectability = 0 },
                use with { MidCollectability = 99 }, use with { HighCollectability = 199 } })
            {
                var rejected = false;
                try
                {
                    _ = new ItemKnowledgeIndex([], [], collectables: [invalid]);
                }
                catch (InvalidDataException)
                {
                    rejected = true;
                }
                Check(rejected);
            }
        });
        test("Collectable definitions preserve absent trailing tiers without accepting inverted or missing middle tiers", () =>
        {
            var use = new ItemCollectableUse(20, 1, "商店", "", 80, 80, 6300, 7500, 0, 0, "", 0, "");
            var index = new ItemKnowledgeIndex([], [], collectables: [use, use with { ItemId = 21, MidCollectability = 0 }]);
            Check(index.Collectables(20).Single().HighCollectability == 0);
            Check(index.Collectables(21).Single().MidCollectability == 0);
            foreach (var invalid in new[] { use with { MidCollectability = 0, HighCollectability = 8000 },
                use with { MidCollectability = -1 }, use with { HighCollectability = -1 } })
            {
                var rejected = false;
                try
                {
                    _ = new ItemKnowledgeIndex([], [], collectables: [invalid]);
                }
                catch (InvalidDataException)
                {
                    rejected = true;
                }
                Check(rejected);
            }
        });
        test("Incomplete collectable source preserves verified relationships without claiming full coverage", () =>
        {
            var use = new ItemCollectableUse(20, 1, "商店", "", 50, 60, 100, 200, 300, 0, "", 0, "");
            var index = new ItemKnowledgeIndex([], [], collectables: [use], collectableDataAvailable: false);
            Check(!index.CollectableDataAvailable && index.Collectables(20).Count == 1);
            var preserved = index.Collectables(20)[0];
            Check((preserved with
            {
                Vendors = null
            }) == use && preserved.Vendors!.Count == 0);
            Check(index.Collectables(21).Count == 0);
            Check(index.VendorDataAvailable && index.FishingDataAvailable);
        });
        test("Collectable rewards retain tier quantities and reverse sources without becoming ordinary vendor offers", () =>
        {
            var use = new ItemCollectableUse(31101, 3866625, "交换材料", "", 80, 80, 360, 540, 720, 0, "", 0, "",
                new(CollectableRewardKind.Item, 30315, 2, 3, 5));
            var scrip = use with
            {
                ItemId = 20,
                ShopId = 3866626,
                Reward = new(CollectableRewardKind.Scrip, 33913, 14, 15, 16)
            };
            var inputs = new List<ItemCollectableUse> { use, scrip, use };
            var index = new ItemKnowledgeIndex([], [], collectables: inputs);
            inputs.Clear();
            Check(index.CollectableUseCount == 2 && index.CollectableRewardDataAvailable);
            Check(ReferenceEquals(index.Collectables(31101).Single(), index.CollectableRewards(30315).Single()));
            Check(index.CollectableRewards(33913).Single().Reward?.HighQuantity == 16);
            Check(index.CollectableRewards(30315).Single().Reward?.MidQuantity == 3);
            Check(index.CollectableRewards(999).Count == 0 && index.Vendors(30315).Count == 0 && index.Exchanges(31101).Count == 0);
        });
        test("Unresolved collectable rewards preserve delivery requirements and never invent a currency item", () =>
        {
            var use = new ItemCollectableUse(20, 1, "商店", "", 50, 60, 100, 200, 300, 0, "", 0, "",
                new(CollectableRewardKind.Scrip, null, 10, 20, 30));
            var index = new ItemKnowledgeIndex([], [], collectables: [use, use with { ItemId = 21, Reward = null }]);
            Check(index.CollectableDataAvailable && !index.CollectableRewardDataAvailable);
            Check(index.Collectables(20).Single().Reward?.HighQuantity == 30 && index.Collectables(21).Count == 1);
            Check(index.CollectableRewards(2).Count == 0 && index.CollectableRewards(20).Count == 0);
            var partial = new ItemKnowledgeIndex([], [], collectables: [use with { Reward = use.Reward! with { ItemId = 33913 } }], collectableDataAvailable: false);
            Check(!partial.CollectableRewardDataAvailable && partial.CollectableRewards(33913).Count == 1);
        });
        test("Invalid reward identities kinds and negative quantities are rejected before indexing", () =>
        {
            var use = new ItemCollectableUse(20, 1, "商店", "", 50, 60, 100, 200, 300, 0, "", 0, "");
            var reward = new ItemCollectableReward(CollectableRewardKind.Item, 30, 1, 2, 3);
            foreach (var invalid in new[] { reward with { ItemId = 0 }, reward with { Kind = (CollectableRewardKind)100 },
                reward with { LowQuantity = -1 }, reward with { MidQuantity = -1 }, reward with { HighQuantity = -1 } })
            {
                var rejected = false;
                try
                {
                    _ = new ItemKnowledgeIndex([], [], collectables: [use with { Reward = invalid }]);
                }
                catch (InvalidDataException)
                {
                    rejected = true;
                }
                Check(rejected);
            }
        });
        test("Gathering area facts retain unknown coordinates and reject mismatched map identities", () =>
        {
            var source = new ItemGatheringSource(10, 1, 2, 3, "点", "采集", 1, null, null, 0, false, false,
                null, GatheringLocationKind.Unknown, GatheringSchedule.Unknown)
            {
                Area = new(1, "区域", "地区")
            };
            Check(new ItemKnowledgeIndex([], [], gathering: [source]).Gathering(10).Single().Area == source.Area);
            foreach (var invalid in new[]
            {
                source with { Area = new(0, "", "地区") },
                source with { Area = new(1, "", "") },
                source with { Area = new(1, "", "地区", SubArea: "猜测楼层") },
                source with { Area = new(1, "", "地区", 2), Location = new(3, 2, 0, 0, 0, "地图"), LocationKind = GatheringLocationKind.Node },
                source with { Area = new(1, "", "地区", 2), Location = new(1, 3, 0, 0, 0, "地图"), LocationKind = GatheringLocationKind.Node }
            })
            {
                var rejected = false;
                try
                {
                    _ = new ItemKnowledgeIndex([], [], gathering: [invalid]);
                }
                catch (InvalidDataException)
                {
                    rejected = true;
                }
                Check(rejected);
            }
        });
        test("Invalid static relationships fail before appearing as valid offers", () =>
        {
            var rejected = false;
            try
            {
                _ = new ItemKnowledgeIndex([new(1, 2, 0, "", 1, [])], []);
            }
            catch (InvalidDataException)
            {
                rejected = true;
            }
            Check(rejected);
            rejected = false;
            try
            {
                _ = new ItemKnowledgeIndex([], [new(1, "", 2, "", VendorKind.Gil, [new(new(3), 1)], [], [new(0, 0, float.NaN, 0, 0, "")], false)]);
            }
            catch (InvalidDataException)
            {
                rejected = true;
            }
            Check(rejected);
            rejected = false;
            try
            {
                _ = new ItemKnowledgeIndex([], [], gathering:
                    [new(0, 1, 2, 3, "点", "采集", 1, null, 0, 0, false, false,
                        new(1, 2, 0, 0, 0, "地图"), GatheringLocationKind.Node, GatheringSchedule.Unknown)]);
            }
            catch (InvalidDataException)
            {
                rejected = true;
            }
            Check(rejected);
        });
    }
}
