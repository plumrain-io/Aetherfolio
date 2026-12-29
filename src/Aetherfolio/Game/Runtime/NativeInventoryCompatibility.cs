using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Aetherfolio.Game;

internal static class NativeInventoryCompatibility
{
    private const string InventoryInstanceSignature = "48 8D 0D ?? ?? ?? ?? 81 C2";
    private const string GetInventoryContainerSignature = "E8 ?? ?? ?? ?? 88 58 18";

    public static bool IsSupported(
        Type inventoryManager,
        Type inventoryContainer,
        Type inventoryItem,
        Type inventoryType,
        Type gameInventoryType)
    {
        try
        {
            return HasLayout(inventoryManager, 0x3730)
                && HasField(inventoryManager, "Inventories", 0x1E08, inventoryContainer.MakePointerType())
                && HasInteropMethod(inventoryManager, "Instance", inventoryManager.MakePointerType(), [],
                    "StaticAddressAttribute", InventoryInstanceSignature)
                && HasInteropMethod(inventoryManager, "GetInventoryContainer", inventoryContainer.MakePointerType(),
                    [inventoryType], "MemberFunctionAttribute", GetInventoryContainerSignature)
                && HasLayout(inventoryContainer, 0x20)
                && HasField(inventoryContainer, "Items", 0x08, inventoryItem.MakePointerType())
                && HasField(inventoryContainer, "Type", 0x10, inventoryType)
                && HasField(inventoryContainer, "Size", 0x14, typeof(int))
                && HasField(inventoryContainer, "IsLoaded", 0x18, typeof(bool))
                && HasLayout(inventoryItem, 0x48)
                && HasField(inventoryItem, "Container", 0x08, inventoryType)
                && HasField(inventoryItem, "Slot", 0x0C, typeof(short))
                && HasField(inventoryItem, "IsSymbolic", 0x0E, typeof(bool))
                && HasField(inventoryItem, "ItemId", 0x10, typeof(uint))
                && HasField(inventoryItem, "Quantity", 0x14, typeof(int))
                && HasField(inventoryItem, "Flags", 0x1C,
                    inventoryItem.GetNestedType("ItemFlags", BindingFlags.Public | BindingFlags.NonPublic)!)
                && HasInventoryTypes(inventoryType)
                && HasInventoryTypes(gameInventoryType);
        }
        catch
        {
            return false;
        }
    }

    private static bool HasLayout(Type type, int expectedSize)
        => type.StructLayoutAttribute is { Value: LayoutKind.Explicit, Size: var size }
            && size == expectedSize;

    private static bool HasField(Type type, string name, int expectedOffset, Type expectedType)
    {
        var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return field is not null
            && field.FieldType == expectedType
            && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == expectedOffset;
    }

    private static bool HasInteropMethod(Type type, string name, Type returnType, Type[] parameterTypes,
        string attributeName, string expectedSignature)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        return type.GetMethods(flags).Any(method =>
        {
            if (method.Name != name || method.ReturnType != returnType)
                return false;

            var parameters = method.GetParameters();
            if (parameters.Length != parameterTypes.Length
                || parameters.Where((parameter, index) => parameter.ParameterType != parameterTypes[index]).Any())
                return false;

            var attribute = method.CustomAttributes.FirstOrDefault(candidate => candidate.AttributeType.Name == attributeName);
            return attribute?.ConstructorArguments.FirstOrDefault().Value is string signature
                && string.Equals(signature, expectedSignature, StringComparison.Ordinal);
        });
    }

    // 身上装备与兵装库分别核验；不依赖雇员装备容器。
    public static bool SupportsEquipped(Type type)
        => type.IsEnum && Enum.GetUnderlyingType(type) == typeof(uint)
            && Enum.TryParse(type, "EquippedItems", out var value)
            && Convert.ToUInt32(value, CultureInfo.InvariantCulture) == Aetherfolio.Core.EquippedInventory.ContainerId;

    // 兵装库只使用 FFCS 枚举调用既有容器读取函数，不依赖 Dalamud 的包装枚举。
    public static bool SupportsArmory(Type type)
    {
        try
        {
            return type.IsEnum && Enum.GetUnderlyingType(type) == typeof(uint)
                && EnumValue(type, "ArmoryOffHand", 3200) && EnumValue(type, "ArmoryHead", 3201)
                && EnumValue(type, "ArmoryBody", 3202) && EnumValue(type, "ArmoryHands", 3203)
                && EnumValue(type, "ArmoryLegs", 3205) && EnumValue(type, "ArmoryFeets", 3206)
                && EnumValue(type, "ArmoryEar", 3207) && EnumValue(type, "ArmoryNeck", 3208)
                && EnumValue(type, "ArmoryWrist", 3209) && EnumValue(type, "ArmoryRings", 3300)
                && EnumValue(type, "ArmorySoulCrystal", 3400) && EnumValue(type, "ArmoryMainHand", 3500);
        }
        catch
        {
            return false;
        }
    }

    private static bool HasInventoryTypes(Type type)
        => type.IsEnum
            && Enum.GetUnderlyingType(type) == typeof(uint)
            && EnumValue(type, "Inventory1", 0)
            && EnumValue(type, "Inventory2", 1)
            && EnumValue(type, "Inventory3", 2)
            && EnumValue(type, "Inventory4", 3)
            && EnumValue(type, "Crystals", 2001);

    private static bool EnumValue(Type type, string name, uint expected)
        => Convert.ToUInt32(Enum.Parse(type, name), CultureInfo.InvariantCulture) == expected;
}
