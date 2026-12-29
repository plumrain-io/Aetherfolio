using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed record VendorLocationRow(uint NpcId, string Npc, string Shop, GameMapLocation? Location,
    long Quantity, string Cost, string Condition, bool HasCondition, VendorKind Kind = VendorKind.Gil);
public sealed record VendorLocationCoverage(IReadOnlyDictionary<VendorKind, int> KindRows,
    int UnknownLocationRows, int ConditionalRows);
public sealed record VendorLocationResult(IReadOnlyList<VendorLocationRow> Rows, bool HasMore,
    VendorLocationCoverage Coverage);

/// <summary>仅投影用户当前查询的一个物品；不持有全量知识索引或完整物品定义。</summary>
public static class VendorLocationRows
{
    public const int MaximumRows = 2048;

    public static VendorLocationResult Build(ItemKnowledgeIndex index, ItemKey item, ITextLocalizer text,
        Func<uint, string?> itemName, string filter = "")
    {
        var rows = new List<VendorLocationRow>();
        var kindRows = new Dictionary<VendorKind, int>();
        var unknownLocationRows = 0;
        var conditionalRows = 0;
        var query = filter.Trim();
        foreach (var offer in index.Vendors(item.ItemId))
        {
            var receive = offer.Receives.FirstOrDefault(x => x.Item == item);
            if (receive is null)
                continue;
            var cost = offer.Costs.Count == 0 ? text.T("common.unknown")
                : string.Join(" + ", offer.Costs.Select(Cost));
            var hasCondition = offer.Conditional || offer.EntryRoutes.Incomplete || offer.EntryRoutes.Paths.Any(x => x.Requirements.Count != 0);
            var knownConditions = offer.Conditions.Select(Condition).Concat(EntryConditions(offer.EntryRoutes)).ToArray();
            var condition = knownConditions.Length > 0 ? string.Join("\n", knownConditions)
                : text.T(hasCondition ? "info.vendorConditionRequired" : "info.condition.none");
            if (!Append(offer.NpcId, offer.Npc, offer.Shop, offer.Locations, receive.Quantity, cost, condition,
                    hasCondition, offer.Kind))
                return Result(true);
        }
        if (!item.IsHQ)
        {
            foreach (var use in index.CollectableRewards(item.ItemId))
            {
                var reward = use.Reward;
                if (reward is null)
                    continue;
                var cost = text.T("info.collectableDelivery", new
                {
                    item = Name(use.ItemId)
                });
                var thresholds = new[] { use.LowCollectability, use.MidCollectability, use.HighCollectability };
                var quantities = new[] { reward.LowQuantity, reward.MidQuantity, reward.HighQuantity };
                for (var tier = 0; tier < thresholds.Length; tier++)
                {
                    var threshold = thresholds[tier];
                    var next = tier + 1 < thresholds.Length ? thresholds[tier + 1] : 0;
                    if (threshold == 0 || quantities[tier] == 0 || next != 0 && next <= threshold)
                        continue;
                    var condition = next == 0
                        ? text.T("info.collectableCondition", new
                        {
                            value = threshold
                        })
                        : text.T("info.collectableConditionRange", new
                        {
                            min = threshold,
                            max = next - 1
                        });
                    if (use.ShopQuestId != 0)
                        condition += "\n" + text.T("info.vendorShopQuest",
                        new
                        {
                            quest = use.ShopQuest.Length > 0 ? use.ShopQuest : "#" + use.ShopQuestId
                        });
                    if (use.RequiredQuestId != 0)
                        condition += "\n" + text.T("info.vendorQuest",
                        new
                        {
                            quest = use.RequiredQuest.Length > 0 ? use.RequiredQuest : "#" + use.RequiredQuestId
                        });
                    var vendors = use.Vendors ?? [];
                    if (vendors.Count == 0)
                    {
                        if (!Append(0, text.T("common.unknown"), use.Shop, [], quantities[tier], cost, condition,
                                true, VendorKind.Exchange))
                            return Result(true);
                    }
                    foreach (var vendor in vendors)
                        if (!Append(vendor.NpcId, vendor.Npc, use.Shop, vendor.Locations, quantities[tier], cost,
                                string.Join("\n", new[] { condition }.Concat(EntryConditions(vendor.EntryRoutes))), true, VendorKind.Exchange))
                            return Result(true);
                }
            }
        }
        return Result(false);

        string Name(uint id) => itemName(id) is { Length: > 0 } name ? name : "#" + id;
        string Condition(VendorConditionReference reference)
        {
            if (reference.Kind == VendorConditionKind.FreeCompanyRank)
                return text.T("info.vendorFreeCompanyRank", new
                {
                    rank = reference.Id
                });

            return text.T(reference.Kind switch
            {
                VendorConditionKind.ShopQuest => "info.vendorRelatedShopQuest",
                VendorConditionKind.ItemQuest => "info.vendorRelatedItemQuest",
                VendorConditionKind.Achievement => "info.vendorRelatedAchievement",
                VendorConditionKind.DutyUnlock => "info.vendorDutyUnlock",
                VendorConditionKind.DutyCompletion => "info.vendorDutyCompletion",
                VendorConditionKind.GrandCompany => "info.vendorGrandCompany",
                VendorConditionKind.GrandCompanyRank => "info.vendorGrandCompanyRank",
                VendorConditionKind.EntryQuest => "info.vendorEntryQuest",
                VendorConditionKind.State => "info.vendorStateRequired",
                VendorConditionKind.Festival => "info.vendorFestivalRequired",
                VendorConditionKind.ClassJobCategory => "info.vendorClassJobCategory",
                _ => throw new InvalidDataException("Invalid vendor condition kind.")
            }, new
            {
                name = string.IsNullOrWhiteSpace(reference.Name) ? "#" + reference.Id : reference.Name
            });
        }
        IEnumerable<string> EntryConditions(VendorEntryRoutes routes)
        {
            if (routes.Paths.Any(x => x.Requirements.Count != 0))
            {
                for (var i = 0; i < routes.Paths.Count; i++)
                {
                    var path = routes.Paths[i];
                    // 空路径只报告字段证据，不能显示“无条件”；多个路径不合并成任务AND条件。
                    var value = path.Requirements.Count == 0 ? text.T("info.vendorEntryNoQuest")
                        : string.Join(" / ", path.Requirements.Select(Condition));
                    yield return routes.Paths.Count == 1 ? value
                        : text.T("info.vendorEntryPath", new
                        {
                            number = i + 1,
                            conditions = value
                        });
                }
            }
            if (routes.Incomplete)
                yield return text.T("info.vendorEntryIncomplete");
        }
        VendorLocationResult Result(bool hasMore)
            => new(rows.AsReadOnly(), hasMore,
                new(kindRows.ToDictionary(), unknownLocationRows, conditionalRows));
        string Cost(VendorCost cost)
        {
            var name = !cost.Resolved ? text.T("info.unknownCurrency")
                : cost.ItemId is { } id ? Name(id)
                : cost.Currency.Length > 0 ? cost.Currency : text.T("info.companyCurrency");
            return name + (cost.IsHQ ? " HQ" : "") + " × " + cost.Quantity.ToString("N0", text.Culture);
        }
        bool Append(uint npcId, string npc, string shop, IReadOnlyList<GameMapLocation> locations,
            long quantity, string cost, string condition, bool hasCondition, VendorKind kind)
        {
            if (locations.Count == 0)
                return Add(null);
            foreach (var location in locations)
                if (!Add(location))
                    return false;
            return true;

            bool Add(GameMapLocation? location)
            {
                var row = new VendorLocationRow(npcId, npc, shop, location, quantity, cost, condition, hasCondition, kind);
                if (!Matches(row, query))
                    return true;
                if (rows.Count == MaximumRows)
                    return false;
                rows.Add(row);
                kindRows[kind] = kindRows.GetValueOrDefault(kind) + 1;
                if (location is null)
                    unknownLocationRows++;
                if (hasCondition)
                    conditionalRows++;
                return true;
            }
        }
    }

    public static bool Matches(VendorLocationRow row, string filter)
        => string.IsNullOrWhiteSpace(filter) || row.Npc.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || row.Shop.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || row.Cost.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || row.Condition.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || row.Location?.Place.Contains(filter, StringComparison.OrdinalIgnoreCase) == true;
}
