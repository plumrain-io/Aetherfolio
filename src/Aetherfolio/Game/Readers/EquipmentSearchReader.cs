using Aetherfolio.Core;

using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

/// <summary>与详情共用静态装备部位定义；不加载属性表、角色或原生指针。</summary>
internal static class EquipmentSearchReader
{
    public static ItemEquipmentSearchFacts? Read(Item item)
    {
        if (item.EquipSlotCategory.RowId == 0 || item.EquipSlotCategory.ValueNullable is not { } equip)
            return null;
        uint mask = 0;
        Add(equip.MainHand, ItemEquipmentSlot.MainHand);
        Add(equip.OffHand, ItemEquipmentSlot.OffHand);
        Add(equip.Head, ItemEquipmentSlot.Head);
        Add(equip.Body, ItemEquipmentSlot.Body);
        Add(equip.Gloves, ItemEquipmentSlot.Hands);
        Add(equip.Waist, ItemEquipmentSlot.Waist);
        Add(equip.Legs, ItemEquipmentSlot.Legs);
        Add(equip.Feet, ItemEquipmentSlot.Feet);
        Add(equip.Ears, ItemEquipmentSlot.Ears);
        Add(equip.Neck, ItemEquipmentSlot.Neck);
        Add(equip.Wrists, ItemEquipmentSlot.Wrists);
        Add(equip.FingerL, ItemEquipmentSlot.LeftFinger);
        Add(equip.FingerR, ItemEquipmentSlot.RightFinger);
        Add(equip.SoulCrystal, ItemEquipmentSlot.SoulCrystal);
        var result = new ItemEquipmentSearchFacts(mask, item.MateriaSlotCount, item.IsAdvancedMeldingPermitted);
        return result.IsValid ? result : null;

        void Add(sbyte value, ItemEquipmentSlot slot)
        {
            if (value > 0)
                mask |= 1u << (int)slot;
        }
    }
}
