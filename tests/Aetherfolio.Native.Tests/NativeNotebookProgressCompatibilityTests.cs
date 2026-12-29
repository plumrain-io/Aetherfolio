using System.Reflection;
using System.Reflection.Emit;

using Aetherfolio.Game;

using InteropGenerator.Runtime.Attributes;

using QuestManager = FFXIVClientStructs.FFXIV.Client.Game.QuestManager;

internal static class NativeNotebookProgressCompatibilityTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Notebook progress compatibility assertion failed.");
    }

    private static Type QueryContract(string name, string? signature, Type? parameter = null, Type? result = null, bool isStatic = true)
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new("NotebookContract" + Guid.NewGuid().ToString("N")),
            AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("Contract");
        var type = module.DefineType("Queries", TypeAttributes.Public);
        var method = type.DefineMethod(name, MethodAttributes.Public | (isStatic ? MethodAttributes.Static : 0),
            result ?? typeof(bool), [parameter ?? (name == "IsRecipeComplete" ? typeof(uint) : typeof(ushort))]);
        if (signature is not null)
        {
            method.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(MemberFunctionAttribute).GetConstructor([typeof(string)])!,
                [signature]));
        }
        var il = method.GetILGenerator();
        if (result != typeof(void))
            il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        return type.CreateType()!;
    }

    public static void Register(Action<string, Action> test)
    {
        const string recipeSignature = "40 53 48 83 EC 20 8B D9 81 F9";
        const string gatheringSignature = "E8 ?? ?? ?? ?? 88 85 ?? ?? ?? ?? 41 BC ?? ?? ?? ?? B8";
        test("Recipe and gathering record capabilities accept the installed FFCS static query contracts", () =>
        {
            Check(NativeNotebookProgressCompatibility.SupportsRecipes(typeof(QuestManager)));
            Check(NativeNotebookProgressCompatibility.SupportsGathering(typeof(QuestManager)));
        });
        test("Recipe and gathering query capabilities remain independent without pinning unrelated layouts", () =>
        {
            var recipe = QueryContract("IsRecipeComplete", recipeSignature);
            var gathering = QueryContract("IsGatheringItemGathered", gatheringSignature);
            Check(NativeNotebookProgressCompatibility.SupportsRecipes(recipe)
                && !NativeNotebookProgressCompatibility.SupportsGathering(recipe));
            Check(NativeNotebookProgressCompatibility.SupportsGathering(gathering)
                && !NativeNotebookProgressCompatibility.SupportsRecipes(gathering));
        });
        test("Record query contracts reject widened IDs changed returns missing signatures and instance methods", () =>
        {
            foreach (var (name, signature) in new[] { ("IsRecipeComplete", recipeSignature), ("IsGatheringItemGathered", gatheringSignature) })
            {
                Func<Type, bool> supports = name == "IsRecipeComplete"
                    ? NativeNotebookProgressCompatibility.SupportsRecipes : NativeNotebookProgressCompatibility.SupportsGathering;
                Check(!supports(QueryContract(name, signature, parameter: typeof(ulong))));
                Check(!supports(QueryContract(name, signature, result: typeof(void))));
                Check(!supports(QueryContract(name, signature + " CC")));
                Check(!supports(QueryContract(name, null)));
                Check(!supports(QueryContract(name, signature, isStatic: false)));
            }
        });
    }
}
