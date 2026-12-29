namespace Aetherfolio.Core;

public readonly record struct InventoryStorageKey(string Source, int Owner = 0, bool Extra = false);
public enum InventoryOptimizationRule
{
    All, Distributed, WithinStorage, AcrossStorage, SmallStacks, RecipeSpecificMaterial, NpcPurchasable, NpcSale
}
public enum InventoryConsolidationStatus
{
    Ready, SpaceShortage, NoKnownDestination, NotStackable, UnknownStackData, VerifyInventory
}
public sealed record StorageUsage(InventoryStorageKey Storage, int Capacity, int Occupied, int Empty, int Unknown, DataQuality Quality);
public sealed record OptimizationPolicy(ItemKey Item, bool Protected, long RetainQuantity, bool Excluded = false)
{
    public static OptimizationPolicy[] FromPersonal(PersonalData personal, IReadOnlySet<Guid>? excludedTagIds)
    {
        var excludedNames = personal.TagDefinitions
            .Where(tag => excludedTagIds?.Contains(tag.Id) == true)
            .Select(tag => tag.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return personal.Items.Select(item => new OptimizationPolicy(item.Item, item.IsProtected, item.RetainQuantity,
            item.Tags.Any(excludedNames.Contains))).ToArray();
    }
}
public sealed record NpcInventoryReference(uint? BaseBuyPrice, uint? BaseSellPrice, long? BuyPrice,
    long? ConditionalBuyPrice, bool VendorDataAvailable);
public sealed record InventoryRecipeUse(uint RecipeId, uint OutputId, string OutputName, string Job, int Level,
    long IngredientQuantity, long Yield, long PotentialOutputQuantity);
public sealed record InventoryConsolidationSuggestion(InventoryConsolidationStatus Status, InventoryStorageKey? Target,
    int PotentialFreedSlots, int AdditionalEmptySlots, int AvailableEmptySlots, DataQuality? TargetQuality,
    bool HasUnknownLocations, bool HasHistoricalLocations);
public sealed record Reacquisition(string Vendor, string Shop, long Amount, long Batches, long Units, long Price, long Cost);
public sealed record InventoryOptimizationRow(CatalogItem Item, ItemKey Key, long Quantity, int? StackCount,
    int WithinStorageFreed, int AcrossStorageFreed, int SmallStackCount, bool Protected, long RetainQuantity,
    IReadOnlyList<StorageLocation> Locations, NpcInventoryReference Npc, long? NpcSaleValue,
    int StorageCount, InventoryConsolidationSuggestion? Consolidation, InventoryRecipeUse? RecipeUse)
{
    public ItemUsageSummary? Usage
    {
        get; init;
    }
    public long KnownAcrossStores
    {
        get; init;
    }
    public long Carry
    {
        get; init;
    }
    public bool OrdinaryMaterial
    {
        get; init;
    }
    public Reacquisition? Replacement
    {
        get; init;
    }
    public long? ReacquireTotalCost => Replacement?.Cost;
    public int? CraftSources
    {
        get; init;
    }
    public int? GatheringSources
    {
        get; init;
    }
    public bool? HasExchange
    {
        get; init;
    }
    public decimal? ReacquireCostPerSlot
    {
        get; init;
    }
    public InventoryQuantityEvidence? Evidence
    {
        get; init;
    }
    public OrganizationScenario Scenario
    {
        get; init;
    }
    // 跨处数值只包含各处先合并后还能额外释放的格数，避免重复相加。
    public int TotalFreed => WithinStorageFreed + AcrossStorageFreed;
    public bool IsDistributed => StorageCount > 1;
}
public sealed record InventoryOptimizationQuery(string Text = "", InventorySourceFilter Source = InventorySourceFilter.All,
    InventoryOptimizationRule Rule = InventoryOptimizationRule.All, int SmallStackThreshold = 3, int Page = 0,
    int MaximumNpcBuyPrice = 50000, uint? NativeCategoryId = null, IReadOnlySet<Guid>? ExcludedTagIds = null,
    OrganizationScenario Scenario = OrganizationScenario.Lossless, SupplySelection Supply = SupplySelection.Unknown,
    SupplyBasis Basis = SupplyBasis.Unspecified);
public sealed record InventoryOptimizationPage(IReadOnlyList<StorageUsage> Usage, IReadOnlyList<InventoryOptimizationRow> Rows,
    int Total, int Page, int PageCount, int WithinStorageFreed, int AcrossStorageFreed, int UnknownStackItems)
{
    public static InventoryOptimizationPage Empty { get; } = new([], [], 0, 0, 1, 0, 0, 0);
    // 表现过滤先作用于全部候选，再分页；不能只过滤已经截取的20条。
    public IReadOnlyList<InventoryOptimizationRow> AllRows { get; init; } = [];
}

/// <summary>只分析当前角色的冻结托管快照；没有游戏服务、原生指针或移动/出售入口。</summary>
public static class InventoryOptimizer
{
    public const int PageSize = 20;
    public static InventoryOptimizationPage Analyze(IEnumerable<CatalogItem> catalog, IEnumerable<StorageContainer> storage,
        IEnumerable<int> retainerOwners, IEnumerable<OptimizationPolicy> policies, InventoryOptimizationQuery query,
        CancellationToken token = default, ItemKnowledgeIndex? knowledge = null, IReadOnlyList<StorageUsage>? capacity = null,
        DirectMaterialAnalysis? materials = null, IReadOnlyDictionary<ItemKey, long>? carry = null)
    {
        token.ThrowIfCancellationRequested();
        if (query.SmallStackThreshold is < 1 or > 999 || query.MaximumNpcBuyPrice < 0
            || !Enum.IsDefined(query.Source) || !Enum.IsDefined(query.Rule) || !Enum.IsDefined(query.Scenario)
            || !Enum.IsDefined(query.Supply) || !Enum.IsDefined(query.Basis))
            throw new ArgumentOutOfRangeException(nameof(query));
        var policyMap = policies.ToDictionary(p => p.Item);
        var orderedOwners = retainerOwners.Where(x => x > 0).Distinct().ToArray();
        var ownerOrder = new InventoryOwnerOrder(orderedOwners);
        var all = storage.ToArray();
        var fullUsage = capacity ?? InventoryCapacity.Calculate(all, orderedOwners, token);
        var complete = fullUsage.Count > 0 && fullUsage.All(x => x.Quality == DataQuality.Fresh && x.Unknown == 0);
        var bagReady = fullUsage.Any(x => x.Storage.Source == "current" && x.Quality == DataQuality.Fresh && x.Unknown == 0);
        var quantities = all.Where(c => InventoryCapacity.StorageKey(c) != null
                && c.Quality is DataQuality.Fresh or DataQuality.Stale)
            .SelectMany(c => c.Locations).GroupBy(s => s.Item)
            .ToDictionary(g => g.Key, g => (Total: g.Sum(s => s.Quantity),
                Bag: g.Where(s => s.Source == "current").Sum(s => s.Quantity)));
        var requirements = materials is { IsComplete: true }
            ? materials.Requirements.ToDictionary(x => x.Item, x => x.RequiredQuantity) : null;
        var usage = fullUsage
            .Where(x => InventoryCapacity.MatchesSource(x.Storage, query.Source)).ToArray();
        var locations = all.Where(c => InventoryCapacity.StorageKey(c) is { } key
                && InventoryCapacity.MatchesSource(key, query.Source) && c.Quality is DataQuality.Fresh or DataQuality.Stale)
            .SelectMany(c => c.Locations.Where(x => policyMap.GetValueOrDefault(x.Item)?.Excluded != true)
                .Select(location => (Storage: InventoryCapacity.StorageKey(c)!.Value, Location: location))).ToArray();
        var facts = catalog.ToDictionary(c => c.Id);
        var rows = new List<InventoryOptimizationRow>();
        var unknownStackItems = 0;
        foreach (var group in locations.GroupBy(x => x.Location.Item))
        {
            token.ThrowIfCancellationRequested();
            if (!facts.TryGetValue(group.Key.ItemId, out var fact))
            {
                unknownStackItems++;
                continue;
            }
            var slots = ownerOrder.Order(group.Select(x => x.Location), x => x.Source, x => x.Owner)
                .ThenBy(x => x.Container).ThenBy(x => x.Slot).ToArray();
            var quantity = slots.Aggregate(0L, (sum, s) => checked(sum + s.Quantity));
            var limit = fact.StackSize;
            var positioned = slots.All(x => x.PositionKind != SlotPositionKind.Unknown);
            var stackKnown = positioned && limit is > 0 && slots.All(x => x.Quantity <= limit.Value);
            if (query.NativeCategoryId is { } categoryId && fact.NativeCategory?.Id != categoryId)
                continue;
            // 无损归集仍可看全部物品；减量、清空和价格候选只接受已核实的普通材料。
            // 不从成就完成、商店记录或未找到某项属性反推可处置，缺少排除证据时也不放行。
            var ordinary = IsOrdinaryMaterial(fact, knowledge);
            if (!ordinary && (query.Scenario != OrganizationScenario.Lossless
                || query.Rule is InventoryOptimizationRule.NpcPurchasable or InventoryOptimizationRule.NpcSale))
                continue;
            if (!stackKnown)
                unknownStackItems++;
            var within = 0;
            var across = 0;
            var small = 0;
            if (stackKnown && limit > 1)
            {
                static int Required(long total, int size) => checked((int)(total / size + (total % size == 0 ? 0 : 1)));
                within = group.GroupBy(x => x.Storage).Sum(g => g.Count() - Required(g.Aggregate(0L, (n, x) => checked(n + x.Location.Quantity)), limit!.Value));
                across = slots.Length - Required(quantity, limit!.Value) - within;
                small = slots.Count(x => x.Quantity <= query.SmallStackThreshold && x.Quantity < limit);
            }
            var npc = ordinary ? NpcReference(fact, group.Key, knowledge)
                : new NpcInventoryReference(null, null, null, null, false);
            var storageCount = group.Select(x => x.Storage).Distinct().Count();
            var recipeUse = query.Rule is InventoryOptimizationRule.All or InventoryOptimizationRule.RecipeSpecificMaterial
                ? FindSingleRecipeUse(group.Key.ItemId, quantity, facts, knowledge, token) : null;
            // HQ不使用NQ售价倍率猜测总价值，也不把NQ商店当成同品质可回购。
            var saleValue = !group.Key.IsHQ && npc.BaseSellPrice is > 0 ? checked(quantity * npc.BaseSellPrice.Value) : (long?)null;
            var purchasable = !group.Key.IsHQ && npc.BuyPrice is { } buy && buy <= query.MaximumNpcBuyPrice;
            var carryQuantity = carry?.GetValueOrDefault(group.Key) ?? 0;
            var matches = query.Rule switch
            {
                InventoryOptimizationRule.Distributed => storageCount > 1,
                InventoryOptimizationRule.WithinStorage => within > 0,
                InventoryOptimizationRule.AcrossStorage => across > 0,
                InventoryOptimizationRule.SmallStacks => small > 0,
                InventoryOptimizationRule.RecipeSpecificMaterial => recipeUse is not null,
                InventoryOptimizationRule.NpcPurchasable => purchasable,
                InventoryOptimizationRule.NpcSale => saleValue.HasValue,
                _ => storageCount > 1 || within > 0 || across > 0 || small > 0 || recipeUse is not null || purchasable || saleValue.HasValue
                    || carryQuantity > 0 || fact.Cabinet?.RowId != null || knowledge?.Uses(group.Key.ItemId).Count > 0,
            };
            if (!matches && (query.Scenario == OrganizationScenario.Lossless || query.Rule != InventoryOptimizationRule.All))
                continue;
            var policy = policyMap.GetValueOrDefault(group.Key);
            var consolidation = storageCount > 1
                ? BuildConsolidationSuggestion(group.ToArray(), usage, quantity, limit, stackKnown, ownerOrder)
                : null;
            var usageSummary = knowledge?.Usage(group.Key.ItemId, token);
            var evidence = InventoryQuantityEvidence.Calculate(query.Source == InventorySourceFilter.Current ? quantity : quantities[group.Key].Total,
                bagReady ? quantities[group.Key].Bag : null, query.Source == InventorySourceFilter.Current ? bagReady : complete,
                query.Supply switch
                {
                    SupplySelection.NoReservation => 0,
                    SupplySelection.ActiveList => requirements?.GetValueOrDefault(group.Key),
                    _ => null
                }, policy?.RetainQuantity ?? 0, carryQuantity,
                stackKnown && query.Source is InventorySourceFilter.All or InventorySourceFilter.Current ? limit : null,
                policy?.Protected == true, query.Basis, query.Scenario);
            if (!ordinary)
                evidence = evidence with
                {
                    Excess = null,
                    NextThreshold = null
                };
            var replacement = ordinary && query.Scenario == OrganizationScenario.Reduce && evidence is
            { Review: QuantityReview.None, Complete: true, Floor: { } floor, AdditionalFreed: > 0 }
                ? ReplacementFor(group.Key, evidence.KnownTotal - floor, knowledge) : null;
            var costPerSlot = replacement == null ? (decimal?)null : (decimal)replacement.Cost / evidence.AdditionalFreed;
            rows.Add(new(fact, group.Key, quantity, positioned ? slots.Length : null, within, across, small,
                policy?.Protected == true, policy?.RetainQuantity ?? 0, Array.AsReadOnly(slots), npc, saleValue,
                storageCount, consolidation, recipeUse)
            {
                Scenario = query.Scenario,
                Usage = usageSummary,
                KnownAcrossStores = quantities[group.Key].Total,
                Carry = carryQuantity,
                OrdinaryMaterial = ordinary,
                Replacement = replacement,
                CraftSources = knowledge?.Sources(group.Key.ItemId).Count(r => !group.Key.IsHQ || r.CanHq),
                GatheringSources = !group.Key.IsHQ && knowledge?.GatheringDataAvailable == true
                    ? knowledge.Gathering(group.Key.ItemId).Count : null,
                HasExchange = knowledge?.VendorDataAvailable == true
                    ? knowledge.Vendors(group.Key.ItemId).Any(v => v.Kind != VendorKind.Gil
                        && v.Receives.Any(y => y.Item == group.Key)) : null,
                ReacquireCostPerSlot = costPerSlot,
                Evidence = evidence
            });
        }
        var expression = new ItemSearchExpression(query.Text, useRegex: true);
        expression.StartQueryBudget();
        var filtered = new List<InventoryOptimizationRow>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (expression.Matches(new(row.Item, row.Key, new(row.Quantity, DataQuality.Stale), row.StackCount ?? 0, [], row.Protected, row.RetainQuantity, false)))
                filtered.Add(row);
        }
        var ordered = filtered.OrderByDescending(x => Rank(x, query.Rule)).ThenByDescending(x => x.TotalFreed)
            .ThenBy(x => query.Rule == InventoryOptimizationRule.NpcPurchasable ? x.Npc.BuyPrice : null)
            .ThenBy(x => x.Key.ItemId).ThenBy(x => x.Key.IsHQ).ToArray();
        var pages = Math.Max(1, (ordered.Length + PageSize - 1) / PageSize);
        var page = Math.Clamp(query.Page, 0, pages - 1);
        return new(Array.AsReadOnly(usage.ToArray()), Array.AsReadOnly(ordered.Skip(page * PageSize).Take(PageSize).ToArray()),
            ordered.Length, page, pages, ordered.Sum(x => x.WithinStorageFreed), ordered.Sum(x => x.AcrossStorageFreed), unknownStackItems)
        {
            AllRows = Array.AsReadOnly(ordered)
        };
    }
    private static long Rank(InventoryOptimizationRow row, InventoryOptimizationRule rule) => rule switch
    {
        InventoryOptimizationRule.Distributed => row.StorageCount,
        InventoryOptimizationRule.WithinStorage => row.WithinStorageFreed,
        InventoryOptimizationRule.AcrossStorage => row.AcrossStorageFreed,
        InventoryOptimizationRule.SmallStacks => row.SmallStackCount,
        InventoryOptimizationRule.RecipeSpecificMaterial => row.RecipeUse?.PotentialOutputQuantity ?? 0,
        InventoryOptimizationRule.NpcPurchasable => -(row.Npc.BuyPrice ?? long.MaxValue),
        InventoryOptimizationRule.NpcSale => row.NpcSaleValue ?? 0,
        InventoryOptimizationRule.All => row.Scenario == OrganizationScenario.Lossless
            ? row.TotalFreed : row.Evidence?.AdditionalFreed ?? -1,
        _ => 0,
    };
    private static InventoryConsolidationSuggestion BuildConsolidationSuggestion(
        (InventoryStorageKey Storage, StorageLocation Location)[] holdings, IReadOnlyList<StorageUsage> usage,
        long quantity, int? stackLimit, bool stackKnown, InventoryOwnerOrder ownerOrder)
    {
        var hasUnknownLocations = usage.Any(x => x.Quality is DataQuality.Unknown or DataQuality.Unavailable || x.Unknown > 0);
        var hasHistoricalLocations = holdings.Any(x => x.Location.Quality == DataQuality.Stale);
        var knownStackCount = holdings.Length;
        if (!stackKnown || stackLimit is null or <= 0)
            return new(InventoryConsolidationStatus.UnknownStackData, null, 0, 0, 0, null,
                hasUnknownLocations, hasHistoricalLocations);
        if (stackLimit == 1)
            return new(InventoryConsolidationStatus.NotStackable, null, 0, 0, 0, null,
                hasUnknownLocations, hasHistoricalLocations);

        static int Required(long total, int size) => checked((int)(total / size + (total % size == 0 ? 0 : 1)));
        var finalStackCount = Required(quantity, stackLimit.Value);
        var potentialFreed = Math.Max(0, knownStackCount - finalStackCount);
        var itemSlotsByStorage = holdings.GroupBy(x => x.Storage)
            .ToDictionary(x => x.Key, x => x.Count());
        var itemQuantityByStorage = holdings.GroupBy(x => x.Storage)
            .ToDictionary(x => x.Key, x => x.Aggregate(0L, (sum, row) => checked(sum + row.Location.Quantity)));
        var destinations = usage.Where(x => (x.Quality is DataQuality.Fresh or DataQuality.Stale) && x.Unknown == 0)
            .Select(x =>
            {
                var existingStacks = itemSlotsByStorage.GetValueOrDefault(x.Storage);
                var required = Math.Max(0, finalStackCount - existingStacks);
                var shortage = Math.Max(0, required - x.Empty);
                return (Usage: x, ExistingQuantity: itemQuantityByStorage.GetValueOrDefault(x.Storage),
                    Required: required, Shortage: shortage);
            })
            .OrderBy(x => x.Shortage)
            .ThenBy(x => x.Usage.Quality == DataQuality.Fresh ? 0 : 1)
            .ThenByDescending(x => x.ExistingQuantity)
            .ThenBy(x => x.Required)
            .ThenBy(x => InventoryOwnerOrder.SourceRank(x.Usage.Storage.Source))
            .ThenBy(x => x.Usage.Storage.Source == "retainer" ? ownerOrder.RetainerRank(x.Usage.Storage.Owner) : 0)
            .ThenBy(x => x.Usage.Storage.Owner)
            .ThenBy(x => x.Usage.Storage.Extra)
            .ToArray();

        if (destinations.Length == 0)
            return new(InventoryConsolidationStatus.NoKnownDestination, null, potentialFreed, 0, 0, null,
                hasUnknownLocations, hasHistoricalLocations);

        var target = destinations[0];
        return new(target.Shortage > 0 ? InventoryConsolidationStatus.SpaceShortage
                : target.Usage.Quality != DataQuality.Fresh || holdings.Any(x => x.Location.Quality != DataQuality.Fresh)
                    ? InventoryConsolidationStatus.VerifyInventory : InventoryConsolidationStatus.Ready,
            target.Usage.Storage, potentialFreed, target.Required, target.Usage.Empty, target.Usage.Quality,
            hasUnknownLocations, hasHistoricalLocations || target.Usage.Quality == DataQuality.Stale);
    }
    private static InventoryRecipeUse? FindSingleRecipeUse(uint itemId, long quantity,
        IReadOnlyDictionary<uint, CatalogItem> facts, ItemKnowledgeIndex? knowledge, CancellationToken token)
    {
        if (knowledge is null)
            return null;
        var recipes = knowledge.Uses(itemId).GroupBy(x => x.Id).Take(2).ToArray();
        if (recipes.Length != 1)
            return null;
        token.ThrowIfCancellationRequested();
        var recipe = recipes[0].First();
        var ingredientQuantity = recipe.Ingredients.Where(x => x.ItemId == itemId)
            .Aggregate(0L, (sum, ingredient) => checked(sum + ingredient.Quantity));
        if (ingredientQuantity <= 0 || quantity < ingredientQuantity || !facts.TryGetValue(recipe.OutputId, out var output))
            return null;
        var crafts = quantity / ingredientQuantity;
        return new(recipe.Id, recipe.OutputId, output.Name, recipe.Job, recipe.Level, ingredientQuantity,
            recipe.Yield, checked(crafts * recipe.Yield));
    }
    // 本机 ItemUICategory：食材、石材、金属、木材、布料、皮革、骨材、炼金原料。
    // 不按本地化名称猜分类；外观、染料、活动杂货、独占物品和柜内资格均不在范围内。
    private static bool IsOrdinaryMaterial(CatalogItem item, ItemKnowledgeIndex? knowledge)
        => item.NativeCategory?.Id is 45 or >= 48 and <= 54
            && item.StackSize > 1 && item.Cabinet is { RowId: null }
            && item.Facts is { Tradable: true, Unique: false, Equippable: false, Equipment: null }
            && knowledge?.AchievementRewardDataAvailable == true && knowledge.AchievementRewards(item.Id).Count == 0;

