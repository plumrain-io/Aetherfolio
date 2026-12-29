namespace Aetherfolio.Core;

/// <summary>当前角色实际穿戴的物品。原始槽号保留腰带空位，不按装备方案或投影外观计数。</summary>
public static class EquippedInventory
{
    public const uint ContainerId = 1000;
    public const int Capacity = 14;
    public const int RetiredWaistSlot = 5;

    // 游戏装备槽先右后左，与目录的 ItemEquipmentSlot 枚举顺序不同。
    public static ItemEquipmentSlot? Part(int slot) => slot switch
    {
        11 => ItemEquipmentSlot.RightFinger,
        12 => ItemEquipmentSlot.LeftFinger,
        RetiredWaistSlot => null,
        >= 0 and < Capacity => (ItemEquipmentSlot)slot,
        _ => null
    };

    public static bool IsCompleteFresh(IEnumerable<StorageContainer> storage)
        => storage.Any(x => x is
        {
            Source: "equipped", Owner: 0, Container: ContainerId, Capacity: Capacity,
            Quality: DataQuality.Fresh, IsComplete: true
        });
}
