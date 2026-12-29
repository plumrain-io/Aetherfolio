using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace Aetherfolio.Game;

/// <summary>只读当前可见雇员装备窗口；受检双样本，且与按雇员ID保存的游戏装备列表对账。</summary>
internal static unsafe class RetainerEquipmentReader
{
    internal enum ReadStatus
    {
        LayoutUnavailable, ContextUnavailable, ContainerUnavailable, FinderUnavailable,
        OwnerMismatch, ContentsChanged, IdentityChanged, Ready
    }
    internal static bool SupportsLayout(Type item, Type finder, Type inventoryType)
    {
        try
        {
            return item.StructLayoutAttribute is { Value: LayoutKind.Explicit, Size: 0x48 }
                && finder.StructLayoutAttribute is { Value: LayoutKind.Explicit, Size: 0x478 }
                && Field(item, "_materia", 0x28, FixedArray(item, 5, typeof(ushort)))
                && Field(item, "_materiaGrades", 0x32, FixedArray(item, 5, typeof(byte)))
                && Field(finder, "_equippedItemIds", 0, FixedArray(finder, 14, typeof(uint)))
            && Convert.ToUInt32(Enum.Parse(inventoryType, "RetainerEquippedItems"), CultureInfo.InvariantCulture)
                == RetainerEquipmentSnapshot.ContainerId;
        }
        catch { return false; }
    }
    private static Type FixedArray(Type owner, int length, Type element)
        => owner.Assembly.GetType($"FFXIVClientStructs.Interop.Generated.FixedSizeArray{length}`1", true)!
            .MakeGenericType(element);

    private static bool Field(Type type, string name, int offset, Type fieldType)
    {
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return field?.FieldType == fieldType && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == offset;
    }

    internal static readonly bool LayoutVerified = SupportsLayout(typeof(InventoryItem),
        typeof(ItemFinderRetainerInventory), typeof(InventoryType));
    internal static readonly bool StatsVerified = SupportsStats(typeof(InventoryItem));

    internal static bool SupportsStats(Type item)
    {
        var method = item.GetMethod("GetParameterValue", BindingFlags.Public | BindingFlags.Static,
            [typeof(uint), item.MakePointerType(), typeof(bool), typeof(bool), typeof(bool), typeof(bool)]);
        return method?.ReturnType == typeof(uint)
            && method.CustomAttributes.SingleOrDefault(x => x.AttributeType.Name == "MemberFunctionAttribute")
                ?.ConstructorArguments.FirstOrDefault().Value is string signature
            && signature == "E8 ?? ?? ?? ?? 80 7F 5E 01";
    }

    internal static bool TryRead(nint manager, nint ui, InventoryContainerAddress address, DateTimeOffset now,
        out InventoryItem[] items, out RetainerObservation? owner, GameMemoryCopy? copy = null)
        => TryRead(manager, ui, address, now, out items, out owner, out _, copy);

    internal static bool TryRead(nint manager, nint ui, InventoryContainerAddress address, DateTimeOffset now,
        out InventoryItem[] items, out RetainerObservation? owner, out ReadStatus status, GameMemoryCopy? copy = null)
    {
        items = [];
        owner = null;
        copy ??= CheckedGameMemory.Copy;
        status = ReadStatus.LayoutUnavailable;
        if (!LayoutVerified)
            return false;
        status = ReadStatus.ContextUnavailable;
        if (!RetainerInventoryReader.TryObserve(manager, ui, false, now, out var before, copy)
            || before!.ActiveToken == 0 || before.ObjectId is 0 or 0xE0000000)
            return false;
        var containerAt = address(RetainerEquipmentSnapshot.ContainerId);
        status = ReadStatus.ContainerUnavailable;
        if (!Read(containerAt, out var sample, copy))
            return false;
        var equipment = new Dictionary<ulong, uint[]>();
        status = ReadStatus.FinderUnavailable;
        if (!RetainerFinderReader.TryRead(ui, before.Roster.Entries.Where(x => x.Token == before.ActiveToken).ToArray(),
            now, out _, out _, copy, equipment)
            || !equipment.TryGetValue(before.ActiveToken, out var expected) || expected.Length != sample.Length)
            return false;
        // Finder可能编码HQ，也可能仅保存基础ID；只用基础ID核对归属，HQ和镶嵌来自完整实例。
        status = ReadStatus.OwnerMismatch;
        if (sample.Where((x, i) => x.ItemId != expected[i] % 1_000_000).Any())
            return false;
        status = ReadStatus.ContentsChanged;
        if (!Read(containerAt, out var verify, copy)
            || !MemoryMarshal.AsBytes(sample.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(verify.AsSpan()))
            || address(RetainerEquipmentSnapshot.ContainerId) != containerAt)
            return false;
        status = ReadStatus.IdentityChanged;
        if (!RetainerInventoryReader.TryObserve(manager, ui, false, now, out var after, copy)
            || after!.ActiveToken != before.ActiveToken || after.ObjectId != before.ObjectId
            || !before.Roster.SameContents(after.Roster))
            return false;
        items = sample;
        owner = after;
        status = ReadStatus.Ready;
        return true;
    }

    private static bool Read(nint address, out InventoryItem[] items, GameMemoryCopy copy)
    {
        items = [];
        if (!CheckedGameMemory.Read(address, out InventoryContainer before, copy) || !before.IsLoaded
            || (uint)before.Type != RetainerEquipmentSnapshot.ContainerId || before.Size != RetainerEquipmentSnapshot.Capacity
            || before.Items == null)
            return false;
        var sample = new InventoryItem[RetainerEquipmentSnapshot.Capacity];
        if (!copy((nint)before.Items, MemoryMarshal.AsBytes(sample.AsSpan())))
            return false;
        for (var i = 0; i < sample.Length; i++)
        {
            var item = sample[i];
            if (item.IsSymbolic || item.Slot != i || item.Container != before.Type
                || item.Quantity != (item.ItemId == 0 ? 0 : 1)
                || item.ItemId >= 500_000 || (item.Flags & InventoryItem.ItemFlags.Collectable) != 0)
                return false;
            for (var m = 0; m < 5; m++)
                if (item.MateriaGrades[m] > 31 || item.Materia[m] == 0 && item.MateriaGrades[m] != 0
                    || item.ItemId == 0 && item.Materia[m] != 0)
                    return false;
        }
        if (!CheckedGameMemory.Read(address, out InventoryContainer after, copy) || !after.IsLoaded
            || after.Type != before.Type || after.Size != before.Size || after.Items != before.Items)
            return false;
        items = sample;
        return true;
    }
}
