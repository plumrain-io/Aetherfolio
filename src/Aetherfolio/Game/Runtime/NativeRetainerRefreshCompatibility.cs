using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Aetherfolio.Game;

/// <summary>主动雇员遍历的独立UI契约，失效只关闭该入口，不影响被动库存采集。</summary>
internal static unsafe class NativeRetainerRefreshCompatibility
{
    public static bool IsSupported(Type unit, Type menu, Type popup, Type value)
    {
        try
        {
            return Size(unit, 0x238) && Size(menu, 0x2C0) && Size(popup, 0x68) && Size(value, 0x10)
                && Field(unit, "AtkValues", 0x178, typeof(AtkValue*))
                && Field(unit, "AtkValuesCount", 0x1E2, typeof(ushort))
                && Field(unit, "Id", 0x1E4, typeof(ushort))
                && Field(unit, "Flags1A1", 0x1A1, typeof(byte))
                && Field(unit, "Flags198", 0x198, typeof(uint))
                && Field(menu, "PopupMenu", 0x238, typeof(AddonSelectString.PopupMenuDerive))
                && Field(popup, "EntryNames", 0x10, typeof(InteropGenerator.Runtime.CStringPointer*))
                && Field(popup, "EntryCount", 0x4C, typeof(int))
                && Field(value, "Type", 0, typeof(AtkValueType))
                && Field(value, "Int", 8, typeof(int))
                && Field(value, "String", 8, typeof(InteropGenerator.Runtime.CStringPointer))
                && (int)AtkValueType.Bool == 2 && (int)AtkValueType.Int == 3
                && (int)AtkValueType.UInt == 5 && (int)AtkValueType.String == 8
                && (int)AtkValueType.ConstString == 10 && (int)AtkValueType.ManagedString == 40
                && Callback(unit) && Size(typeof(AgentInterface), 0x28)
                && Field(typeof(AgentInterface), nameof(AgentInterface.AddonId), 0x20, typeof(uint))
                && (uint)AgentId.Retainer == 70
                && typeof(AgentInterface).GetMethod("Hide", Type.EmptyTypes)?.ReturnType == typeof(void)
                && typeof(AgentInterface).GetMethod("Hide", Type.EmptyTypes)?.CustomAttributes.Any(x =>
                    x.AttributeType.Name == "VirtualFunctionAttribute"
                    && Convert.ToInt32(x.ConstructorArguments[0].Value, CultureInfo.InvariantCulture) == 5) == true;
        }
        catch
        {
            return false;
        }
    }

    private static bool Size(Type type, int size) => type.StructLayoutAttribute is { Value: LayoutKind.Explicit } layout
        && layout.Size == size;
    private static bool Field(Type type, string name, int offset, Type expected)
        => type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is { } field
            && field.FieldType == expected && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == offset;
    private static bool Callback(Type unit)
    {
        var method = unit.GetMethod("FireCallback", [typeof(uint), typeof(AtkValue*), typeof(bool)]);
        return method?.ReturnType == typeof(bool) && method.CustomAttributes.Any(x =>
            x.AttributeType.Name == "MemberFunctionAttribute" && x.ConstructorArguments.Count > 0
            && x.ConstructorArguments[0].Value is string pattern && pattern == "E8 ?? ?? ?? ?? 0F B6 E8 8B 44 24 20");
    }
}
