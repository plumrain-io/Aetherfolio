namespace Aetherfolio.Core;

public enum ItemReferenceSite
{
    Garland, Huiji, FishCake
}

/// <summary>仅维护已核实的物品直达规则；站点编号不等同于游戏ItemId时不猜测映射。</summary>
public static class ItemExternalReferences
{
    public static Uri? Url(ItemReferenceSite site, uint itemId, string? chineseName, ItemFishingMethod fishing)
    {
        if (itemId == 0)
            return null;
        var id = itemId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return site switch
        {
            ItemReferenceSite.Garland => new Uri("https://garlandtools.cn/db/#item/" + id),
            ItemReferenceSite.Huiji when !string.IsNullOrWhiteSpace(chineseName)
                => new Uri("https://ff14.huijiwiki.com/wiki/" + Uri.EscapeDataString("物品:" + chineseName)),
            ItemReferenceSite.FishCake when (fishing & (ItemFishingMethod.Rod | ItemFishingMethod.Spear)) != 0
                => new Uri("https://fish.ffmomola.com/#/wiki/fish/" + id),
            _ => null
        };
    }
}
