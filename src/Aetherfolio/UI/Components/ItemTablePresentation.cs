using Aetherfolio.Core;

namespace Aetherfolio.UI;

internal static class ItemTablePresentation
{
    public static string Quantity(ItemBrowseRow row, Func<ItemHoldings, long?> quantity, Func<long, string> format,
        Func<ItemHoldings, bool>? estimated = null)
    {
        string Count(ItemBrowseRow? variant) => variant is not null && quantity(variant.Holdings) is { } value
            ? (estimated?.Invoke(variant.Holdings) == true ? "≈" : "") + format(value) : "?";
        if (row.CatalogQualities is not { } pair)
            return Count(row);
        return row.Item.CanHq ? Count(pair.Nq) + " / " + Count(pair.Hq) + " HQ" : Count(pair.Nq);
    }

    public static string Retain(ItemBrowseRow row, Func<ItemBrowseRow, string> label)
    {
        string Policy(ItemBrowseRow? variant, string prefix)
            => variant is { RetainQuantity: > 0 } || variant is { IsProtected: true } ? prefix + label(variant) : "";
        if (row.CatalogQualities is not { } pair)
            return row.RetainQuantity > 0 || row.IsProtected ? label(row) : "—";
        var values = new[] { Policy(pair.Nq, row.Item.CanHq ? "NQ: " : ""), Policy(pair.Hq, "HQ: ") };
        var text = string.Join(" / ", values.Where(x => x.Length > 0));
        return text.Length > 0 ? text : "—";
    }
}
