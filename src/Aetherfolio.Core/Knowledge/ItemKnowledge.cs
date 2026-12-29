namespace Aetherfolio.Core;

/// <summary>静态定义；不表示角色已解锁、实际可购买或拥有。</summary>
public sealed record ItemSearchFacts(int EquipLevel, uint ItemLevel, int Rarity, int DyeCount,
    bool Tradable, bool Unique, bool Equippable, bool Desynthesizable, string Jobs = "", string CraftJobs = "",
    ItemEquipmentSearchFacts? Equipment = null);
public enum ItemEquipmentSlot
{
    MainHand, OffHand, Head, Body, Hands, Waist, Legs, Feet, Ears, Neck, Wrists, LeftFinger, RightFinger, SoulCrystal
}
public enum ItemRace
{
    Hyur, Elezen, Lalafell, Miqote, Roegadyn, AuRa, Hrothgar, Viera
}
public enum ItemGender
{
    Male, Female
}
public sealed record ItemAttributeValue(uint Id, string Name, int Normal, int HighQuality);
public sealed record ItemEquipmentDetails(IReadOnlyList<ItemEquipmentSlot> Slots, ItemJobRestriction JobRestriction,
    IReadOnlyList<ItemRace> AllowedRaces, IReadOnlyList<ItemGender> AllowedGenders,
    string RepairMaterial, string DesynthesisJob, int MateriaSlots, bool AllowsAdvancedMelding,
    int PhysicalDamage, int MagicalDamage, int DelayMilliseconds, int PhysicalDefense, int MagicalDefense, int BlockRate, int BlockStrength,
    IReadOnlyList<ItemAttributeValue> Attributes);
public sealed record ItemDefinition(string Description, uint NpcBuyPrice, uint NpcSellPrice, uint StackSize, ItemSearchFacts Search,
    GameItemCategory? NativeCategory = null, ItemEquipmentDetails? Equipment = null,
    ItemConsumableDetails? Consumable = null, bool ConsumableDataAvailable = true, ItemEquipmentSeries? Series = null);
public sealed record ItemEquipmentSeries(uint Id, string Name);
public sealed record ItemIngredient(uint ItemId, long Quantity);
public sealed record ItemRecipeInfo(uint Id, uint OutputId, long Yield, string Job, int Level,
    IReadOnlyList<ItemIngredient> Ingredients, bool CanHq = false, decimal Patch = 0);

public sealed record UsagePath(ItemRecipeInfo Recipe, IReadOnlyList<uint> Items);
public sealed record ItemUsageSummary(int DirectCount, int IndirectCount, int? HighestLevel,
    bool HasCycle, bool Truncated, bool DataAvailable)
{
    public bool MultiplePaths
    {
        get; init;
    }
    public IReadOnlyList<UsagePath> Examples { get; init; } = [];
    public static ItemUsageSummary Unknown { get; } = new(0, 0, null, false, false, false);
}
public enum VendorKind
{
    Gil, Exchange, CompanySeals, CompanyCredits
}
public sealed record VendorCost(uint? ItemId, long Quantity, string Currency, bool Resolved = true)
{
    public bool IsHQ
    {
        get; init;
    }
}
public sealed record VendorReceive(ItemKey Item, long Quantity);
public sealed record GameMapLocation(uint TerritoryId, uint MapId, float X, float Y, float Z, string Place,
    bool IsReference = false);
