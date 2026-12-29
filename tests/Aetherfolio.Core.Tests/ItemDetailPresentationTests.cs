using Aetherfolio.Core;

internal static class ItemDetailPresentationTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Item detail semantics assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        static ItemDefinition Definition(bool tradable = false, uint sell = 0)
            => new("", 99999, sell, 999, new(1, 1, 1, 0, tradable, false, false, false));
        static ItemVendorOffer Offer(bool conditional = false, bool hq = false)
            => new(1, "NPC", 1, "Shop", VendorKind.Gil, [new(new(10, hq), 2)], [new(1, 25, "gil")], [], conditional);
        static ItemEquipmentDetails Equipment(ItemEquipmentSlot slot, int physical = 0, int magical = 0,
            int delay = 0, int defense = 0, int magicDefense = 0, int blockRate = 0, int block = 0)
            => new([slot], ItemJobRestriction.Unknown, [], [], "", "", 0, false,
                physical, magical, delay, defense, magicDefense, blockRate, block, []);

        test("Gil balance suppresses universal recipe and exchange browsers without truncating the knowledge index", () =>
        {
            var offers = Enumerable.Range(1, 2000).Select(id => new ItemVendorOffer(1, "NPC", (uint)id, "Shop", VendorKind.Exchange,
                [new(new((uint)id + 100), 1)], [new(1, 10, "gil")], [], false)).ToArray();
            var index = new ItemKnowledgeIndex([], offers);
            var detail = ItemDetailPresentation.Build(new(ItemDetailApplicability.GilItemId), null, index);
            Check(detail.ExchangeUses.Count == 0 && detail.ExchangeUse.State == ItemRelationState.NotApplicable);
            Check(detail.RecipeUses.Count == 0 && !detail.HasVendorSources);
            Check(index.Exchanges(ItemDetailApplicability.GilItemId).Count == offers.Length);
        });
        test("High cardinality exchange preview stays bounded and keeps full directional counts", () =>
        {
            var offers = Enumerable.Range(1, 2000).Select(id => new ItemVendorOffer(1, "NPC", (uint)id, "Shop", VendorKind.Exchange,
                [new(new((uint)id + 100), 1)], [new(10, 2, "token")], [], false)).ToArray();
            var index = new ItemKnowledgeIndex([], offers);
            var detail = ItemDetailPresentation.Build(new(10), null, index);
            Check(detail.ExchangeUse.Count == offers.Length && detail.ExchangeUses.Count == 48);
            Check(index.Exchanges(10).Count == offers.Length);
            Check(ItemDetailPresentation.Build(new(10, true), null, index).ExchangeUse.Count == 0);
        });

        test("Raw NPC price without a shop relationship never becomes a purchase", () =>
        {
            var raw = Definition();
            var detail = ItemDetailPresentation.Build(new(10), raw, new([], []));
            Check(raw.NpcBuyPrice == 99999 && !detail.HasVendorSources);
            Check(detail.Purchase.State == ItemRelationState.NoRecordInCoverage);
            Check(!raw.Search.Tradable && raw.NpcSellPrice == 0);
            Check(!Definition(sell: 5).Search.Tradable && Definition(sell: 5).NpcSellPrice == 5);
        });
        test("Confirmed gold purchase retains quantity price and conditions independently of raw price", () =>
        {
            var offer = Offer(true);
            var detail = ItemDetailPresentation.Build(new(10), Definition(), new([], [offer]));
            Check(detail.Purchase.HasEvidence && detail.Purchases.Single().Conditional);
            Check(detail.Purchases.Single().Costs.Single().Quantity == 25);
            Check(detail.Purchases.Single().Receives.Single().Quantity == 2);
        });
        test("Recipe sources and consumption and exchange receipt and cost are directional and quality aware", () =>
        {
            ItemRecipeInfo[] recipes = [new(1, 10, 1, "CRP", 1, [new(11, 1)], true), new(2, 20, 1, "CRP", 1, [new(10, 2)])];
            var exchange = Offer() with
            {
                Kind = VendorKind.Exchange,
                Costs = [new(10, 3, "token"), new(11, 2, "material")],
                Receives = [new(new(30), 1)]
            };
            var detail = ItemDetailPresentation.Build(new(10), null, new(recipes, [exchange]));
            Check(detail.RecipeSources.Single().Id == 1 && detail.RecipeUses.Single().Id == 2);
            Check(detail.Purchases.Count == 0 && detail.ExchangeUses.Single().Costs.Count == 2);
            var hq = ItemDetailPresentation.Build(new(10, true), null, new(recipes, [Offer(), exchange]));
            Check(hq.Purchases.Count == 0 && hq.ExchangeUses.Count == 0 && hq.RecipeSources.Count == 1);
        });
        test("Achievement reward evidence never becomes an achievement use or an HQ reward", () =>
        {
            var index = new ItemKnowledgeIndex([], [], achievementRewards: [new(4, 10)]);
            var detail = ItemDetailPresentation.Build(new(10), null, index);
            Check(detail.AchievementReward.HasEvidence && detail.AchievementUse.State == ItemRelationState.Unsupported);
            Check(ItemDetailPresentation.Build(new(11), null, index).AchievementReward.State == ItemRelationState.NoRecordInCoverage);
            Check(ItemDetailPresentation.Build(new(10, true), null, index).AchievementReward.State == ItemRelationState.NotApplicable);
        });
        test("Unloaded loading failed unsupported and covered empty relations remain distinct", () =>
        {
            Check(ItemDetailPresentation.Build(new(10), null, null).Purchase.State == ItemRelationState.NotLoaded);
            Check(ItemDetailPresentation.Build(new(10), null, null, loading: true).Purchase.State == ItemRelationState.Loading);
            Check(ItemDetailPresentation.Build(new(10), null, null, failed: true).Purchase.State == ItemRelationState.Unavailable);
            Check(ItemDetailPresentation.Build(new(10), null, new([], [], false)).Purchase.State == ItemRelationState.Unavailable);
            Check(ItemDetailPresentation.Build(new(10), null, new([], [])).AchievementReward.State == ItemRelationState.Unavailable);
        });
        test("Partial vendor failure keeps confirmed offers and other successful source relations", () =>
        {
            var index = new ItemKnowledgeIndex([new(1, 10, 1, "CRP", 1, [])], [Offer()], false);
            var detail = ItemDetailPresentation.Build(new(10), null, index);
            Check(detail.Purchase.State == ItemRelationState.Partial && detail.HasVendorSources && detail.HasRecipes);
            Check(ItemDetailPresentation.HasVendorSource(new(10), index));
            Check(!ItemDetailPresentation.HasVendorSource(new(11), index));
        });
        test("Weapon metrics include meaningful zero magic and exact seconds but no defense or block", () =>
        {
            var metrics = ItemDetailPresentation.Metrics(Equipment(ItemEquipmentSlot.MainHand, physical: 20, delay: 2400));
            Check(metrics.Count == 3 && metrics.Single(x => x.Kind == EquipmentMetricKind.MagicalDamage).Value == 0);
            Check(metrics.Single(x => x.Kind == EquipmentMetricKind.DelaySeconds).Value == 2.4m);
        });
        test("Armor defense preserves legitimate zeros and excludes weapon and shield fields", () =>
        {
            var metrics = ItemDetailPresentation.Metrics(Equipment(ItemEquipmentSlot.Body, defense: 5));
            Check(metrics.Count == 2 && metrics.Single(x => x.Kind == EquipmentMetricKind.MagicalDefense).Value == 0);
        });
        test("Accessories non-equipment tools and unavailable attributes have no irrelevant combat metrics", () =>
        {
            Check(ItemDetailPresentation.Metrics(Equipment(ItemEquipmentSlot.RightFinger, defense: 1, magicDefense: 1)).Count == 0);
            Check(ItemDetailPresentation.Metrics(Equipment(ItemEquipmentSlot.MainHand)).Count == 0);
            Check(ItemDetailPresentation.Metrics(null).Count == 0);
        });
        test("Shield metrics are distinct from offhand tools", () =>
        {
            var metrics = ItemDetailPresentation.Metrics(Equipment(ItemEquipmentSlot.OffHand, blockRate: 5));
            Check(metrics.Count == 2 && metrics.Single(x => x.Kind == EquipmentMetricKind.BlockStrength).Value == 0);
            Check(ItemDetailPresentation.Metrics(Equipment(ItemEquipmentSlot.OffHand)).Count == 0);
        });
        test("Gathering and crafting tools do not expose incidental combat fields from Item", () =>
        {
            var tool = Equipment(ItemEquipmentSlot.MainHand, physical: 7, magical: 4, delay: 3200) with
            {
                JobRestriction = new(1, "BOT", [new(17, "Botanist")], true)
            };
            Check(ItemDetailPresentation.Metrics(tool).Count == 0);
            var weapon = tool with
            {
                JobRestriction = new(2, "GLA", [new(1, "Gladiator")], true)
            };
            Check(ItemDetailPresentation.Metrics(weapon).Count == 3);
        });
        test("Model relationships require complete identical identifiers and retain independent item restrictions", () =>
        {
            var index = new ItemModelIndex([
                new(1, new(100, 200, 4)), new(2, new(100, 200, 4)),
                new(3, new(100, 201, 4)), new(4, new(101, 200, 4)),
                new(5, new(100, 200, 3)), new(6, new(0, 200, 4)),
                new(7, new(100, 200, 0)), new(0, new(100, 200, 4))]);
            Check(index.ItemCount == 2 && index.GroupCount == 1);
            Check(index.Read(1).SequenceEqual([1u, 2u]) && ReferenceEquals(index.Read(1), index.Read(2)));
            Check(index.Read(3).Count == 0 && index.Read(5).Count == 0 && index.Read(6).Count == 0);
            var definition = Definition() with
            {
                Search = Definition().Search with
                {
                    DyeCount = 2,
                    Jobs = "BRD"
                }
            };
            var presentation = ItemDetailPresentation.Build(new(1), definition, new([], [], models: index));
            Check(presentation.ModelMatches.SequenceEqual([2u]));
            Check(definition.Search.DyeCount == 2 && definition.Search.Jobs == "BRD");
            // 名称、图标、品级和染色不进入模型相等判定，也不被关系投影改写。
        });
        test("Invalid or cancelled model catalogs never publish a partial index", () =>
        {
            try
            {
                _ = new ItemModelIndex([new(1, new(1, 0, 1)), new(1, new(2, 0, 1))]);
                throw new Exception("Duplicate model identity accepted.");
            }
            catch (InvalidDataException) { }
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try
            {
                _ = new ItemModelIndex([new(1, new(1, 0, 1))], cancellation.Token);
                throw new Exception("Cancelled model catalog accepted.");
            }
            catch (OperationCanceledException) { }
        });
        test("Four inventory pages use only complete 4 by 1 2 by 2 or vertical arrangements", () =>
        {
            Check(StoragePageArrangement.Choose(1000, 200, 10, 4).Columns == 4);
            Check(StoragePageArrangement.Choose(700, 200, 10, 4).Columns == 2);
            Check(StoragePageArrangement.Choose(400, 200, 10, 4).Columns == 1);
            Check(StoragePageArrangement.Choose(1000, 200, 10, 4, 150).CrystalsBeside);
            Check(!StoragePageArrangement.Choose(840, 200, 10, 4, 150).CrystalsBeside);
            Check(StoragePageArrangement.Choose(2000, 400, 20, 4).Columns == 4);
        });
    }
}
