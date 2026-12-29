using System.Globalization;

using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

/// <summary>
/// 在 Framework 发布的只读输入。只持托管库存、数量索引、少量已脱敏名称及文案，
/// 不引用 Workspace、Lumina 或原生对象，原生回调可以直接按物品键读取。
/// </summary>
internal sealed class ItemTooltipContentSnapshot(
    InventorySnapshot inventory, ItemTooltipHoldingsIndex holdings, IngredientPatchIndex? patches,
    IReadOnlyDictionary<(string Source, int Owner), string> owners, TextLocalizer text, CultureInfo culture,
    bool showLocations, int locationLimit, bool showPatch)
{
    // 位置按当前角色的持有者汇总：背包、装备中、兵装库、鸟包和 10 个雇员。
    // 不跨角色统计，也不把背包页/雇员格位拆成额外行。
    public string? Build(ItemKey key)
    {
        var lines = new List<string>(8);
        if (showLocations)
        {
            lines.Add(text.T("info.tooltipItemLocations"));
            var locations = holdings.Read(key.ItemId, inventory);
            var limit = Math.Clamp(locationLimit, 1, ItemTooltipLimits.MaximumLocationRows);
            if (locations.Count == 0)
            {
                // 完整当前背包的缺行可证明 NQ/HQ 都为零；未知或历史缺行不能证明零。
                var backpackEmpty = inventory.Quality == DataQuality.Fresh
                    && inventory.GetCount(new ItemKey(key.ItemId)).Quantity is 0
                    && inventory.GetCount(new ItemKey(key.ItemId, true)).Quantity is 0;
                lines.Add(Indent(text.T(backpackEmpty
                    ? "info.tooltipBackpackEmpty" : "info.tooltipLocationsUnknown")));
            }
            else
            {
                var displayedOwnedLocations = 0;
                foreach (var row in locations)
                {
                    if (row.ForSale || displayedOwnedLocations >= limit)
                        continue;
                    var quantity = FormatQuantity(row);
                    lines.Add(Indent(text.T("info.tooltipLocationRow", new
                    {
                        location = owners.GetValueOrDefault((row.Source, row.Owner), "?"),
                        quantity
                    })));
                    displayedOwnedLocations++;
                }
                if (Aggregate(locations) is { } aggregate)
                    lines.Add(Indent(text.T("info.tooltipLocationAggregate", new
                    {
                        quantity = FormatQuantity(aggregate)
                    })));
                foreach (var row in locations)
                {
                    if (!row.ForSale)
                        continue;
                    var quantity = (row.Estimated ? "≈" : "") + FormatQuantity(row);
                    lines.Add(Indent(text.T("info.tooltipLocationRow", new
                    {
                        location = text.T("storage.retainerMarketOwner", new
                        {
                            owner = owners.GetValueOrDefault((row.Source, row.Owner), "?")
                        }),
                        quantity
                    })));
                }
                // 出售列表独立于背包数量，并全部附加；原持有位置仍服从用户行数设置。
                // 不再追加“其余位置已省略”，
                // 避免把用户只想看的位置与数量变成统计说明。
            }
        }
        if (showPatch)
        {
            var introduced = patches?.IntroductionPatch(key.ItemId);
            var highest = patches?.HighestItemPatch(key.ItemId);
            if ((introduced is not null || highest is not null) && lines.Count > 0)
                lines.Add(string.Empty);
            if (introduced is { } first)
                lines.Add(text.T("info.tooltipIntroductionPatch", new
                {
                    patch = first.ToString()
                }));
            if (highest is { } latest)
                lines.Add(text.T("info.tooltipIngredientPatch", new
                {
                    patch = latest.ToString()
                }));
        }
        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    private static string Indent(string value) => "\u3000" + value;

    private string Count(long? value) => value?.ToString("N0", culture) ?? "-";

    private static ItemTooltipHolding? Aggregate(IReadOnlyList<ItemTooltipHolding> locations)
    {
        long nq = 0;
        long hq = 0;
        var hasNq = false;
        var hasHq = false;
        var sourceCount = 0;
        try
        {
            foreach (var location in locations)
            {
                if (location.ForSale)
                    continue;
                sourceCount++;
                if (location.Nq is { } nqCount)
                {
                    nq = checked(nq + nqCount);
                    hasNq = true;
                }
                if (location.Hq is { } hqCount)
                {
                    hq = checked(hq + hqCount);
                    hasHq = true;
                }
            }
            if (hasNq && hasHq)
                _ = checked(nq + hq);
        }
        catch (OverflowException)
        {
            return null;
        }

        return sourceCount < 2 || !hasNq && !hasHq
            ? null
            : new("aggregate", 0, hasNq ? nq : null, hasHq ? hq : null);
    }

    private string FormatQuantity(ItemTooltipHolding row)
    {
        var hasNq = row.Nq is > 0;
        var hasHq = row.Hq is > 0;
        if (hasNq && hasHq)
            return text.T("info.tooltipLocationQuantitiesBoth", new
            {
                total = Count(row.Total),
                nq = Count(row.Nq),
                hq = Count(row.Hq)
            });
        if (hasHq)
            return text.T("info.tooltipLocationQuantitiesHq", new
            {
                hq = Count(row.Hq)
            });
        if (hasNq)
            return text.T("info.tooltipLocationQuantitiesNq", new
            {
                nq = Count(row.Nq)
            });
        if (row.Total is not null)
            return Count(row.Total);
        return text.T("info.tooltipLocationQuantitiesUnknown");
    }
}