// 静态表引用，不表达多个任务之间的AND/OR关系，也不表示当前角色已满足条件。
public enum VendorConditionKind
{
    ShopQuest, ItemQuest, Achievement, DutyUnlock, DutyCompletion,
    GrandCompany, GrandCompanyRank, FreeCompanyRank, EntryQuest, State, Festival, ClassJobCategory
}
public sealed record VendorConditionReference(VendorConditionKind Kind, uint Id, string Name);
public sealed record VendorEntryPath(IReadOnlyList<VendorConditionReference> Requirements)
{
    public const int MaximumRequirements = 4;
}
// 各路径彼此独立；空路径只表示没有明确任务字段，不能据此推断脚本无条件。
public sealed record VendorEntryRoutes(IReadOnlyList<VendorEntryPath> Paths, bool Incomplete = false)
{
    public const int MaximumPaths = 8;
    public static VendorEntryRoutes Empty { get; } = new([]);
}
public sealed record ItemVendorOffer(uint NpcId, string Npc, uint ShopId, string Shop, VendorKind Kind,
    IReadOnlyList<VendorReceive> Receives, IReadOnlyList<VendorCost> Costs,
    IReadOnlyList<GameMapLocation> Locations, bool Conditional)
{
    // 每条来源最多八项已核实的静态引用；节庆/脚本仍保留资格未知，不保留Lumina行。
    public const int MaximumConditions = 8;
    public IReadOnlyList<VendorConditionReference> Conditions { get; init; } = [];
    public VendorEntryRoutes EntryRoutes { get; init; } = VendorEntryRoutes.Empty;
}

public enum GatheringLocationKind
{
    Unknown, Node, AreaReference, CommunityNodeReference
}
public readonly record struct GatheringMapKey(uint TerritoryId, uint MapId = 0);

// 地区/地图事实独立于坐标；MapId为0表示尚未确认具体地图或楼层。
public sealed record GatheringArea(uint TerritoryId, string Region, string Territory,
    uint MapId = 0, string Map = "", string SubArea = "")
{
    public GatheringMapKey Key => new(TerritoryId, MapId);
    public string Detail => SubArea.Length > 0 ? SubArea : Map != Territory ? Map : "";
    public string DisplayName => Detail.Length == 0 ? Territory : Territory + " › " + Detail;
    public string Hierarchy => Region.Length == 0 ? DisplayName : Region + " › " + DisplayName;
}

public sealed record ItemGatheringSource(uint ItemId, uint GatheringItemId, uint GatheringPointId,
    uint GatheringPointBaseId, string Node, string GatheringType, int NodeLevel, int? ItemLevel, int? PerceptionRequired,
    byte Stars, bool Hidden, bool Spearfishing, GameMapLocation? Location, GatheringLocationKind LocationKind, GatheringSchedule Schedule)
{
    public bool IsSpecialContentSource
    {
        get; init;
    }
    public uint GatheringTypeId
    {
        get; init;
    }
    public GatheringArea? Area
    {
        get; init;
    }
}
// 钓场X/Z的坐标系未核验，不构造地图坐标；静态条目不代表天气、时间、鱼饵或角色资格。
public sealed record ItemFishingSource(uint ItemId, uint SpotId, string Spot, uint TerritoryId, string Region, int Level);
[Flags]
public enum ItemFishingMethod
{
    None = 0, Rod = 1, Spear = 2
}
public sealed record ItemFishingAcquisition(uint ItemId, ItemFishingMethod Method, uint NativeId);
public sealed record ItemCollectableUse(uint ItemId, uint ShopId, string Shop, string Group,
    int MinLevel, int MaxLevel, int LowCollectability, int MidCollectability, int HighCollectability,
    uint RequiredQuestId, string RequiredQuest, uint ShopQuestId, string ShopQuest,
    ItemCollectableReward? Reward = null, IReadOnlyList<ItemCollectableVendor>? Vendors = null)
{
    // 游戏表以0保留未定义的末尾档位；不能把0作为实际要求，也不能填补中间缺档。
    public static bool ValidThresholds(int low, int mid, int high)
        => low > 0 && mid >= 0 && high >= 0
            && (mid == 0 ? high == 0 : mid >= low && (high == 0 || high >= mid));
}
public sealed record ItemCollectableVendor(uint NpcId, string Npc, IReadOnlyList<GameMapLocation> Locations)
{
    public VendorEntryRoutes EntryRoutes { get; init; } = VendorEntryRoutes.Empty;
}

