using System.Reflection;
using System.Runtime.InteropServices;

using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.Game;

namespace Aetherfolio.Game;

internal enum InventoryContainerReadStatus
{
    UnsupportedLayout, HeaderUnreadable, NotLoaded, ItemsMissing, LayoutMismatch, ItemsUnreadable,
    SymbolicItem, ContainerMismatch, SlotMismatch, QuantityInvalid, HeaderChanged, VerificationUnreadable, ContentsChanged, Ready
}

/// <summary>仅供背包结构契约/Framework/区域门禁之后使用；读取数据字段，不调用物品虚函数。</summary>
internal static unsafe class InventoryContainerReader
{
    // 增量字段独立限于已逐项核对的 FFCS 布局；更新后只降级实例提示，不影响基础数量。
    internal static readonly bool SupportsInstanceMarks = typeof(InventoryItem).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        == "1.0.0+c8be7115dfbd94edd9a650f72cbfe0a79215f2cc";

    public static bool TryRead(nint address, uint container, int capacity, out StorageSlot[] slots, GameMemoryCopy? copy = null)
        => TryRead(address, container, capacity, out slots, out _, copy);

    public static bool TryRead(nint address, uint container, int capacity, out StorageSlot[] slots,
        out InventoryContainerReadStatus status, GameMemoryCopy? copy = null, List<ObservedEquipment>? instances = null)
    {
        slots = [];
        status = InventoryContainerReadStatus.UnsupportedLayout;
        // 雇员底层是7×25，不是界面的5×35；只接受已审计白名单。
        var crystal = container is (uint)InventoryType.Crystals or (uint)InventoryType.RetainerCrystals;
        var equipped = container == EquippedInventory.ContainerId;
        if (!(container <= 3 && capacity == 35 || crystal && capacity == 18
            || equipped && capacity == EquippedInventory.Capacity
            || capacity > 0 && capacity == ArmoryInventory.Capacity(container)
            || container is 4000 or 4001 or 4100 or 4101 && capacity == 35
            || container is >= 10000 and <= 10006 && capacity == 25
            || container == RetainerMarketSnapshot.ContainerId && capacity == RetainerMarketSnapshot.Capacity))
            return false;
        copy ??= CheckedGameMemory.Copy;
        status = InventoryContainerReadStatus.HeaderUnreadable;
        if (!CheckedGameMemory.Read(address, out InventoryContainer before, copy))
            return false;
        status = InventoryContainerReadStatus.NotLoaded;
        if (!before.IsLoaded)
            return false;
        status = InventoryContainerReadStatus.ItemsMissing;
        if (before.Items == null)
            return false;
        status = InventoryContainerReadStatus.LayoutMismatch;
        if ((uint)before.Type != container || before.Size != capacity)
            return false;
        var items = new InventoryItem[capacity];
        status = InventoryContainerReadStatus.ItemsUnreadable;
        if (!copy((nint)before.Items, MemoryMarshal.AsBytes(items.AsSpan())))
            return false;
        var cells = new StorageSlot[capacity];
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            // 主包不解析符号链接；过渡期的默认/半初始化记录不能当成已知空格。
            status = InventoryContainerReadStatus.SymbolicItem;
            if (item.IsSymbolic)
                return false;
            status = InventoryContainerReadStatus.ContainerMismatch;
            if ((uint)item.Container != container)
                return false;
            status = InventoryContainerReadStatus.SlotMismatch;
            if (item.Slot != i)
                return false;
            status = InventoryContainerReadStatus.QuantityInvalid;
            if (item.Quantity < 0 || item.ItemId == 0 && item.Quantity != 0
                || !crystal && item.ItemId != 0 && item.Quantity == 0
                || equipped && item.Quantity > 1)
                return false;
            // 水晶是固定物品槽，数量为零仍可有 ItemId；作为已知空格，不生成零数量位置。
            cells[i] = new(i, item.Quantity == 0 ? null : new ItemKey(item.ItemId, (item.Flags & InventoryItem.ItemFlags.HighQuality) != 0),
                item.Quantity, (item.Flags & InventoryItem.ItemFlags.Collectable) != 0
                    || equipped && i == EquippedInventory.RetiredWaistSlot);
        }
        status = InventoryContainerReadStatus.HeaderChanged;
        if (!CheckedGameMemory.Read(address, out InventoryContainer after, copy) || !after.IsLoaded
            || after.Items != before.Items || after.Type != before.Type || after.Size != before.Size)
            return false;
        var verify = new InventoryItem[capacity];
        status = InventoryContainerReadStatus.VerificationUnreadable;
        if (!copy((nint)after.Items, MemoryMarshal.AsBytes(verify.AsSpan())))
            return false;
        status = InventoryContainerReadStatus.ContentsChanged;
        if (!MemoryMarshal.AsBytes(items.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(verify.AsSpan())))
            return false;
        if (instances != null && SupportsInstanceMarks && !crystal)
        {
            foreach (var item in items)
            {
                if (item.Quantity != 1 || cells[item.Slot].Excluded || cells[item.Slot].Item is not { } key)
                    continue;
                var marks = equipped ? InstanceMark.Equipped : InstanceMark.None;
                if (item.Stains[0] != 0 || item.Stains[1] != 0)
                    marks |= InstanceMark.Dyed;
                if (item.GlamourId != 0)
                    marks |= InstanceMark.Glamoured;
                if (item.Materia.ContainsAnyExcept((ushort)0))
                    marks |= InstanceMark.Melded;
                if (item.SpiritbondOrCollectability == 10000)
                    marks |= InstanceMark.Bonded;
                if (marks != InstanceMark.None)
                    instances.Add(new(container, item.Slot, key, marks));
            }
        }
        slots = cells;
        status = InventoryContainerReadStatus.Ready;
        return true;
    }
}
