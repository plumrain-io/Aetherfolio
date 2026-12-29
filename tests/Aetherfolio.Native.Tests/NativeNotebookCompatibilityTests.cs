using System.Reflection;
using System.Reflection.Emit;

using Aetherfolio.Game;

using FFXIVClientStructs.FFXIV.Client.UI.Agent;

using InteropGenerator.Runtime.Attributes;

internal static class NativeNotebookCompatibilityTests
{
    private const string CraftingSignature =
        "48 89 5C 24 ?? 57 48 83 EC 30 83 B9 ?? ?? ?? ?? ?? 8B FA 48 8B D9 0F 85 ?? ?? ?? ?? 83 B9 ?? ?? ?? ?? ?? 0F 85 ?? ?? ?? ?? 83 B9 ?? ?? ?? ?? ??";
    private const string GatheringSignature = "E8 ?? ?? ?? ?? E9 ?? ?? ?? ?? 48 83 F8 08";

    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Notebook action compatibility assertion failed.");
    }

    private static Type ActionContract(string name, string? signature, Type parameter,
        Type? result = null, bool isStatic = false)
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new("NotebookAction" + Guid.NewGuid().ToString("N")),
            AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("Contract");
        var type = module.DefineType("Agent", TypeAttributes.Public);
        var method = type.DefineMethod(name, MethodAttributes.Public | (isStatic ? MethodAttributes.Static : 0),
            result ?? typeof(void), [parameter]);
        if (signature is not null)
        {
            method.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(MemberFunctionAttribute).GetConstructor([typeof(string)])!, [signature]));
        }
        var il = method.GetILGenerator();
        if (result == typeof(bool))
            il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        return type.CreateType()!;
    }

    public static void Register(Action<string, Action> test)
    {
        test("Notebook actions accept installed member contracts and checked layouts independently", () =>
        {
            Check(NativeNotebookCompatibility.SupportsCrafting(typeof(AgentRecipeNote)));
            Check(NativeNotebookCompatibility.SupportsGathering(typeof(AgentGatheringNote)));
            Check(NotebookAgentReader.Supports(Aetherfolio.Core.NotebookKind.Crafting));
            Check(NotebookAgentReader.Supports(Aetherfolio.Core.NotebookKind.Gathering));
            Check(!NotebookAgentReader.Supports((Aetherfolio.Core.NotebookKind)9));
        });
        test("Notebook action signatures do not depend on unrelated assembly commits or the other action", () =>
        {
            var crafting = ActionContract("OpenRecipeByRecipeIdInternal", CraftingSignature, typeof(uint));
            var gathering = ActionContract("OpenGatherableByItemId", GatheringSignature, typeof(ushort));
            Check(NativeNotebookCompatibility.SupportsCrafting(crafting)
                && !NativeNotebookCompatibility.SupportsGathering(crafting));
            Check(NativeNotebookCompatibility.SupportsGathering(gathering)
                && !NativeNotebookCompatibility.SupportsCrafting(gathering));
        });
        test("Notebook action contracts reject changed IDs returns signatures and static members", () =>
        {
            foreach (var crafting in new[] { true, false })
            {
                var name = crafting ? "OpenRecipeByRecipeIdInternal" : "OpenGatherableByItemId";
                var signature = crafting ? CraftingSignature : GatheringSignature;
                var parameter = crafting ? typeof(uint) : typeof(ushort);
                Func<Type, bool> supports = crafting
                    ? NativeNotebookCompatibility.SupportsCrafting : NativeNotebookCompatibility.SupportsGathering;
                Check(!supports(ActionContract(name, signature, typeof(ulong))));
                Check(!supports(ActionContract(name, signature, parameter, typeof(bool))));
                Check(!supports(ActionContract(name, signature + " CC", parameter)));
                Check(!supports(ActionContract(name, null, parameter)));
                Check(!supports(ActionContract(name, signature, parameter, isStatic: true)));
            }
        });
    }
}
