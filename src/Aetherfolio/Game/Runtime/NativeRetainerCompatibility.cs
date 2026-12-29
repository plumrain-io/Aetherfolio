using System.Reflection;
using System.Runtime.InteropServices;

namespace Aetherfolio.Game;

/// <summary>
/// 雇员读取使用独立的结构契约。它不能因为制作记录、成就或其他原生模块的 FFCS
/// 提交变化而整体停用，也不能在未知布局时盲读。
/// </summary>
internal static class NativeRetainerCompatibility
{
    // 排序只是呈现能力；字段不匹配时不能连带关闭名单或库存读取。
    public static bool SupportsDisplayOrder(Type retainerManager)
    {
        try
        {
            return HasLayout(retainerManager, 0x310)
                && HasField(retainerManager, "_displayOrder", 0x2D0,
                    FixedArray(retainerManager.Assembly, 10, typeof(byte)));
        }
        catch
        {
            return false;
        }
    }

    // 名单上的在售数仅用于校准挂单摘要，不能影响实际清单、库存或身份验证。
    public static bool SupportsMarketCounts(Type manager)
    {
        try
        {
            var entry = manager.GetNestedType("Retainer", BindingFlags.Public | BindingFlags.NonPublic);
            return entry is not null && HasLayout(entry, 0x48)
                && HasField(entry, "Available", 0x28, typeof(bool))
                && HasField(entry, "MarketItemCount", 0x31, typeof(byte));
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSupported(Type retainerManager, Type uiModule, Type itemFinderModule,
        Type itemFinderInventory, Type itemOrderModule, Type itemOrderSorter, Type itemOrderEntry,
        Type inventoryManager, Type inventoryContainer, Type inventoryItem, Type inventoryType,
        Type gameInventoryType)
    {
        try
        {
            var retainer = retainerManager.GetNestedType("Retainer",
                BindingFlags.Public | BindingFlags.NonPublic);
            var retainerRows = retainer is null ? null : FixedArray(retainerManager.Assembly, 10, retainer);
            var finderRows = FixedArray(retainerManager.Assembly, 175, typeof(uint));
            var finderCounts = FixedArray(retainerManager.Assembly, 175, typeof(ushort));
            var finderCrystals = FixedArray(retainerManager.Assembly, 18, typeof(ushort));
            var updatedOwners = typeof(FFXIVClientStructs.STD.StdList<>).MakeGenericType(typeof(ulong));
            var finderInventoryPointer = typeof(FFXIVClientStructs.Interop.Pointer<>).MakeGenericType(itemFinderInventory);
            var finderInventoryMap = typeof(FFXIVClientStructs.STD.StdMap<,>)
                .MakeGenericType(typeof(ulong), finderInventoryPointer);
            var sorterPointer = typeof(FFXIVClientStructs.Interop.Pointer<>).MakeGenericType(itemOrderSorter);
            var sorterMap = typeof(FFXIVClientStructs.STD.StdMap<,>)
                .MakeGenericType(typeof(ulong), sorterPointer);
            var sorterEntryPointer = typeof(FFXIVClientStructs.Interop.Pointer<>).MakeGenericType(itemOrderEntry);
            var sorterEntries = typeof(FFXIVClientStructs.STD.StdVector<>).MakeGenericType(sorterEntryPointer);
            return HasLayout(retainerManager, 0x310)
                && HasField(retainerManager, "IsReady", 0x2DA, typeof(bool))
                && HasField(retainerManager, "LastSelectedRetainerId", 0x2E0, typeof(ulong))
                && HasField(retainerManager, "RetainerObjectId", 0x2E8, typeof(uint))
                && HasField(retainerManager, "_retainers", 0x00, retainerRows!)
                && retainer is not null
                && HasLayout(retainer, 0x48)
                && HasField(retainer, "RetainerId", 0x00, typeof(ulong))
                && HasField(retainer, "ClassJob", 0x29, typeof(byte))
                && HasField(retainer, "Level", 0x2A, typeof(byte))
                && HasInstance(retainerManager, "48 8D 0D ?? ?? ?? ?? 48 8B 18")
                && HasLayout(uiModule, 0xFFBA0 - 0x10)
                && HasField(uiModule, "ItemOrderModule", 0x8F938, itemOrderModule)
                && HasField(uiModule, "ItemFinderModule", 0x8FA18, itemFinderModule)
                && HasLayout(itemFinderModule, 0x1A10)
                && HasField(itemFinderModule, "UpdatedRetainerIds", 0xB0, updatedOwners)
                && HasField(itemFinderModule, "RetainerInventories", 0xC0, finderInventoryMap)
                && HasLayout(itemFinderInventory, 0x478)
                && HasField(itemFinderInventory, "_itemIds", 0x38, finderRows)
                && HasField(itemFinderInventory, "_itemCount", 0x2F4, finderCounts)
                && HasField(itemFinderInventory, "_crystalQuantities", 0x452, finderCrystals)
                && HasLayout(itemOrderModule, 0xE0)
                && HasField(itemOrderModule, "ActiveRetainerId", 0xB8, typeof(ulong))
                && HasField(itemOrderModule, "RetainerSorter", 0xC0, sorterMap)
                && HasLayout(itemOrderSorter, 0x68)
                && HasField(itemOrderSorter, "Items", 0x08, sorterEntries)
                && HasField(itemOrderSorter, "ItemsPerPage", 0x28, typeof(int))
                && HasField(itemOrderSorter, "SortFunctionIndex", 0x38, typeof(int))
                && HasField(itemOrderSorter, "PercentComplete", 0x3C, typeof(int))
                && HasLayout(itemOrderEntry, 0xC)
                && HasField(itemOrderEntry, "Page", 0x00, typeof(ushort))
                && HasField(itemOrderEntry, "Slot", 0x02, typeof(ushort))
                && NativeInventoryCompatibility.IsSupported(inventoryManager, inventoryContainer,
                    inventoryItem, inventoryType, gameInventoryType);
        }
        catch
        {
            return false;
        }
    }

    private static bool HasLayout(Type? type, int expectedSize)
        => type?.StructLayoutAttribute is { Value: LayoutKind.Explicit, Size: var size }
            && size == expectedSize;

    private static bool HasField(Type type, string name, int expectedOffset, Type expectedType)
    {
        var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return field?.FieldType == expectedType
            && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == expectedOffset;
    }

    private static Type FixedArray(Assembly assembly, int count, Type element)
        => assembly.GetType($"FFXIVClientStructs.Interop.Generated.FixedSizeArray{count}`1", throwOnError: true)!
            .MakeGenericType(element);

    private static bool HasInstance(Type type, string signature)
    {
        var method = type.GetMethod("Instance", BindingFlags.Public | BindingFlags.Static, []);
        if (method?.ReturnType != type.MakePointerType() || method.GetParameters().Length != 0)
            return false;
        var attribute = method.CustomAttributes.SingleOrDefault(x => x.AttributeType.Name == "StaticAddressAttribute");
        if (attribute is null || attribute.ConstructorArguments.Count != 3
            || attribute.ConstructorArguments[0].Value is not string actual
            || actual != signature
            || attribute.ConstructorArguments[2].Value is not bool indirect
            || indirect)
            return false;
        var relativeOffset = attribute.ConstructorArguments[1];
        return relativeOffset.Value is ushort offset ? offset == 3
            : relativeOffset.Value is IReadOnlyCollection<CustomAttributeTypedArgument> offsets
                && offsets.Count == 1 && offsets.Single().Value is ushort value && value == 3;
    }
}
