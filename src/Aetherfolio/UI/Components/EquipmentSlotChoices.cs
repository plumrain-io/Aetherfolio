using Aetherfolio.Core;

namespace Aetherfolio.UI;

/// <summary>装备详情的部位名称；类别筛选由左侧分类树统一负责。</summary>
internal static class EquipmentSlotChoices
{
    private static readonly IReadOnlyDictionary<ItemEquipmentSlot, string> Keys = Enum.GetValues<ItemEquipmentSlot>()
        .ToDictionary(x => x, x => "info.slot." + char.ToLowerInvariant(x.ToString()[0]) + x.ToString()[1..]);
    public static string TextKey(ItemEquipmentSlot slot) => Keys[slot];
}
