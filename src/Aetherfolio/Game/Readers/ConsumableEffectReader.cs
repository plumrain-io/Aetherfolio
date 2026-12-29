using Aetherfolio.Core;

using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

/// <summary>仅已核实的食品/属性药动作走ItemFood；不推断其它ItemAction.Data结构。</summary>
internal static class ConsumableEffectReader
{
    public static bool IsSupported(uint actionId) => actionId is 844 or 845 or 846;
    public static ItemConsumableDetails? Read(ExcelModule excel, Item item)
    {
        if (item.RowId == 0 || item.ItemAction.RowId == 0 || item.ItemAction.ValueNullable is not { } action || !IsSupported(action.Action.RowId))
            return null;
        // Data[1]为ItemFood编号；HQ仍独立读取DataHQ[1]，缺失不能回退NQ冒充HQ。
        var normal = ReadQuality(excel, action.Data[1], false);
        if (normal is null)
            return null;
        var highQuality = item.CanBeHq ? ReadQuality(excel, action.DataHQ[1], true) : null;
        return new(normal, highQuality);
    }

    private static IReadOnlyList<ItemConsumableEffect>? ReadQuality(ExcelModule excel, uint id, bool hq)
    {
        if (id == 0 || !excel.GetSheet<ItemFood>().TryGetRow(id, out var food))
            return null;
        var effects = new List<ItemConsumableEffect>(3);
        foreach (var parameter in food.Params)
        {
            if (parameter.BaseParam.RowId == 0)
                continue;
            if (parameter.BaseParam.ValueNullable is not { } definition || definition.Name.IsEmpty)
                return null;
            effects.Add(new(parameter.BaseParam.RowId, definition.Name.ToString(), parameter.IsRelative,
                hq ? parameter.ValueHQ : parameter.Value, hq ? parameter.MaxHQ : parameter.Max));
        }
        return effects.AsReadOnly();
    }
}
