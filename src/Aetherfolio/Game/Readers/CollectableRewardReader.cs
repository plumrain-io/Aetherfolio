using Aetherfolio.Core;

using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

/// <summary>只读静态表，不读角色或原生指针；RewardType决定共享编号实际指向的表。</summary>
internal static class CollectableRewardReader
{
    public static ItemCollectableReward? Read(ExcelModule excel, byte rewardType, uint rewardRowId)
    {
        if (rewardRowId == 0)
            return null;
        if (rewardType == 1)
        {
            if (!excel.GetSheet<CollectablesShopRewardScrip>().TryGetRow(rewardRowId, out var row))
                return null;
            var itemId = ScripItemId(row.Currency);
            if (itemId is { } id && (!excel.GetSheet<Item>().TryGetRow(id, out var item) || item.Name.IsEmpty))
                itemId = null;
            // ExpRatio*是倍率，实际经验还依赖等级等语义，不能当作经验值输出。
            return new(CollectableRewardKind.Scrip, itemId, row.LowReward, row.MidReward, row.HighReward);
        }
        if (rewardType == 2)
        {
            if (!excel.GetSheet<CollectablesShopRewardItem>().TryGetRow(rewardRowId, out var row)
                || row.Item.RowId == 0 || !row.Item.IsValid || row.Item.Value.Name.IsEmpty)
                return null;
            return new(CollectableRewardKind.Item, row.Item.RowId, row.RewardLow, row.RewardMid, row.RewardHigh);
        }
        return null;
    }

    // CurrencyManager.SpecialItemBucket 的编号语义与当前静态表映射一并核对。
    // 这是特殊货币编号，不是ItemId或Tomestones编号；未知/新增编号不猜测。
    internal static uint? ScripItemId(ushort currency)
        => currency is 1 or 2 or 3 or 4 or 6 or 7 ? SpecialCurrencyItemIds.Resolve(currency) : null;
}
