using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

/// <summary>只在复制时格式化有限条目，不持有知识索引或把全部来源转成长期字符串。</summary>
public static class MaterialSourceText
{
    public const int EntriesPerKind = 4;

    public static IReadOnlyList<string> Export(ItemKey item, ItemKnowledgeIndex? knowledge, bool failed,
        TextLocalizer text, Func<uint, string> itemName)
    {
        var lines = new List<string> { "  " + text.T("plan.sourcesTitle", new { limit = EntriesPerKind }) };
        if (knowledge is null)
        {
            lines.Add("    " + text.T(failed ? "plan.sourcesUnavailable" : "plan.sourcesLoading"));
            return lines;
        }

        var sources = MaterialSourceResolver.Resolve(item, knowledge);
        var sourceSummary = MaterialSourceResolver.Summarize(sources);
        var knownKinds = SourceKindLabels(sourceSummary.Known);
        if (knownKinds.Length > 0)
            lines.Add("    " + text.T("plan.sourcesKinds", new
            {
                kinds = knownKinds
            }));
        if (sourceSummary.HasUnavailableSource)
            lines.Add("    " + text.T("plan.sourcesUnavailableKinds", new
            {
                kinds = SourceKindLabels(sourceSummary.Unavailable)
            }));
        Append("plan.sources.vendor", sources.VendorDataAvailable, sources.VendorOffers, Vendor,
            "info.noVendor", "info.vendorFailed");
        Append("plan.sources.recipe", true, sources.RecipeSources, Recipe, "info.noRecipe");
        if (sources.OtherQualityRecipeSources.Count > 0)
            Append("plan.sources.otherQualityRecipes", true, sources.OtherQualityRecipeSources, Recipe, "info.noRecipe");
        if (sources.OtherQualityVendorOffers.Count > 0)
            Append("plan.sources.otherQualityVendors", true, sources.OtherQualityVendorOffers, Vendor, "info.noVendor");
        Append("plan.sources.gathering", sources.GatheringDataAvailable, sources.GatheringSources,
            x => text.T("plan.source.gathering", new
            {
                node = x.Node,
                type = x.GatheringType,
                level = x.NodeLevel,
                place = x.Location is { } location ? location.Place + " · " + text.T(GatheringLocationText.Key(x.LocationKind))
                    : text.T("info.gatheringLocationUnknown"),
                schedule = GatheringScheduleText.Format(x.Schedule, text)
            }),
            "info.noGathering", "info.gatheringUnavailable");
        Append("plan.sources.fishing", sources.FishingDataAvailable, sources.FishingSources,
            x => text.T("plan.source.fishing", new { spot = x.Spot, region = x.Region, level = x.Level }),
            "info.noFishing", "info.fishingUnavailable");
        Append("plan.sources.ventures", sources.VentureDataAvailable, sources.VentureSources,
            x => text.T("plan.source.venture", new
            {
                jobs = x.Jobs,
                level = x.Level,
                cost = x.VentureCost,
                minutes = x.MaxMinutes,
                quantities = string.Join(" / ", x.QuantityTiers)
            }),
            "info.noVentures", "info.venturesUnavailable");
        Append("plan.sources.collectables", sources.CollectableDataAvailable, sources.CollectableSources,
            Collectable, "info.noCollectableRewards", "info.collectableRewardsUnavailable");
        lines.Add("    " + text.T("plan.sourcesDisclaimer"));
        return lines;

        void Append<T>(string title, bool available, IReadOnlyList<T> entries, Func<T, string> format, string empty, string? unavailable = null)
        {
            lines.Add("    " + text.T(title, new
            {
                count = available ? entries.Count.ToString(text.Culture) : "?"
            }));
            if (!available && unavailable is not null)
                lines.Add("      " + text.T(unavailable));
            if (entries.Count == 0)
            {
                if (available)
                    lines.Add("      " + text.T(empty));
                return;
            }
            foreach (var entry in entries.Take(EntriesPerKind))
                lines.Add("      · " + format(entry));
            if (entries.Count > EntriesPerKind)
                lines.Add("      " + text.T("plan.sources.more", new
                {
                    count = entries.Count - EntriesPerKind
                }));
        }

        string Recipe(ItemRecipeInfo recipe) => text.T("plan.source.recipe", new
        {
            job = recipe.Job,
            level = recipe.Level,
            id = recipe.Id,
            yield = recipe.Yield,
            hq = text.T(recipe.CanHq ? "common.yes" : "common.no")
        });
        string Collectable(ItemCollectableUse use)
        {
            var tiers = new List<string>(3);
            Tier(use.LowCollectability, use.Reward!.LowQuantity);
            Tier(use.MidCollectability, use.Reward.MidQuantity);
            Tier(use.HighCollectability, use.Reward.HighQuantity);
            return text.T("plan.source.collectable", new
            {
                shop = use.Shop,
                item = itemName(use.ItemId),
                tiers = string.Join(" / ", tiers),
                min = use.MinLevel,
                max = use.MaxLevel
            });

            void Tier(int threshold, int quantity)
            {
                if (threshold > 0)
                    tiers.Add(text.T("plan.source.collectableTier", new
                    {
                        value = threshold.ToString("N0", text.Culture),
                        quantity = quantity.ToString("N0", text.Culture)
                    }));
            }
        }
        string Vendor(ItemVendorOffer offer)
        {
            var kind = offer.Kind.ToString();
            var costs = offer.Costs.Count == 0 ? text.T("info.unknownCurrency") : string.Join(" / ", offer.Costs.Select(cost =>
            {
                var currency = cost.Resolved && cost.ItemId is { } id ? itemName(id)
                    : cost.Resolved && cost.Currency.Length > 0 ? cost.Currency
                    : text.T(cost.Resolved ? "info.companyCurrency" : "info.unknownCurrency");
                return currency + (cost.IsHQ ? " HQ" : "") + " × " + cost.Quantity.ToString("N0", text.Culture);
            }));
            var receives = string.Join(" / ", offer.Receives.Select(x => itemName(x.Item.ItemId)
                + (x.Item.IsHQ ? " HQ" : " NQ") + " × " + x.Quantity.ToString("N0", text.Culture)));
            var locations = offer.Locations.Count == 0 ? text.T("info.noLocation")
                : string.Join(" / ", offer.Locations.Select(x => x.Place));
            return text.T("plan.source.vendor", new
            {
                npc = offer.Npc,
                shop = offer.Shop,
                kind = text.T("info.vendorKind." + char.ToLowerInvariant(kind[0]) + kind[1..]),
                costs,
                receives,
                locations,
                condition = offer.Conditional ? text.T("info.conditional") : ""
            });
        }

        string SourceKindLabels(MaterialSourceKind value)
        {
            var labels = new List<string>(6);
            if (value.HasFlag(MaterialSourceKind.Vendor))
                labels.Add(text.T("plan.sources.kind.vendor"));
            if (value.HasFlag(MaterialSourceKind.Recipe))
                labels.Add(text.T("plan.sources.kind.recipe"));
            if (value.HasFlag(MaterialSourceKind.Gathering))
                labels.Add(text.T("plan.sources.kind.gathering"));
            if (value.HasFlag(MaterialSourceKind.Fishing))
                labels.Add(text.T("plan.sources.kind.fishing"));
            if (value.HasFlag(MaterialSourceKind.Venture))
                labels.Add(text.T("plan.sources.kind.venture"));
            if (value.HasFlag(MaterialSourceKind.Collectable))
                labels.Add(text.T("plan.sources.kind.collectable"));
            return string.Join(" / ", labels);
        }
    }
}
