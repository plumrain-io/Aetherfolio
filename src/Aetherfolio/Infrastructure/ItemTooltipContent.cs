using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

/// <summary>
/// 原生及 AF 提示共用同一份托管投影；不由悬停触发库存扫描或静态索引构建。
/// </summary>
internal static class ItemTooltipContent
{
    internal static readonly string[] TextKeys =
    [
        "info.tooltipItemLocations", "info.tooltipLocationRow", "info.tooltipLocationAggregate",
        "info.tooltipLocationQuantitiesBoth", "info.tooltipLocationQuantitiesNq",
        "info.tooltipLocationQuantitiesHq", "info.tooltipLocationQuantitiesUnknown",
        "storage.retainerMarketOwner", "info.tooltipLocationsUnknown", "info.tooltipBackpackEmpty",
        "info.tooltipIngredientPatch", "info.tooltipIntroductionPatch",
        "info.tooltipFirstCraftComplete", "info.tooltipFirstCraftIncomplete",
        "info.tooltipFirstCraftPartial", "info.tooltipFirstCraftUnknown"
    ];

    public static string? Build(Workspace state, ItemKey key)
        => !state.ShowItemLocationTooltip.Value && !state.ShowIngredientPatchTooltip.Value
            ? null : state.CaptureItemTooltipContent().Build(key);
}
