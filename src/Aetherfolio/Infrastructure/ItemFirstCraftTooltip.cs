using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

internal static class ItemFirstCraftTooltip
{
    public static string? Format(ItemFirstCraftStatus? status, TextLocalizer text)
    {
        if (status is not { Total: > 0 } value)
            return null;
        if (value.AllComplete)
            return text.T("info.tooltipFirstCraftComplete");
        if (value.AllUncrafted)
            return text.T("info.tooltipFirstCraftIncomplete");
        if (value.Completed > 0)
            return text.T("info.tooltipFirstCraftPartial", new
            {
                completed = value.Completed,
                total = value.Total
            });
        return text.T("info.tooltipFirstCraftUnknown");
    }
}