/// <summary>反向关系索引仅接收静态托管数据；缺少记录不能证明没有其他来源或用途。</summary>
public sealed class ItemKnowledgeIndex
{
    private readonly IReadOnlyDictionary<uint, IReadOnlyList<ItemFishingAcquisition>> fishAcquisitions;
    public bool FishAcquisitionDataAvailable
    {
        get;
    }
    public IReadOnlyList<ItemFishingAcquisition> FishAcquisitions(uint id) => fishAcquisitions.GetValueOrDefault(id) ?? [];
    public ItemFishingMethod FishMethods(uint id) => FishAcquisitions(id).Aggregate(ItemFishingMethod.None, (a, x) => a | x.Method);
    private readonly ItemPatchCatalog? itemPatches;
    private readonly Dictionary<uint, IReadOnlyList<AchievementItemReward>> achievementRewards;
    public bool AchievementRewardDataAvailable
    {
        get;
    }
    public ItemModelIndex? Models
    {
        get;
    }
    public IReadOnlyList<AchievementItemReward> AchievementRewards(uint id) => achievementRewards.GetValueOrDefault(id) ?? [];
    public ItemPatchVersion? IntroductionPatch(uint itemId) => itemPatches?.Read(itemId);
    private readonly Dictionary<uint, IReadOnlyList<ItemRecipeInfo>> sources;
    private readonly Dictionary<uint, IReadOnlyList<ItemRecipeInfo>> uses;
    private readonly Dictionary<uint, IReadOnlyList<(uint OutputId, decimal Patch)>> ingredientUses;
    private readonly Dictionary<uint, decimal?> ingredientPatchCache = [];
    private readonly Dictionary<uint, IReadOnlyList<ItemVendorOffer>> vendors;
    private readonly Dictionary<uint, IReadOnlyList<ItemVendorOffer>> exchanges;
    private readonly Dictionary<uint, IReadOnlyList<ItemGatheringSource>> gatheringSources;
    private readonly IReadOnlyList<ItemGatheringSource> allGatheringSources;
    private readonly Dictionary<uint, IReadOnlyList<ItemFishingSource>> fishingSources;
    private readonly Dictionary<uint, IReadOnlyList<ItemCollectableUse>> collectableUses;
    private readonly Dictionary<uint, IReadOnlyList<ItemCollectableUse>> collectableRewardSources;
    private readonly Dictionary<uint, IReadOnlyList<ItemVentureSource>> ventureSources;
    public bool VentureDataAvailable
    {
        get;
    }
    public int VentureSourceCount
    {
        get;
    }
    public int RecipeCount
    {
        get;
    }
    public int OfferCount
    {
        get;
    }
    public int GatheringSourceCount
    {
        get;
    }
    public bool VendorDataAvailable
    {
        get;
    }
    public bool GatheringDataAvailable
    {
        get;
    }
    public bool FishingDataAvailable
    {
        get;
    }
    public bool CollectableDataAvailable
    {
        get;
    }
    public bool CollectableRewardDataAvailable
    {
        get;
    }
    public int FishingSourceCount
    {
        get;
    }
    public int CollectableUseCount
    {
        get;
    }
    public ItemKnowledgeIndex(IEnumerable<ItemRecipeInfo> recipes, IEnumerable<ItemVendorOffer> offers,
        bool vendorDataAvailable = true, IEnumerable<ItemGatheringSource>? gathering = null, bool gatheringDataAvailable = true,
        IEnumerable<ItemFishingSource>? fishing = null, bool fishingDataAvailable = true,
        IEnumerable<ItemCollectableUse>? collectables = null, bool collectableDataAvailable = true,
        IEnumerable<ItemVentureSource>? ventures = null, bool ventureDataAvailable = true,
        ItemPatchCatalog? itemPatches = null, IEnumerable<AchievementItemReward>? achievementRewards = null,
        ItemModelIndex? models = null, IEnumerable<ItemFishingAcquisition>? fishAcquisitions = null)
    {
        var acquisitions = fishAcquisitions?.Distinct().ToArray();
        if (acquisitions?.Any(x => x.ItemId == 0 || x.NativeId == 0 || x.Method is not (ItemFishingMethod.Rod or ItemFishingMethod.Spear)) == true)
            throw new InvalidDataException("Invalid fish acquisition relationship.");
        this.fishAcquisitions = Group((acquisitions ?? []).Select(x => (x.ItemId, x)));
        FishAcquisitionDataAvailable = acquisitions is not null;
        this.itemPatches = itemPatches;
        Models = models;
        var rewards = achievementRewards?.ToArray();
        if (rewards?.Any(x => x.AchievementId == 0 || x.ItemId == 0) == true)
            throw new InvalidDataException("Invalid achievement reward relationship.");
        this.achievementRewards = Group((rewards ?? []).Distinct().Select(x => (x.ItemId, x)));
        AchievementRewardDataAvailable = rewards is not null;
        var frozenRecipes = recipes.Select(x => x with { Ingredients = Array.AsReadOnly(x.Ingredients.ToArray()) }).ToArray();
        if (frozenRecipes.Any(x => x.Id == 0 || x.OutputId == 0 || x.Yield <= 0 || x.Ingredients.Any(y => y.ItemId == 0 || y.Quantity <= 0)))
            throw new InvalidDataException("Invalid recipe relationship.");
        // 同一NPC/商店的全部条目共享入口快照；只冻结一次，避免每件商品复制路径。
        var entryRoutes = new Dictionary<VendorEntryRoutes, VendorEntryRoutes>(ReferenceEqualityComparer.Instance);
        VendorEntryRoutes FreezeRoutes(VendorEntryRoutes routes)
        {
            if (entryRoutes.TryGetValue(routes, out var frozen))
                return frozen;
            if (routes.Paths.Count > VendorEntryRoutes.MaximumPaths || routes.Paths.Any(path =>
                path.Requirements.Count > VendorEntryPath.MaximumRequirements || path.Requirements.Any(q =>
                    q.Kind is not (VendorConditionKind.EntryQuest or VendorConditionKind.ClassJobCategory)
                        || q.Id == 0 || q.Name is null)))
                throw new InvalidDataException("Invalid vendor entry routes.");
            frozen = routes with
            {
                Paths = Array.AsReadOnly(routes.Paths.Select(path => path with
                {
                    Requirements = Array.AsReadOnly(path.Requirements.ToArray())
                }).ToArray())
            };
            entryRoutes.Add(routes, frozen);
            return frozen;
        }
        var frozenOffers = offers.Select(x => x with
        {
            Receives = Array.AsReadOnly(x.Receives.ToArray()),
            Costs = Array.AsReadOnly(x.Costs.ToArray()),
            Locations = Array.AsReadOnly(x.Locations.ToArray()),
            Conditions = x.Conditions.Count == 0 ? [] : Array.AsReadOnly(x.Conditions.ToArray()),
            EntryRoutes = FreezeRoutes(x.EntryRoutes),
            Conditional = x.Conditional || x.Conditions.Count != 0 || x.EntryRoutes.Incomplete
                || x.EntryRoutes.Paths.Any(path => path.Requirements.Count != 0)
        }).ToArray();
        if (frozenOffers.Any(x => x.NpcId == 0 || x.ShopId == 0 || x.Receives.Count == 0
            || x.Receives.Any(y => y.Item.ItemId == 0 || y.Quantity <= 0)
            || x.Costs.Any(y => y.Quantity < 0 || y.IsHQ && (!y.Resolved || y.ItemId is null or 0))
            || x.Conditions.Count > ItemVendorOffer.MaximumConditions
            || x.Conditions.Any(y => y.Id == 0 || !Enum.IsDefined(y.Kind) || y.Name is null)
            || x.Locations.Any(y => y.TerritoryId == 0 || y.MapId == 0 || !float.IsFinite(y.X) || !float.IsFinite(y.Y) || !float.IsFinite(y.Z)
                || Math.Abs(y.X) > 100000 || Math.Abs(y.Z) > 100000)))
            throw new InvalidDataException("Invalid vendor relationship.");
        var frozenGathering = (gathering ?? []).Distinct().ToArray();
        if (frozenGathering.Any(x => x.ItemId == 0 || x.GatheringItemId == 0 || x.GatheringPointId == 0
            || x.GatheringPointBaseId == 0 || x.NodeLevel < 0 || x.ItemLevel < 0 || x.PerceptionRequired < 0
            || x.Schedule is null || !Enum.IsDefined(x.LocationKind)
            || (x.LocationKind == GatheringLocationKind.Unknown) != (x.Location is null)
            || string.IsNullOrWhiteSpace(x.Node) || string.IsNullOrWhiteSpace(x.GatheringType)
            || x.Area is { } area && (area.TerritoryId == 0 || string.IsNullOrWhiteSpace(area.Territory)
                || area.Region is null || area.Map is null || area.SubArea is null
                || area.MapId == 0 && (area.Map.Length > 0 || area.SubArea.Length > 0)
                || x.Location is { } coordinates && (area.TerritoryId != coordinates.TerritoryId || area.MapId != coordinates.MapId))
            || x.Location is { } location && (location.TerritoryId == 0 || location.MapId == 0
                || !float.IsFinite(location.X) || !float.IsFinite(location.Y) || !float.IsFinite(location.Z)
                || Math.Abs(location.X) > 100000 || Math.Abs(location.Z) > 100000)))
            throw new InvalidDataException("Invalid gathering relationship.");
        var frozenFishing = (fishing ?? []).Distinct().ToArray();
        if (frozenFishing.Any(x => x.ItemId == 0 || x.SpotId == 0 || x.TerritoryId == 0 || x.Level < 0
            || string.IsNullOrWhiteSpace(x.Spot) || string.IsNullOrWhiteSpace(x.Region)))
            throw new InvalidDataException("Invalid fishing relationship.");
        var frozenCollectables = (collectables ?? []).Select(x => x with
        {
            Vendors = Array.AsReadOnly((x.Vendors ?? []).Select(v => v with
            {
                Locations = Array.AsReadOnly(v.Locations.ToArray()),
                EntryRoutes = FreezeRoutes(v.EntryRoutes)
            }).ToArray())
        }).Distinct().ToArray();
        if (frozenCollectables.Any(x => x.ItemId == 0 || x.ShopId == 0 || string.IsNullOrWhiteSpace(x.Shop)
            || x.MinLevel < 0 || x.MaxLevel < x.MinLevel
            || !ItemCollectableUse.ValidThresholds(x.LowCollectability, x.MidCollectability, x.HighCollectability)
            || x.Reward is { IsValid: false }
            || x.Vendors!.Any(v => v.NpcId == 0 || string.IsNullOrWhiteSpace(v.Npc)
                || v.Locations.Any(l => l.TerritoryId == 0 || l.MapId == 0 || !float.IsFinite(l.X)
                    || !float.IsFinite(l.Y) || !float.IsFinite(l.Z) || Math.Abs(l.X) > 100000 || Math.Abs(l.Z) > 100000))))
            throw new InvalidDataException("Invalid collectable relationship.");
        var frozenVentures = (ventures ?? []).Select(x => x with
        {
            QuantityTiers = Array.AsReadOnly(x.QuantityTiers.ToArray()),
            YieldTiers = Array.AsReadOnly(x.YieldTiers.ToArray()),
            ClassJobIds = Array.AsReadOnly(x.ClassJobIds.Distinct().Order().ToArray())
        }).ToArray();
        if (frozenVentures.Any(x => !x.IsValid))
            throw new InvalidDataException("Invalid venture relationship.");
        ventureSources = Group(frozenVentures.Select(x => (x.ItemId, x)));
        VentureDataAvailable = ventureDataAvailable;
        VentureSourceCount = frozenVentures.Length;
        sources = Group(frozenRecipes.Select(x => (x.OutputId, x)));
        uses = Group(frozenRecipes.SelectMany(x => x.Ingredients.Select(y => (y.ItemId, x))).Distinct());
        ingredientUses = frozenRecipes.SelectMany(x => x.Ingredients
                .Select(y => (y.ItemId, (x.OutputId, x.Patch))))
            .GroupBy(x => x.ItemId)
            .ToDictionary(x => x.Key, x => (IReadOnlyList<(uint OutputId, decimal Patch)>)
                Array.AsReadOnly(x.Select(y => y.Item2).Distinct().ToArray()));
        vendors = Group(frozenOffers.SelectMany(x => x.Receives.Select(y => (y.Item.ItemId, x))).Distinct());
        exchanges = Group(frozenOffers.SelectMany(x => x.Costs.Where(y => y.Resolved && y.ItemId > 0).Select(y => (y.ItemId!.Value, x))).Distinct());
        gatheringSources = Group(frozenGathering.Select(x => (x.ItemId, x)));
        allGatheringSources = Array.AsReadOnly(frozenGathering);
        fishingSources = Group(frozenFishing.Select(x => (x.ItemId, x)));
        collectableUses = Group(frozenCollectables.Select(x => (x.ItemId, x)));
        // 只额外索引现有不可变关系的引用，不复制名称、档位或奖励定义。
        collectableRewardSources = Group(frozenCollectables.Where(x => x.Reward?.ItemId is not null)
            .Select(x => (x.Reward!.ItemId!.Value, x)));
        RecipeCount = frozenRecipes.Length;
        OfferCount = frozenOffers.Length;
        VendorDataAvailable = vendorDataAvailable;
        GatheringSourceCount = frozenGathering.Length;
        GatheringDataAvailable = gatheringDataAvailable;
        FishingSourceCount = frozenFishing.Length;
        FishingDataAvailable = fishingDataAvailable;
        CollectableUseCount = frozenCollectables.Length;
        CollectableDataAvailable = collectableDataAvailable;
        CollectableRewardDataAvailable = collectableDataAvailable && frozenCollectables.All(x => x.Reward?.ItemId is not null);
    }
    private static Dictionary<uint, IReadOnlyList<T>> Group<T>(IEnumerable<(uint Id, T Value)> values)
        => values.GroupBy(x => x.Id).ToDictionary(x => x.Key, x => (IReadOnlyList<T>)Array.AsReadOnly(x.Select(y => y.Value).ToArray()));
    public IReadOnlyList<ItemRecipeInfo> Sources(uint id) => sources.GetValueOrDefault(id) ?? [];
    public IReadOnlyList<ItemRecipeInfo> Uses(uint id) => uses.GetValueOrDefault(id) ?? [];

