namespace Aetherfolio.Core;

/// <summary>检索目录仅持有静态部位与镶嵌定义；不包含装备实例或已镶嵌结果。</summary>
public readonly record struct ItemEquipmentSearchFacts(uint SlotMask, byte MateriaSlots, bool AllowsAdvancedMelding)
{
    private const uint KnownSlots = (1u << ((int)ItemEquipmentSlot.SoulCrystal + 1)) - 1;
    public bool IsValid => SlotMask != 0 && (SlotMask & ~KnownSlots) == 0 && MateriaSlots <= 5;
    public bool Supports(ItemEquipmentSlot slot) => Enum.IsDefined(slot) && (SlotMask & (1u << (int)slot)) != 0;
}
