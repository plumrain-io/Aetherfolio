namespace Aetherfolio.Core;

/// <summary>静态来源的业务分类；只表示当前索引中的证据，不表示角色已满足条件。</summary>
[Flags]
public enum MaterialSourceKind
{
    None = 0,
    Vendor = 1,
    Recipe = 2,
    Gathering = 4,
    Fishing = 8,
    Venture = 16,
    Collectable = 32,
}

public sealed record MaterialSourceSummary(
    MaterialSourceKind Known,
    MaterialSourceKind Unavailable,
    MaterialSourceKind OtherQuality)
{
    public bool HasKnownSource => Known != MaterialSourceKind.None;
    public bool HasUnavailableSource => Unavailable != MaterialSourceKind.None;
    public bool HasOtherQualitySource => OtherQuality != MaterialSourceKind.None;
    public bool HasNoRecord => !HasKnownSource && !HasUnavailableSource && !HasOtherQualitySource;
}

/// <summary>仅汇总静态表有记录的材料候选；没有命中不能证明游戏内不存在来源。</summary>
public sealed record MaterialSourceCandidates(
    IReadOnlyList<ItemVendorOffer> VendorOffers,
    IReadOnlyList<ItemVendorOffer> OtherQualityVendorOffers,
    IReadOnlyList<ItemRecipeInfo> RecipeSources,
    IReadOnlyList<ItemRecipeInfo> OtherQualityRecipeSources,
    IReadOnlyList<ItemGatheringSource> GatheringSources,
    IReadOnlyList<ItemFishingSource> FishingSources,
    IReadOnlyList<ItemVentureSource> VentureSources,
    IReadOnlyList<ItemCollectableUse> CollectableSources,
    bool VendorDataAvailable,
    bool GatheringDataAvailable,
    bool FishingDataAvailable,
    bool VentureDataAvailable,
    bool CollectableDataAvailable)
{
    public bool HasEvidence => VendorOffers.Count > 0 || OtherQualityVendorOffers.Count > 0
        || RecipeSources.Count > 0 || OtherQualityRecipeSources.Count > 0
        || GatheringSources.Count > 0 || FishingSources.Count > 0 || VentureSources.Count > 0 || CollectableSources.Count > 0;
}

public static class MaterialSourceResolver
{
    public static MaterialSourceCandidates Resolve(ItemKey item, ItemKnowledgeIndex? knowledge)
    {
        if (item.ItemId == 0)
            throw new ArgumentOutOfRangeException(nameof(item));
        if (knowledge is null)
            return new([], [], [], [], [], [], [], [], false, false, false, false, false);

        var vendorOffers = knowledge.Vendors(item.ItemId).Distinct().ToArray();
        var exactVendors = vendorOffers.Where(offer => offer.Receives.Any(receive => receive.Item == item)).ToArray();
        var otherQualityVendors = vendorOffers.Where(offer => offer.Receives.Any(receive =>
            receive.Item.ItemId == item.ItemId && receive.Item.IsHQ != item.IsHQ)).ToArray();
        var recipeSources = knowledge.Sources(item.ItemId).Where(recipe => !item.IsHQ || recipe.CanHq).ToArray();
        var otherQualityRecipes = item.IsHQ
            ? knowledge.Sources(item.ItemId).Where(recipe => !recipe.CanHq).ToArray()
            : [];

        return new(exactVendors, otherQualityVendors, recipeSources, otherQualityRecipes,
            knowledge.Gathering(item.ItemId).ToArray(), knowledge.Fishing(item.ItemId).ToArray(), knowledge.Ventures(item.ItemId).ToArray(),
            item.IsHQ ? [] : knowledge.CollectableRewards(item.ItemId).ToArray(),
            knowledge.VendorDataAvailable, knowledge.GatheringDataAvailable, knowledge.FishingDataAvailable, knowledge.VentureDataAvailable,
            knowledge.CollectableRewardDataAvailable);
    }

    public static MaterialSourceSummary Summarize(MaterialSourceCandidates sources)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var known = MaterialSourceKind.None;
        var unavailable = MaterialSourceKind.None;
        var otherQuality = MaterialSourceKind.None;
        Add(MaterialSourceKind.Vendor, sources.VendorDataAvailable, sources.VendorOffers.Count,
            sources.OtherQualityVendorOffers.Count);
        Add(MaterialSourceKind.Recipe, true, sources.RecipeSources.Count,
            sources.OtherQualityRecipeSources.Count);
        Add(MaterialSourceKind.Gathering, sources.GatheringDataAvailable, sources.GatheringSources.Count, 0);
        Add(MaterialSourceKind.Fishing, sources.FishingDataAvailable, sources.FishingSources.Count, 0);
        Add(MaterialSourceKind.Venture, sources.VentureDataAvailable, sources.VentureSources.Count, 0);
        Add(MaterialSourceKind.Collectable, sources.CollectableDataAvailable, sources.CollectableSources.Count, 0);
        return new(known, unavailable, otherQuality);

        void Add(MaterialSourceKind kind, bool available, int exactCount, int otherQualityCount)
        {
            if (exactCount > 0)
                known |= kind;
            if (!available)
                unavailable |= kind;
            if (otherQualityCount > 0)
                otherQuality |= kind;
        }
    }
}