    // 仅核对过的素材商直连 GilShop 对。报酬管理人、失物管理人和未审计入口不参与估价。
    // 身份匹配不是无条件购买证明，仍须单独核对入口、状态、品质、货币及批次。
    private static bool MaterialShop(ItemVendorOffer offer) => offer.Kind == VendorKind.Gil
        && (offer.NpcId, offer.ShopId) is
            (1005633 or 1005640 or 1005647 or 1019101 or 1039487, 262422)
            or (1017188, 262638 or 262929 or 263034)
            or (1019333, 262865) or (1022232, 262902 or 263035)
            or (1027874, 262998) or (1058535, 262902);

    // 逐条比较能独立补足缺口的报价，不组合不同入口；商店每批件数与背包堆叠上限无关。
    private static Reacquisition? ReplacementFor(ItemKey item, long amount, ItemKnowledgeIndex? index)
    {
        if (index?.VendorDataAvailable != true || amount <= 0)
            return null;
        Reacquisition? best = null;
        foreach (var offer in index.Vendors(item.ItemId))
        {
            if (offer.Conditional || !MaterialShop(offer) || offer.Receives.Count != 1
                || offer.Receives[0].Item != item || offer.Costs.Count != 1
                || offer.Costs[0] is not { ItemId: 1, IsHQ: false, Resolved: true, Quantity: > 0 } cost)
                continue;
            var units = offer.Receives[0].Quantity;
            if (units <= 0)
                continue;
            var batches = 1 + (amount - 1) / units;
            if (batches > long.MaxValue / cost.Quantity)
                continue;
            var total = batches * cost.Quantity;
            if (best == null || total < best.Cost)
                best = new(offer.Npc, offer.Shop, amount, batches, units, cost.Quantity, total);
        }
        return best;
    }

    private static NpcInventoryReference NpcReference(CatalogItem fact, ItemKey key, ItemKnowledgeIndex? knowledge)
    {
        long? buy = null, conditional = null;
        if (!key.IsHQ && knowledge?.VendorDataAvailable == true)
            foreach (var offer in knowledge.Vendors(key.ItemId))
            {
                if (!MaterialShop(offer) || offer.Receives.Count != 1 || offer.Receives[0] != new VendorReceive(key, 1)
                    || offer.Costs.Count != 1 || offer.Costs[0] is not { ItemId: 1, IsHQ: false, Resolved: true, Quantity: > 0 } cost)
                    continue;
                if (offer.Conditional)
                    conditional = Math.Min(conditional ?? long.MaxValue, cost.Quantity);
                else
                    buy = Math.Min(buy ?? long.MaxValue, cost.Quantity);
            }
        return new(fact.NpcBuyPrice, fact.NpcSellPrice, buy, conditional, knowledge?.VendorDataAvailable == true);
    }
}
