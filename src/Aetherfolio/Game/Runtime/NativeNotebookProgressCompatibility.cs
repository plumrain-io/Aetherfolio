using System.Reflection;

namespace Aetherfolio.Game;

/// <summary>记录查询只调用静态入口，不解引用QuestManager布局；两种能力分别核验。</summary>
internal static class NativeNotebookProgressCompatibility
{
    public static bool SupportsRecipes(Type questManager)
        => HasQuery(questManager, "IsRecipeComplete", typeof(uint), "40 53 48 83 EC 20 8B D9 81 F9");

    public static bool SupportsGathering(Type questManager)
        => HasQuery(questManager, "IsGatheringItemGathered", typeof(ushort),
            "E8 ?? ?? ?? ?? 88 85 ?? ?? ?? ?? 41 BC ?? ?? ?? ?? B8");

    private static bool HasQuery(Type type, string name, Type parameterType, string signature)
    {
        try
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, [parameterType]);
            return method?.ReturnType == typeof(bool)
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
