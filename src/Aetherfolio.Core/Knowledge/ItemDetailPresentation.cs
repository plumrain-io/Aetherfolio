namespace Aetherfolio.Core;

/// <summary>“无记录”仅指已读取的索引范围，不声称游戏内没有其他途径。</summary>
public enum ItemRelationState
{
    NotLoaded, Loading, Present, NoRecordInCoverage, Partial, Unavailable, NotApplicable, Unsupported
}

public readonly record struct ItemRelationEvidence(ItemRelationState State, int Count = 0)
{
    public bool HasEvidence => Count > 0;

    public static ItemRelationEvidence From(int count, bool available)
        => new(available ? count > 0 ? ItemRelationState.Present : ItemRelationState.NoRecordInCoverage
            : count > 0 ? ItemRelationState.Partial : ItemRelationState.Unavailable, count);
}

public sealed record AchievementItemReward(uint AchievementId, uint ItemId);
public enum EquipmentMetricKind
{
    PhysicalDamage, MagicalDamage, DelaySeconds, PhysicalDefense, MagicalDefense, BlockRate, BlockStrength
}
public sealed record EquipmentMetric(EquipmentMetricKind Kind, decimal Value);

/// <summary>Gil is the native system Item 1; it is a balance, not a bag slot. Other items keep their normal semantics.</summary>
public static class ItemDetailApplicability
{
    public const uint GilItemId = 1;
    public static bool IsBalance(uint itemId) => itemId == GilItemId;
}

