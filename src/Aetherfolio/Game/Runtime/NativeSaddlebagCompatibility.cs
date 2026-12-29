using System.Reflection;
using System.Runtime.InteropServices;

namespace Aetherfolio.Game;

/// <summary>
/// The saddlebag reader needs its own layout contract. A change to an unrelated FFCS
/// module must not disable two checked, read-only saddlebag containers.
/// </summary>
internal static class NativeSaddlebagCompatibility
{
    public static bool IsSupported(Type uiModule, Type orderModule, Type sorter, Type entry,
        Type addon, Type inventoryManager, Type inventoryContainer, Type inventoryItem,
        Type inventoryType, Type gameInventoryType)
    {
        try
        {
            return NativeInventoryCompatibility.IsSupported(inventoryManager, inventoryContainer,
                    inventoryItem, inventoryType, gameInventoryType)
                && NativeItemOrderCompatibility.SupportsSaddlebags(uiModule, orderModule, sorter, entry, inventoryType)
                && HasLayout(addon, 0x238)
                && HasField(addon, "Flags198", 0x198, typeof(uint))
                && addon.GetProperty("IsVisible")?.PropertyType == typeof(bool);
        }
        catch
        {
            return false;
        }
    }

    private static bool HasLayout(Type type, int size)
        => type.StructLayoutAttribute is { Value: LayoutKind.Explicit, Size: var actual } && actual == size;

    private static bool HasField(Type type, string name, int offset, Type fieldType)
    {
        var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return field?.FieldType == fieldType
            && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == offset;
    }

}
