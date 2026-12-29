using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

using FFXIVClientStructs.Interop;
using FFXIVClientStructs.STD;

namespace Aetherfolio.Game;

/// <summary>Check only the item-order fields used by read-only bag, armory and saddlebag mapping.</summary>
internal static class NativeItemOrderCompatibility
{
    public static bool SupportsBackpack(Type ui, Type module, Type sorter, Type entry, Type inventoryType)
    {
        try
        {
            return SupportsCommon(ui, module, sorter, entry, inventoryType)
                && HasField(module, "InventorySorter", 0x48, sorter.MakePointerType())
                && EnumValue(inventoryType, "Inventory1", 0)
                && EnumValue(inventoryType, "Inventory2", 1)
                && EnumValue(inventoryType, "Inventory3", 2)
                && EnumValue(inventoryType, "Inventory4", 3);
        }
        catch
        {
            return false;
        }
    }

    public static bool SupportsArmory(Type ui, Type module, Type sorter, Type entry, Type inventoryType)
    {
        try
        {
            var pointer = sorter.MakePointerType();
            return SupportsCommon(ui, module, sorter, entry, inventoryType)
                && NativeInventoryCompatibility.SupportsArmory(inventoryType)
                && HasField(module, "ArmouryMainHandSorter", 0x50, pointer)
                && HasField(module, "ArmouryHeadSorter", 0x58, pointer)
                && HasField(module, "ArmouryBodySorter", 0x60, pointer)
                && HasField(module, "ArmouryHandsSorter", 0x68, pointer)
                && HasField(module, "ArmouryLegsSorter", 0x70, pointer)
                && HasField(module, "ArmouryFeetSorter", 0x78, pointer)
                && HasField(module, "ArmouryOffHandSorter", 0x80, pointer)
                && HasField(module, "ArmouryEarsSorter", 0x88, pointer)
                && HasField(module, "ArmouryNeckSorter", 0x90, pointer)
                && HasField(module, "ArmouryWristsSorter", 0x98, pointer)
                && HasField(module, "ArmouryRingsSorter", 0xA0, pointer)
                && HasField(module, "ArmourySoulCrystalSorter", 0xA8, pointer);
        }
        catch
        {
            return false;
        }
    }

    public static bool SupportsSaddlebags(Type ui, Type module, Type sorter, Type entry, Type inventoryType)
    {
        try
        {
            return SupportsCommon(ui, module, sorter, entry, inventoryType)
                && HasField(module, "SaddleBagSorter", 0xD0, sorter.MakePointerType())
                && HasField(module, "PremiumSaddleBagSorter", 0xD8, sorter.MakePointerType())
                && EnumValue(inventoryType, "SaddleBag1", 4000)
                && EnumValue(inventoryType, "SaddleBag2", 4001)
                && EnumValue(inventoryType, "PremiumSaddleBag1", 4100)
                && EnumValue(inventoryType, "PremiumSaddleBag2", 4101);
        }
        catch
        {
            return false;
        }
    }

    private static bool SupportsCommon(Type ui, Type module, Type sorter, Type entry, Type inventoryType)
    {
        var entries = typeof(StdVector<>).MakeGenericType(typeof(Pointer<>).MakeGenericType(entry));
        return HasLayout(ui, 0xFFBA0 - 0x10)
            && HasField(ui, "ItemOrderModule", 0x8F938, module)
            && HasLayout(module, 0xE0)
            && HasLayout(sorter, 0x68)
            && HasField(sorter, "InventoryType", 0x00, inventoryType)
            && HasField(sorter, "Items", 0x08, entries)
            && HasField(sorter, "ItemsPerPage", 0x28, typeof(int))
            && HasField(sorter, "SortFunctionIndex", 0x38, typeof(int))
            && HasField(sorter, "PercentComplete", 0x3C, typeof(int))
            && HasLayout(entry, 0xC)
            && HasField(entry, "Page", 0x00, typeof(ushort))
            && HasField(entry, "Slot", 0x02, typeof(ushort));
    }

    private static bool HasLayout(Type type, int size)
        => type.StructLayoutAttribute is { Value: LayoutKind.Explicit, Size: var actual } && actual == size;

    private static bool HasField(Type type, string name, int offset, Type fieldType)
    {
        var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return field?.FieldType == fieldType
            && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == offset;
    }

    private static bool EnumValue(Type type, string name, uint expected)
        => type.IsEnum && Convert.ToUInt32(Enum.Parse(type, name), CultureInfo.InvariantCulture) == expected;
}
