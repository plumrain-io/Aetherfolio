namespace Aetherfolio.Core;

public static class ItemVendorOfferFactory
{
    /// <summary>由DisposalShop的明确物品兑换字段生成获取来源，不推断HQ或是否满足兑换资格。</summary>
    public static ItemVendorOffer? FromDisposalShopEntry(uint npcId, string npc, uint shopId, string shop,
        uint disposedItemId, uint receivedItemId, uint receivedQuantity, string disposedItemName,
        IReadOnlyList<GameMapLocation> locations)
    {
        if (npcId == 0 || shopId == 0 || disposedItemId == 0 || receivedItemId == 0 || receivedQuantity == 0
            || string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(shop) || string.IsNullOrWhiteSpace(disposedItemName))
            return null;
        return new(npcId, npc, shopId, shop, VendorKind.Exchange,
            [new(new(receivedItemId), receivedQuantity)], [new(disposedItemId, 1, disposedItemName)], locations, true);
    }
}
