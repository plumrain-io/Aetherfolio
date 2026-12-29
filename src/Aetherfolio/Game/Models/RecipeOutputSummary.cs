using Aetherfolio.Core;

using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

/// <summary>配方目录只持有身份、品级和轻量类型事实，不引用完整物品详情。</summary>
internal sealed record RecipeOutputSummary(ItemFact Item, uint? ItemLevel, ItemTypeFacts Type)
{
    public static RecipeOutputSummary? Read(ExcelModule excel, uint id, Dictionary<(uint Category, bool Equippable), ItemTypeFacts> types)
    {
        if (id == 0 || !excel.GetSheet<Item>().TryGetRow(id, out var item) || item.Name.IsEmpty)
            return null;
        var key = (item.ItemUICategory.RowId, item.EquipSlotCategory.RowId != 0);
        if (!types.TryGetValue(key, out var type))
        {
            var ui = item.ItemUICategory.Value;
            // 同类产物共享轻量事实；字典只活在本次目录读取，不持有市场文字或完整物品定义。
            type = new(new(ui.RowId, ui.Name.ToString(), ui.OrderMajor, ui.OrderMinor, 0, ""), key.Item2);
            types.Add(key, type);
        }
        return new(new(item.RowId, item.Name.ToString(), type.Category!.Name, item.CanBeHq, item.Icon),
            item.LevelItem.RowId > 0 ? item.LevelItem.RowId : null,
            type);
    }
}
