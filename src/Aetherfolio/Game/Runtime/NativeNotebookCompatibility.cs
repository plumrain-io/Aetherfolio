using System.Reflection;

namespace Aetherfolio.Game;

/// <summary>只核验实际调用的实例成员契约；布局另由NotebookAgentReader按动作检查。</summary>
internal static class NativeNotebookCompatibility
{
    public static bool SupportsCrafting(Type agent)
        => HasAction(agent, "OpenRecipeByRecipeIdInternal", typeof(uint),
            "48 89 5C 24 ?? 57 48 83 EC 30 83 B9 ?? ?? ?? ?? ?? 8B FA 48 8B D9 0F 85 ?? ?? ?? ?? 83 B9 ?? ?? ?? ?? ?? 0F 85 ?? ?? ?? ?? 83 B9 ?? ?? ?? ?? ??");

    public static bool SupportsGathering(Type agent)
        => HasAction(agent, "OpenGatherableByItemId", typeof(ushort),
            "E8 ?? ?? ?? ?? E9 ?? ?? ?? ?? 48 83 F8 08");

    private static bool HasAction(Type type, string name, Type parameterType, string signature)
    {
        try
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, [parameterType]);
            return method?.ReturnType == typeof(void)
                && !method.IsGenericMethod
                && method.GetParameters() is [var parameter] && parameter.ParameterType == parameterType
                && method.CustomAttributes.SingleOrDefault(x => x.AttributeType.Name == "MemberFunctionAttribute")
                    ?.ConstructorArguments.FirstOrDefault().Value is string actual
                && actual == signature;
        }
        catch
        {
            return false;
        }
    }
}