    // 每个静态索引独立持有；不缓存角色进度，也不缓存取消中的半份结果。
    private readonly BoundedCache<uint, ItemUsageSummary> summaries = new(2048);
    public ItemUsageSummary Usage(uint id, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (id == 0 || RecipeCount == 0)
            return ItemUsageSummary.Unknown;
        return summaries.GetOrAdd(id, key => Traverse(key, token))!;
    }

    private ItemUsageSummary Traverse(uint id, CancellationToken token)
    {
        const int maxDepth = 32, maxEdges = 4096;
        var recipes = new HashSet<uint>();
        var parent = new Dictionary<uint, uint> { [id] = 0 };
        var queue = new Queue<(uint Item, int Depth)>();
        var graph = new Dictionary<uint, List<uint>>();
        var examples = new List<(ItemRecipeInfo Recipe, uint Input)>();
        queue.Enqueue((id, 0));
        var direct = 0;
        var inspected = 0;
        var multiple = false;
        var truncated = false;
        int? highest = null;
        // 广度优先，直接用途先占用配方身份；多个输入汇合不等于存在环。
        while (queue.TryDequeue(out var node))
        {
            token.ThrowIfCancellationRequested();
            var edges = Uses(node.Item);
            if (node.Depth >= maxDepth)
            {
                truncated |= edges.Count != 0;
                continue;
            }
            foreach (var recipe in edges)
            {
                if (++inspected > maxEdges)
                {
                    truncated = true;
                    break;
                }
                if (!graph.TryGetValue(node.Item, out var outputs))
                    graph[node.Item] = outputs = [];
                outputs.Add(recipe.OutputId);
                if (parent.TryAdd(recipe.OutputId, node.Item))
                    queue.Enqueue((recipe.OutputId, node.Depth + 1));
                else
                    multiple = true;
                if (!recipes.Add(recipe.Id))
                    continue;
                if (node.Depth == 0)
                    direct++;
                if (recipe.Level > 0)
                    highest = Math.Max(highest ?? 0, recipe.Level);
                examples.Add((recipe, node.Item));
            }
            if (inspected > maxEdges)
                break;
        }

        // 在已观察的子图按入度消去无环节点，不递归，不把菱形误判为循环。
        var incoming = parent.Keys.ToDictionary(key => key, _ => 0);
        foreach (var outputs in graph.Values)
            foreach (var item in outputs)
                incoming[item]++;
        var roots = new Queue<uint>(incoming.Keys.Where(x => incoming[x] == 0));
        var removed = 0;
        while (roots.TryDequeue(out var item))
        {
            token.ThrowIfCancellationRequested();
            removed++;
            if (graph.TryGetValue(item, out var outputs))
                foreach (var output in outputs)
                    if (--incoming[output] == 0)
                        roots.Enqueue(output);
        }

        var paths = new List<UsagePath>();
        foreach (var (recipe, input) in examples.OrderByDescending(x => x.Recipe.Level).ThenBy(x => x.Recipe.Id).Take(4))
        {
            var path = new List<uint> { recipe.OutputId };
            for (var current = input; current != 0; current = parent[current])
                path.Add(current);
            path.Reverse();
            paths.Add(new(recipe, path.AsReadOnly()));
        }
        return new(direct, recipes.Count - direct, highest, removed != incoming.Count, truncated, true)
        {
            MultiplePaths = multiple,
            Examples = paths.AsReadOnly()
        };
    }

