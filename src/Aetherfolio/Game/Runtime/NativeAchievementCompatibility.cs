using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Aetherfolio.Game;

/// <summary>只核验成就请求、共享计数槽及回复观察所依赖的原生契约。</summary>
internal static class NativeAchievementCompatibility
{
    public static bool SupportsListRequest(Type achievement, Type playerState)
    {
        try
        {
            var state = achievement.GetField("State")?.FieldType;
            return HasLayout(achievement, 0x848)
                && state is not null
                && HasStateValues(state)
                && HasField(achievement, "State", 0x08, state)
                && HasInstance(achievement, "48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 04 30 FF C3")
                && HasMember(achievement, "RequestCompletedAchievements", [],
                    typeof(void), "E8 ?? ?? ?? ?? 8B C3 48 8B 5C 24 ?? 48 8B 74 24 ?? 48 83 C4 20 5F C3 83 F8 02")
                && SupportsPlayerState(playerState);
        }
        catch
        {
            return false;
        }
    }

    public static bool SupportsProgressRequest(Type achievement, Type playerState)
    {
        try
        {
            var state = achievement.GetField("ProgressRequestState")?.FieldType;
            return HasLayout(achievement, 0x848)
                && state is not null
                && HasStateValues(state)
                && HasInstance(achievement, "48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 04 30 FF C3")
                && HasField(achievement, "ProgressRequestState", 0x230, state)
                && HasField(achievement, "ProgressAchievementId", 0x234, typeof(uint))
                && HasField(achievement, "ProgressCurrent", 0x238, typeof(uint))
                && HasField(achievement, "ProgressMax", 0x23C, typeof(uint))
                && HasMember(achievement, "RequestAchievementProgress", [typeof(uint)],
                    typeof(void), "E8 ?? ?? ?? ?? 41 C6 44 24 ?? ?? E9 ?? ?? ?? ?? 48 8D 4F ?? E8 ?? ?? ?? ?? 88 43")
                && HasMember(achievement, "ReceiveAchievementProgress", [typeof(uint), typeof(uint), typeof(uint)],
                    typeof(void), "C7 81 ?? ?? ?? ?? ?? ?? ?? ?? 89 91 ?? ?? ?? ?? 44 89 81")
                && SupportsPlayerState(playerState);
        }
        catch
        {
            return false;
        }
    }

    private static bool SupportsPlayerState(Type playerState)
        => HasLayout(playerState, 0x928)
            && HasField(playerState, "IsLoaded", 0x00, typeof(bool))
            && HasInstance(playerState, "48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 84 C0 75 06 F6 43 18 02");

    private static bool HasLayout(Type type, int expectedSize)
        => type.StructLayoutAttribute is { Value: LayoutKind.Explicit, Size: var size }
            && size == expectedSize;

    private static bool HasField(Type type, string name, int offset, Type fieldType)
    {
        var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public);
        return field?.FieldType == fieldType
            && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == offset;
    }

    private static bool HasStateValues(Type type)
        => type.IsEnum
            && Enum.GetUnderlyingType(type) == typeof(int)
            && Convert.ToInt32(Enum.Parse(type, "Invalid"), CultureInfo.InvariantCulture) == 0
            && Convert.ToInt32(Enum.Parse(type, "Requested"), CultureInfo.InvariantCulture) == 1
            && Convert.ToInt32(Enum.Parse(type, "Loaded"), CultureInfo.InvariantCulture) == 2;

    private static bool HasInstance(Type type, string signature)
    {
        var method = type.GetMethod("Instance", BindingFlags.Public | BindingFlags.Static, []);
        if (method?.ReturnType != type.MakePointerType() || method.GetParameters().Length != 0 || method.IsGenericMethod)
            return false;
        var attribute = method.CustomAttributes.SingleOrDefault(x => x.AttributeType.Name == "StaticAddressAttribute");
        if (attribute is null || attribute.ConstructorArguments.Count != 3
            || attribute.ConstructorArguments[0].Value is not string actual
            || actual != signature || attribute.ConstructorArguments[2].Value is not false)
            return false;
        var relativeOffset = attribute.ConstructorArguments[1];
        return relativeOffset.Value is ushort offset ? offset == 3
            : relativeOffset.Value is IReadOnlyCollection<CustomAttributeTypedArgument> offsets
                && offsets.Count == 1 && offsets.Single().Value is ushort value && value == 3;
    }

    private static bool HasMember(Type type, string name, Type[] parameters, Type returnType, string signature)
    {
        var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, parameters);
        return method?.ReturnType == returnType
            && !method.IsGenericMethod
            && method.GetParameters().Select(x => x.ParameterType).SequenceEqual(parameters)
            && method.CustomAttributes.SingleOrDefault(x => x.AttributeType.Name == "MemberFunctionAttribute")
                ?.ConstructorArguments.FirstOrDefault().Value is string actual
            && actual == signature;
    }
}