/// <summary>只投影该物品的静态关系和属性，不带页面导航、角色完成状态或 ImGui。</summary>
public sealed record ItemDetailPresentation(
    ItemKey Item,
    IReadOnlyList<ItemRecipeInfo> RecipeSources,
    IReadOnlyList<ItemRecipeInfo> RecipeUses,
    IReadOnlyList<ItemVendorOffer> Purchases,
    IReadOnlyList<ItemVendorOffer> ExchangeUses,
    IReadOnlyList<EquipmentMetric> EquipmentMetrics,
    ItemRelationEvidence CraftingSource,
    ItemRelationEvidence CraftingUse,
    ItemRelationEvidence Purchase,
    ItemRelationEvidence ExchangeUse,
    ItemRelationEvidence AchievementReward,
    ItemRelationEvidence CollectableReward,
    ItemRelationEvidence Gathering,
    ItemRelationEvidence Fishing,
    ItemRelationEvidence Venture)
{
    public IReadOnlyList<uint> ModelMatches { get; init; } = [];
    public ItemRelationEvidence ModelRelation
    {
        get; init;
    }
    // 客户端没有通用的“道具被成就消耗”关系；不把奖励关系反向使用。
    public ItemRelationEvidence AchievementUse => new(ItemRelationState.Unsupported);
    public bool HasVendorSources => Purchase.HasEvidence || CollectableReward.HasEvidence;
    public bool HasRecipes => CraftingSource.HasEvidence || CraftingUse.HasEvidence;
    public static bool HasVendorSource(ItemKey item, ItemKnowledgeIndex? index)
        => index is not null && (index.Vendors(item.ItemId).Any(x => x.Receives.Any(y => y.Item == item))
            || !item.IsHQ && index.CollectableRewards(item.ItemId).Count > 0);

    public static ItemDetailPresentation Build(ItemKey item, ItemDefinition? definition, ItemKnowledgeIndex? index,
        bool loading = false, bool failed = false)
    {
        var balance = ItemDetailApplicability.IsBalance(item.ItemId);
        var recipes = balance ? [] : index?.Sources(item.ItemId).Where(x => !item.IsHQ || x.CanHq).ToArray() ?? [];
        var uses = balance ? [] : index?.Uses(item.ItemId) ?? [];
        // 已确认的部分数据永远保留，不因另一来源失败丢弃。
        var purchases = balance ? [] : index?.Vendors(item.ItemId).Where(x => x.Receives.Any(y => y.Item == item)).ToArray() ?? [];
        // A universal balance has no useful default relationship browser. For other items
        // retain the count, but only materialize a small preview instead of thousands of offers.
        var exchangeCount = 0;
        var exchanges = new List<ItemVendorOffer>();
        if (!ItemDetailApplicability.IsBalance(item.ItemId) && index is not null)
            foreach (var offer in index.Exchanges(item.ItemId))
                if (offer.Costs.Any(y => y.Resolved && y.ItemId == item.ItemId && y.IsHQ == item.IsHQ))
                {
                    exchangeCount++;
                    if (exchanges.Count < 48)
                        exchanges.Add(offer);
                }
        ItemRelationEvidence Relation(int count, bool available = true) => balance ? new(ItemRelationState.NotApplicable) : index is null
            ? new(failed ? ItemRelationState.Unavailable : loading ? ItemRelationState.Loading : ItemRelationState.NotLoaded)
            : ItemRelationEvidence.From(count, available);
        return new(item, Array.AsReadOnly(recipes), uses, Array.AsReadOnly(purchases), exchanges.AsReadOnly(),
            Metrics(definition?.Equipment), Relation(recipes.Length), Relation(uses.Count),
            Relation(purchases.Length, index?.VendorDataAvailable ?? false),
            Relation(exchangeCount, index?.VendorDataAvailable ?? false),
            item.IsHQ ? new(ItemRelationState.NotApplicable)
                : Relation(index?.AchievementRewards(item.ItemId).Count ?? 0, index?.AchievementRewardDataAvailable ?? false),
            item.IsHQ ? new(ItemRelationState.NotApplicable)
                : Relation(index?.CollectableRewards(item.ItemId).Count ?? 0, index?.CollectableRewardDataAvailable ?? false),
            Relation(index?.Gathering(item.ItemId).Count ?? 0, index?.GatheringDataAvailable ?? false),
            Relation(Math.Max(index?.Fishing(item.ItemId).Count ?? 0, index?.FishAcquisitions(item.ItemId).Count ?? 0),
                index?.FishAcquisitionDataAvailable == true || index?.FishingDataAvailable == true),
            Relation(index?.Ventures(item.ItemId).Count ?? 0, index?.VentureDataAvailable ?? false))
        {
            ModelMatches = Array.AsReadOnly(index?.Models?.Read(item.ItemId).Where(x => x != item.ItemId).ToArray() ?? []),
            ModelRelation = Relation(Math.Max(0, (index?.Models?.Read(item.ItemId).Count ?? 0) - 1), index?.Models is not null)
        };
    }

    public static IReadOnlyList<EquipmentMetric> Metrics(ItemEquipmentDetails? equipment)
    {
        if (equipment is null)
            return [];
        var metrics = new List<EquipmentMetric>();
        // 部位是适用性依据；工具没有战斗伤害/间隔，不因手持就成为武器。
        var hand = equipment.Slots.Contains(ItemEquipmentSlot.MainHand) || equipment.Slots.Contains(ItemEquipmentSlot.OffHand);
        var nonCombatTool = equipment.JobRestriction is { IsComplete: true, Jobs.Count: > 0 } jobs
            && jobs.Jobs.All(x => x.ClassJobId is >= 8 and <= 18);
        if (hand && !nonCombatTool && equipment.DelayMilliseconds > 0)
        {
            metrics.Add(new(EquipmentMetricKind.PhysicalDamage, equipment.PhysicalDamage));
            metrics.Add(new(EquipmentMetricKind.MagicalDamage, equipment.MagicalDamage));
            metrics.Add(new(EquipmentMetricKind.DelaySeconds, equipment.DelayMilliseconds / 1000m));
        }
        if (equipment.Slots.Any(x => x is ItemEquipmentSlot.Head or ItemEquipmentSlot.Body or ItemEquipmentSlot.Hands
            or ItemEquipmentSlot.Waist or ItemEquipmentSlot.Legs or ItemEquipmentSlot.Feet))
        {
            metrics.Add(new(EquipmentMetricKind.PhysicalDefense, equipment.PhysicalDefense));
            metrics.Add(new(EquipmentMetricKind.MagicalDefense, equipment.MagicalDefense));
        }
        // 客户端盾牌有明确格挡数据，副手工具不能误作盾牌。
        if (equipment.Slots.Contains(ItemEquipmentSlot.OffHand) && (equipment.BlockRate > 0 || equipment.BlockStrength > 0))
        {
            metrics.Add(new(EquipmentMetricKind.BlockRate, equipment.BlockRate));
            metrics.Add(new(EquipmentMetricKind.BlockStrength, equipment.BlockStrength));
        }
        return metrics.AsReadOnly();
    }
}
