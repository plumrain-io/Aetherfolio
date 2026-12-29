namespace Aetherfolio.Core;

// RowId=0 也可能是真实条目；只有完整索引才可返回 NotApplicable，null 表示索引未知。
public sealed record CabinetEntry(uint? RowId, string Category)
{
    public static CabinetEntry NotApplicable { get; } = new(null, "");
}

public enum CabinetFilter
{
    All, Eligible, Unknown, Missing, Unverified, Stored
}

[Flags]
public enum InstanceMark
{
    None = 0, Equipped = 1, Dyed = 2, Glamoured = 4, Melded = 8, Bonded = 16
}

public readonly record struct ObservedEquipment(uint Container, int Slot, ItemKey Item, InstanceMark Marks);

/// <summary>仅存当前角色可见的正面证据。原始容器与格号是实例边界，显示格使用同批置换还原。</summary>
public sealed class EquipmentEvidence
{
    private readonly Dictionary<(uint, int), ObservedEquipment> slots;
    private readonly InventorySlotAddress[]? order;
    private readonly DateTimeOffset captured;
    private readonly HashSet<uint>? registrations;

    public EquipmentEvidence(IEnumerable<ObservedEquipment> observed, IReadOnlyList<InventorySlotAddress>? mapping, DateTimeOffset now,
        IEnumerable<uint>? registered = null)
    {
        slots = observed.ToDictionary(x => (x.Container, x.Slot));
        order = mapping?.ToArray();
        captured = now;
        registrations = registered?.ToHashSet();
    }

    // 套装记录没有实例身份，只允许提示同名装备存在登记。
    public bool HasRegistration(uint itemId, DateTimeOffset now) => Current(now) && registrations?.Contains(itemId) == true;

    private bool Current(DateTimeOffset now) => now >= captured && now - captured <= TimeSpan.FromSeconds(5);
    public bool HasMarkedInstance(IReadOnlyList<StorageLocation> locations, DateTimeOffset now)
    {
        if (!Current(now))
            return false;
        for (var i = 0; i < locations.Count; i++)
            if (Read(locations[i], now) is { } mark && mark != InstanceMark.None)
                return true;
        return false;
    }
    public InstanceMark? Read(StorageLocation location, DateTimeOffset now)
    {
        if (!Current(now) || location.Quality != DataQuality.Fresh || location.Owner != 0
            || location.Quantity != 1 || location.PositionKind == SlotPositionKind.Unknown)
            return null;
        var container = location.Container;
        var slot = location.Slot;
        switch (location.Source)
        {
            case "current" when container <= 3 && slot is >= 0 and < 35:
                if (location.PositionKind == SlotPositionKind.Display)
                {
                    if (order?.Length != 140)
                        return null;
                    var raw = order[(int)container * 35 + slot];
                    container = (uint)raw.Page;
                    slot = raw.Slot;
                }
                break;
            case "equipped" when container == EquippedInventory.ContainerId:
                break;
            case "armory" when (uint)slot < ArmoryInventory.Capacity(container):
                // 证据按原始实例采样；同名戒指换序时也不能用显示下标认领另一枚的标记。
                if (location.PositionKind == SlotPositionKind.Display)
                {
                    if (location.RawArmorySlot is not { } rawSlot || (uint)rawSlot >= ArmoryInventory.Capacity(container))
                        return null;
                    slot = rawSlot;
                }
                break;
            default:
                return null;
        }
        return slots.TryGetValue((container, slot), out var observation) && observation.Item == location.Item
            ? observation.Marks : null;
    }
}
