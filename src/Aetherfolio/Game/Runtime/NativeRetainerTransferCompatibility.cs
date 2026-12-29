using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Aetherfolio.Game;

internal static unsafe class NativeRetainerTransferCompatibility
{
    private static bool Field<T>(string name, int offset, Type type) => typeof(T)
        .GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) is { } field
        && field.FieldType == type && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == offset;

    internal static readonly bool Supported = sizeof(AgentInventoryContext) == 0x798
        && sizeof(AgentInterface) == 0x28 && (uint)AgentId.InventoryContext == 10 && (uint)AgentId.Retainer == 70
        && Field<AgentInventoryContext>(nameof(AgentInventoryContext.OwnerAddonId), 0x6C8, typeof(uint))
        && Field<AgentInventoryContext>(nameof(AgentInventoryContext.TargetInventoryId), 0x6D0, typeof(InventoryType))
        && Field<AgentInventoryContext>(nameof(AgentInventoryContext.TargetInventorySlotId), 0x6D4, typeof(int))
        && Field<AgentInventoryContext>(nameof(AgentInventoryContext.ContextItemDisabledMask), 0x6AC, typeof(uint))
        && EventParamsSupported()
        && Field<AgentInterface>(nameof(AgentInterface.AddonId), 0x20, typeof(uint))
        && Field<AtkValue>(nameof(AtkValue.UInt), 8, typeof(uint))
        && Field<AtkValue>(nameof(AtkValue.Bool), 8, typeof(bool))
        && sizeof(AgentInventoryContext.ContextCallbackInfo) == 0x20
        && Field<AgentInventoryContext.ContextCallbackInfo>(nameof(AgentInventoryContext.ContextCallbackInfo.LabelId), 0, typeof(uint))
        && typeof(AgentInventoryContext).GetMethod("OpenForItemSlot", [typeof(InventoryType), typeof(int), typeof(int), typeof(uint)])
            ?.CustomAttributes.Any(x => x.AttributeType.Name == "MemberFunctionAttribute"
                && x.ConstructorArguments[0].Value as string == "83 B9 ?? ?? ?? ?? ?? 7E ?? 39 91") == true;

    private static bool EventParamsSupported()
    {
        var field = typeof(AgentInventoryContext).GetField("_eventParams", BindingFlags.Instance | BindingFlags.NonPublic);
        var type = field?.FieldType;
        if (field?.GetCustomAttribute<FieldOffsetAttribute>()?.Value != 0x38
            || type is null || type.Assembly != typeof(AtkValue).Assembly || !type.IsValueType || !type.IsGenericType
            || type.GetGenericTypeDefinition().FullName != "FFXIVClientStructs.Interop.Generated.FixedSizeArray98`1"
            || type.GetGenericArguments() is not [var element] || element != typeof(AtkValue)
            || !type.IsLayoutSequential || type.StructLayoutAttribute?.Size != 0
            || type.GetCustomAttribute<InlineArrayAttribute>()?.Length != 98)
            return false;
        var fields = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return fields is [{ FieldType: var fieldType }] && fieldType == typeof(AtkValue)
            && sizeof(AtkValue) == 0x10 && 0x38 + 98 * sizeof(AtkValue) == 0x658;
    }

    internal static readonly bool TalkSupported = sizeof(AtkEvent) == 0x30 && sizeof(AtkEventData) == 0x28
        && typeof(AtkStage).StructLayoutAttribute?.Size == 0x75EA8
        && Field<AtkEvent>(nameof(AtkEvent.Listener), 0x10, typeof(AtkEventListener*))
        && Field<AtkEvent>(nameof(AtkEvent.Target), 0x8, typeof(AtkEventTarget*))
        && Field<AtkEvent>(nameof(AtkEvent.State), 0x28, typeof(AtkEventState))
        && Field<AtkStage>("AtkEventTarget", 0, typeof(AtkEventTarget))
        && typeof(AtkStage).GetMethod("Instance")?.CustomAttributes.Any(x => x.AttributeType.Name == "StaticAddressAttribute"
            && x.ConstructorArguments[0].Value as string == "48 8B 05 ?? ?? ?? ?? 4C 8B 40 18 45 8B 40 18") == true
        && typeof(AtkEventListener).GetMethod("ReceiveEvent")?.CustomAttributes.Any(x =>
            x.AttributeType.Name == "VirtualFunctionAttribute"
            && Convert.ToInt32(x.ConstructorArguments[0].Value, CultureInfo.InvariantCulture) == 2) == true;
}