    /// <summary>返回该物品沿配方依赖树被使用到的最高已知配方版本；没有已知版本时保持未知。</summary>
    public decimal? IngredientPatch(uint id)
    {
        if (id == 0)
            return null;
        if (ingredientPatchCache.TryGetValue(id, out var cached))
            return cached;
        var visiting = new HashSet<uint>();
        var visited = 0;
        decimal? result = Read(id, 0);
        ingredientPatchCache[id] = result;
        return result;

        decimal? Read(uint itemId, int depth)
        {
            if (depth > 128 || visited++ >= 4096 || !visiting.Add(itemId))
                return null;
            decimal? highest = null;
            foreach (var use in ingredientUses.GetValueOrDefault(itemId) ?? [])
            {
                if (use.Patch > 0)
                    highest = !highest.HasValue || use.Patch > highest ? use.Patch : highest;
                var nested = Read(use.OutputId, depth + 1);
                if (nested.HasValue)
                    highest = !highest.HasValue || nested > highest ? nested : highest;
            }
            visiting.Remove(itemId);
            return highest;
        }
    }
    public IReadOnlyList<ItemVendorOffer> Vendors(uint id) => vendors.GetValueOrDefault(id) ?? [];
    public IReadOnlyList<ItemVendorOffer> Exchanges(uint id) => exchanges.GetValueOrDefault(id) ?? [];
    public IReadOnlyList<ItemGatheringSource> Gathering(uint id) => gatheringSources.GetValueOrDefault(id) ?? [];
    public IReadOnlyList<ItemGatheringSource> AllGatheringSources => allGatheringSources;
    public IReadOnlyList<ItemFishingSource> Fishing(uint id) => fishingSources.GetValueOrDefault(id) ?? [];
    public IReadOnlyList<ItemVentureSource> Ventures(uint id) => ventureSources.GetValueOrDefault(id) ?? [];
    public IEnumerable<ItemVentureSource> VentureTasks => ventureSources.Values.SelectMany(x => x);
    public IReadOnlyList<ItemVentureSource> VentureTasksFor(RetainerProfession? profession)
        => RetainerVentureCatalog.ForRetainer(VentureTasks, profession);
    public IReadOnlyList<ItemCollectableUse> Collectables(uint id) => collectableUses.GetValueOrDefault(id) ?? [];
    public IReadOnlyList<ItemCollectableUse> CollectableRewards(uint id) => collectableRewardSources.GetValueOrDefault(id) ?? [];
}
