using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.STD;

using Gear = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule;

namespace Aetherfolio.Game;

/// <summary>收藏柜和套装登记独立门禁。只检查实际使用的布局与只读查询，不依赖雇员操作契约。</summary>
internal static unsafe class NativeCollectionCompatibility
{
    internal const int CabinetOffset = 0x1688;
    internal const int GearOffset = 0x83058;
    private static bool Size(Type type, int size) => type.StructLayoutAttribute is { Value: LayoutKind.Explicit } l && l.Size == size;
    private static bool Field(Type type, string name, int offset, Type expected)
        => type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is { } f
            && f.FieldType == expected && f.GetCustomAttribute<FieldOffsetAttribute>()?.Value == offset;

    internal static bool CabinetSupported(Type ui, Type cabinet, Type addon)
    {
        try
        {
            var instance = ui.GetMethod("Instance", BindingFlags.Static | BindingFlags.Public, Type.EmptyTypes);
            var signature = instance?.CustomAttributes.SingleOrDefault(a => a.AttributeType.Name == "StaticAddressAttribute");
            var lookup = cabinet.GetMethod("IsItemInCabinet", [typeof(uint)]);
            return Size(ui, 0x1A400) && Field(ui, "Cabinet", CabinetOffset, typeof(Cabinet))
                && instance?.ReturnType == typeof(UIState*) && signature?.ConstructorArguments.Count == 3
                && signature.ConstructorArguments[0].Value is "48 8D 0D ?? ?? ?? ?? 45 33 C0 BA ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 0D ?? ?? ?? ?? BA"
                && signature.ConstructorArguments[1].Value is (ushort)3 && signature.ConstructorArguments[2].Value is false
                && Size(cabinet, 0x20) && Field(cabinet, "State", 0, typeof(Cabinet.CabinetState))
                && Enum.GetUnderlyingType(typeof(Cabinet.CabinetState)) == typeof(int)
            && Convert.ToInt32(Enum.Parse<Cabinet.CabinetState>("Loaded"), CultureInfo.InvariantCulture) == 2
                && Field(cabinet, "UnlockedItems", 8, typeof(StdVector<byte>)) && sizeof(StdVector<byte>) == 24
                && lookup is { IsStatic: false, IsGenericMethod: false } && lookup.ReturnType == typeof(bool)
                && lookup.CustomAttributes.SingleOrDefault(a => a.AttributeType.Name == "MemberFunctionAttribute")
                    ?.ConstructorArguments.FirstOrDefault().Value is "E8 ?? ?? ?? ?? 84 C0 75 0F 85 DB"
                && Size(addon, 0x238) && Field(addon, "Id", 0x1E4, typeof(ushort))
                && Field(addon, "Flags1A1", 0x1A1, typeof(byte)) && Field(addon, "Flags198", 0x198, typeof(uint))
                && addon.GetProperty("IsVisible")?.PropertyType == typeof(bool)
                && addon.GetProperty("IsReady")?.PropertyType == typeof(bool);
        }
        catch { return false; }
    }

    internal static bool GearSupported(Type ui, Type module)
    {
        try
        {
            return Size(ui, 0xFFB90) && Field(ui, "RaptureGearsetModule", GearOffset, typeof(Gear))
                && Size(module, 0xB748) && Field(module, "CharacterContentId", 8, typeof(ulong))
                && Field(module, "UIModulePtr", 0x48, typeof(UIModule*))
                && ArrayField(module, "_entries", 0x50, typeof(Gear.GearsetEntry), 100)
                && Size(typeof(Gear.GearsetEntry), 0x1C4)
                && Field(typeof(Gear.GearsetEntry), "Id", 0, typeof(byte))
                && Field(typeof(Gear.GearsetEntry), "Flags", 0x37, typeof(Gear.GearsetFlag))
                && Enum.GetUnderlyingType(typeof(Gear.GearsetFlag)) == typeof(byte)
            && Convert.ToByte(Enum.Parse<Gear.GearsetFlag>("Exists"), CultureInfo.InvariantCulture) == 1
                && ArrayField(typeof(Gear.GearsetEntry), "_items", 0x38, typeof(Gear.GearsetItem), 14)
                && Size(typeof(Gear.GearsetItem), 0x1C) && Field(typeof(Gear.GearsetItem), "ItemId", 0, typeof(uint));
        }
        catch { return false; }
    }

    private static bool ArrayField(Type type, string name, int offset, Type element, int count)
    {
        var field = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        return field?.GetCustomAttribute<FieldOffsetAttribute>()?.Value == offset
            && field.FieldType.GetGenericArguments().SequenceEqual([element])
            && field.FieldType.GetCustomAttribute<System.Runtime.CompilerServices.InlineArrayAttribute>()?.Length == count;
    }
}
