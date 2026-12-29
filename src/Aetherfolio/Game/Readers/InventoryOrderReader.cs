using System.Reflection;
using System.Runtime.InteropServices;

using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

using static Aetherfolio.Game.CheckedGameMemory;

namespace Aetherfolio.Game;

/// <summary>仅在精确版本门禁内、Framework线程上使用；不调用排序函数、不写ODR、不保留原生指针。</summary>
internal static unsafe class InventoryOrderReader
{
    public static bool TryRead(nint ui, out InventorySlotAddress[] order, GameMemoryCopy? copy = null)
    {
        order = [];
        if (!TryModule(ui, out var address, out var module, copy) || module.InventorySorter == null)
            return false;
        var sorterAddress = (nint)module.InventorySorter;
        if (!TrySorter(sorterAddress, InventoryType.Inventory1, 4, 35, out order, copy))
            return false;
        if (!Read(address, out ItemOrderModule after, copy) || after.InventorySorter != module.InventorySorter)
        {
            order = [];
            return false;
        }
        return true;
    }
    // 只检查当前读取到的部位。模块前后各复制一次，单个排序器不可用不影响其他部位。
    internal static Dictionary<uint, InventorySlotAddress[]> ReadArmory(nint ui, IEnumerable<uint> containers,
        GameMemoryCopy? copy = null)
    {
        var orders = new Dictionary<uint, InventorySlotAddress[]>();
        if (!TryModule(ui, out var address, out var before, copy))
            return orders;
        foreach (var id in containers)
        {
            var sorter = ArmorySorter(before, (InventoryType)id);
            if (sorter != 0 && TrySorter(sorter, (InventoryType)id, 1, ArmoryInventory.Capacity(id), out var order, copy))
                orders[id] = order;
        }
        if (!Read(address, out ItemOrderModule after, copy))
            return [];
        foreach (var id in orders.Keys.ToArray())
            if (ArmorySorter(before, (InventoryType)id) != ArmorySorter(after, (InventoryType)id))
                orders.Remove(id);
        return orders;
    }

    // 内存中的排序器字段顺序与界面部位顺序不同，不按下标推断，忽略废弃的腰带页。
    private static nint ArmorySorter(in ItemOrderModule module, InventoryType type) => type switch
    {
        InventoryType.ArmoryMainHand => (nint)module.ArmouryMainHandSorter,
        InventoryType.ArmoryHead => (nint)module.ArmouryHeadSorter,
        InventoryType.ArmoryBody => (nint)module.ArmouryBodySorter,
        InventoryType.ArmoryHands => (nint)module.ArmouryHandsSorter,
        InventoryType.ArmoryLegs => (nint)module.ArmouryLegsSorter,
        InventoryType.ArmoryFeets => (nint)module.ArmouryFeetSorter,
        InventoryType.ArmoryOffHand => (nint)module.ArmouryOffHandSorter,
        InventoryType.ArmoryEar => (nint)module.ArmouryEarsSorter,
        InventoryType.ArmoryNeck => (nint)module.ArmouryNeckSorter,
        InventoryType.ArmoryWrist => (nint)module.ArmouryWristsSorter,
        InventoryType.ArmoryRings => (nint)module.ArmouryRingsSorter,
        InventoryType.ArmorySoulCrystal => (nint)module.ArmourySoulCrystalSorter,
        _ => 0
    };

    internal static bool TryModule(nint ui, out nint address, out ItemOrderModule module, GameMemoryCopy? copy = null)
    {
        address = 0;
        module = default;
        if (ui == 0)
            return false;
        copy ??= Copy;
        // 读取显式布局元数据；Marshal.OffsetOf 会尝试封送整个 UIModule 并因其原生字段失败。
        // 字段为 internal，按精确版本的 FieldOffset 计算地址；不复制常量、不调用原生虚函数。
        var field = typeof(UIModule).GetField("ItemOrderModule", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var offset = field?.GetCustomAttribute<FieldOffsetAttribute>()?.Value;
        if (field?.FieldType != typeof(ItemOrderModule) || offset is null or < 0
            || offset.Value > sizeof(UIModule) - sizeof(ItemOrderModule)
            || (nuint)ui < 0x10000 || (nuint)ui > 0x7FFFFFFFFFFF - (nuint)sizeof(UIModule))
            return false;
        address = ui + offset.Value;
        return Read(address, out module, copy);
    }
    internal static bool TrySorter(nint sorterAddress, InventoryType type, int pages, int perPage,
        out InventorySlotAddress[] order, GameMemoryCopy? copy = null)
    {
        order = [];
        copy ??= Copy;
        if (!(type == InventoryType.Inventory1 && pages == 4 && perPage == 35
            || type is InventoryType.SaddleBag1 or InventoryType.PremiumSaddleBag1 && pages == 2 && perPage == 35
            || type == InventoryType.RetainerPage1 && pages == 7 && perPage == 25
            || pages == 1 && perPage > 0 && perPage == ArmoryInventory.Capacity((uint)type)))
            return false;
        var count = pages * perPage;
        if (!Read(sorterAddress, out ItemOrderModuleSorter sorter, copy) || !Ready(sorter, type, count, perPage))
            return false;
        var pointers = new nint[count];
        if (!copy((nint)sorter.Items.First, MemoryMarshal.AsBytes(pointers.AsSpan())))
            return false;
        var result = new InventorySlotAddress[count];
        for (var i = 0; i < result.Length; i++)
        {
            if (!Read(pointers[i], out ItemOrderModuleSorterItemEntry entry, copy))
                return false;
            // Items的顺序决定显示位；Index是排序辅助字段，不能当作显示下标。
            result[i] = new(entry.Page, entry.Slot);
        }
        if (!Read(sorterAddress, out ItemOrderModuleSorter after, copy) || !Ready(after, type, count, perPage)
            || after.Items.First != sorter.Items.First || after.Items.Last != sorter.Items.Last)
            return false;
        var verify = new nint[count];
        if (!copy((nint)after.Items.First, MemoryMarshal.AsBytes(verify.AsSpan())))
            return false;
        if (!pointers.SequenceEqual(verify))
            return false;
        for (var i = 0; i < result.Length; i++)
        {
            if (!Read(pointers[i], out ItemOrderModuleSorterItemEntry entry, copy)
                || result[i].Page != entry.Page || result[i].Slot != entry.Slot)
                return false;
        }
        if (result.Any(x => x.Page < 0 || x.Page >= pages || x.Slot < 0 || x.Slot >= perPage) || result.Distinct().Count() != count)
            return false;
        order = result;
        return true;
    }
    private static bool Ready(ItemOrderModuleSorter sorter, InventoryType type, int count, int perPage)
        => sorter.InventoryType == type && sorter.ItemsPerPage == perPage
            && sorter.SortFunctionIndex == -1 && sorter.PercentComplete == 100
            && (nuint)sorter.Items.First >= 0x10000 && (nuint)sorter.Items.Last >= (nuint)sorter.Items.First
            && (nuint)sorter.Items.Last - (nuint)sorter.Items.First == (nuint)count * (nuint)sizeof(nint)
            && (nuint)sorter.Items.End >= (nuint)sorter.Items.Last;

}
