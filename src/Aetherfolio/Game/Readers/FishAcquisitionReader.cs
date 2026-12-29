using Aetherfolio.Core;

using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

/// <summary>只关联普通Item，不将EventItem、名称或钓场缺行用于猜测获取方式。</summary>
internal static class FishAcquisitionReader
{
    public static IReadOnlyList<ItemFishingAcquisition> Read(ExcelModule excel, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new List<ItemFishingAcquisition>();
        var items = excel.GetSheet<Item>();
        foreach (var fish in excel.GetSheet<FishParameter>())
        {
            token.ThrowIfCancellationRequested();
            if (fish.RowId != 0 && fish.Item.Is<Item>() && Valid(fish.Item.RowId))
                result.Add(new(fish.Item.RowId, ItemFishingMethod.Rod, fish.RowId));
        }
        foreach (var fish in excel.GetSheet<SpearfishingItem>())
        {
            token.ThrowIfCancellationRequested();
            if (fish.RowId != 0 && Valid(fish.Item.RowId))
                result.Add(new(fish.Item.RowId, ItemFishingMethod.Spear, fish.RowId));
        }
        return result.AsReadOnly();

        bool Valid(uint id) => id != 0 && items.TryGetRow(id, out var item) && !item.Name.IsEmpty;
    }
}
