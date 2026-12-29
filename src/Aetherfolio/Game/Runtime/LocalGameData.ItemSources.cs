using Aetherfolio.Core;

using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

public sealed partial class LocalGameData
{
    private IReadOnlyList<ItemFishingSource> ReadFishingSources(CancellationToken token)
    {
        var result = new List<ItemFishingSource>();
        foreach (var spot in data.GetExcelSheet<FishingSpot>())
        {
            token.ThrowIfCancellationRequested();
            if (spot.RowId == 0 || spot.TerritoryType.RowId == 0 || !spot.TerritoryType.IsValid)
                continue;
            var name = spot.PlaceName.ValueNullable?.Name.ToString() ?? "";
            var region = spot.TerritoryType.Value.PlaceName.ValueNullable?.Name.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(region))
                continue;
            foreach (var item in spot.Item)
            {
                if (item.RowId == 0 || !item.IsValid)
                    continue;
                // 只记录已核实字段。钓场X/Z坐标系及鱼饵/天气/时间条件未核验，不能推成地图或可捕获状态。
                result.Add(new(item.RowId, spot.RowId, name, spot.TerritoryType.RowId, region, spot.GatheringLevel));
            }
        }
        return result;
    }

    private IReadOnlyList<ItemCollectableUse> ReadCollectableUses(CancellationToken token,
        IReadOnlyDictionary<uint, IReadOnlyList<ItemCollectableVendor>> vendors, out bool complete)
    {
        complete = true;
        var rejected = 0;
        var rewardsRead = 0;
        var rewardsUnavailable = 0;
        var failedRewardTypes = new HashSet<byte>();
        var result = new List<ItemCollectableUse>();
        var entries = data.GetSubrowExcelSheet<CollectablesShopItem>();
        foreach (var shop in data.GetExcelSheet<CollectablesShop>())
        {
            token.ThrowIfCancellationRequested();
            if (shop.RowId == 0)
                continue;
            var name = shop.Name.ToString();
            if (string.IsNullOrWhiteSpace(name))
                continue;
            foreach (var group in shop.ShopItems)
            {
                if (group.RowId == 0 || !entries.TryGetSubrowCount(group.RowId, out var count))
                    continue;
                for (ushort i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var entry = entries.GetSubrow(group.RowId, i);
                    if (entry.Item.RowId == 0 || !entry.Item.IsValid || entry.CollectablesShopRefine.RowId == 0)
                        continue;
                    var refine = entry.CollectablesShopRefine.Value;
                    // 单条坏定义不能清空其他已核实条目；整类标记为不完整，不猜测阈值。
                    var invalidLevels = entry.LevelMax < entry.LevelMin;
                    if (invalidLevels || !ItemCollectableUse.ValidThresholds(refine.LowCollectability,
                        refine.MidCollectability, refine.HighCollectability))
                    {
                        complete = false;
                        if (++rejected <= 5)
                            trace.Event("items.collectables.rejected", $"shop={shop.RowId};group={group.RowId};subrow={i};refine={entry.CollectablesShopRefine.RowId};reason={(invalidLevels ? "invertedLevels" : "invalidThresholds")}");
                        continue;
                    }
                    ItemCollectableReward? reward = null;
                    if (!failedRewardTypes.Contains(shop.RewardType))
                    {
                        try
                        {
                            reward = CollectableRewardReader.Read(data.Excel, shop.RewardType, entry.CollectablesShopRewardScrip.RowId);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            // 奖励表失败只降级该类型奖励，保留交付关系及其他来源，避免逐条刷错。
                            failedRewardTypes.Add(shop.RewardType);
                            trace.Fault("items.collectables.rewards", ex);
                        }
                    }
                    if (reward?.ItemId is not null)
                        rewardsRead++;
                    else
                        rewardsUnavailable++;
                    result.Add(new(entry.Item.RowId, shop.RowId, name,
                        entry.CollectablesShopItemGroup.ValueNullable?.Name.ToString() ?? "",
                        entry.LevelMin, entry.LevelMax, refine.LowCollectability, refine.MidCollectability, refine.HighCollectability,
                        entry.RequiredQuest.RowId, entry.RequiredQuest.ValueNullable?.Name.ToString() ?? "",
                        shop.Quest.RowId, shop.Quest.ValueNullable?.Name.ToString() ?? "", reward,
                        vendors.GetValueOrDefault(shop.RowId) ?? []));
                }
            }
        }
        trace.Event("items.collectables.read", $"rows={result.Count};rejected={rejected};complete={complete};rewards={rewardsRead};rewardsUnavailable={rewardsUnavailable}");
        return result;
    }
}
