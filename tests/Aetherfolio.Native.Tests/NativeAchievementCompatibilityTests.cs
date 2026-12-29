using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

using Aetherfolio.Game;

using NativeAchievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;
using NativePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

internal static class NativeAchievementCompatibilityTests
{
    private static readonly ModuleBuilder Module = AssemblyBuilder.DefineDynamicAssembly(
        new AssemblyName("AchievementContractMutations"), AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("Contracts");

    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Achievement compatibility contract assertion failed.");
    }

    private static Type CopyContract(Type original, string? fieldOffset = null, string? fieldType = null,
        string? memberSignature = null, string? memberParameter = null, bool indirectInstance = false, int? size = null)
    {
        var type = Module.DefineType("Contract" + Guid.NewGuid().ToString("N"),
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.ExplicitLayout,
            typeof(ValueType), PackingSize.Unspecified, size ?? original.StructLayoutAttribute!.Size);
        foreach (var name in new[] { "State", "ProgressRequestState", "ProgressAchievementId", "ProgressCurrent", "ProgressMax", "IsLoaded" })
        {
            if (original.GetField(name) is not { } source)
                continue;
            var field = type.DefineField(name, name == fieldType ? typeof(long) : source.FieldType, FieldAttributes.Public);
            field.SetOffset(source.GetCustomAttribute<FieldOffsetAttribute>()!.Value + (name == fieldOffset ? 4 : 0));
        }
        foreach (var name in new[] { "Instance", "IsComplete", "RequestCompletedAchievements", "RequestAchievementProgress", "ReceiveAchievementProgress" })
        {
            if (original.GetMethod(name) is not { } source)
                continue;
            var parameters = source.GetParameters().Select(x => x.ParameterType).ToArray();
            if (name == memberParameter)
                parameters[0] = typeof(ulong);
            var method = type.DefineMethod(name,
                MethodAttributes.Public | (source.IsStatic ? MethodAttributes.Static : 0),
                name == "Instance" ? type.MakePointerType() : source.ReturnType, parameters);
            foreach (var attribute in source.CustomAttributes.Where(x =>
                x.AttributeType.Name is "StaticAddressAttribute" or "MemberFunctionAttribute"))
            {
                var arguments = attribute.ConstructorArguments.Select(ConvertArgument).ToArray();
                if (name == memberSignature)
                    arguments[0] = (string)arguments[0]! + " CC";
                if (name == "Instance" && indirectInstance)
                    arguments[2] = true;
                method.SetCustomAttribute(new CustomAttributeBuilder(attribute.Constructor, arguments!));
            }
            var il = method.GetILGenerator();
            if (name == "Instance")
            {
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Conv_U);
            }
            il.Emit(OpCodes.Ret);
        }
        return type.CreateType()!;
    }

    private static object? ConvertArgument(CustomAttributeTypedArgument argument)
    {
        if (!argument.ArgumentType.IsArray)
            return argument.Value;
        var values = ((IReadOnlyCollection<CustomAttributeTypedArgument>)argument.Value!).ToArray();
        var array = Array.CreateInstance(argument.ArgumentType.GetElementType()!, values.Length);
        for (var index = 0; index < values.Length; index++)
            array.SetValue(ConvertArgument(values[index]), index);
        return array;
    }

    public static void Register(Action<string, Action> test)
    {
        test("Achievement capability accepts the installed FFCS contract without pinning an unrelated assembly commit", () =>
        {
            Check(NativeAchievementCompatibility.SupportsListRequest(typeof(NativeAchievement), typeof(NativePlayerState)));
            Check(NativeAchievementCompatibility.SupportsProgressRequest(typeof(NativeAchievement), typeof(NativePlayerState)));
            Check(NativeAchievementCompatibility.SupportsListRequest(CopyContract(typeof(NativeAchievement)), CopyContract(typeof(NativePlayerState))));
            Check(NativeAchievementCompatibility.SupportsProgressRequest(CopyContract(typeof(NativeAchievement)), CopyContract(typeof(NativePlayerState))));
        });
        test("Achievement capability rejects changed completion and counter field offsets or types", () =>
        {
            foreach (var name in new[] { "State", "ProgressRequestState", "ProgressAchievementId", "ProgressCurrent", "ProgressMax" })
            {
                var altered = CopyContract(typeof(NativeAchievement), fieldOffset: name);
                Check(NativeAchievementCompatibility.SupportsListRequest(altered, typeof(NativePlayerState)) == (name != "State"));
                Check(NativeAchievementCompatibility.SupportsProgressRequest(altered, typeof(NativePlayerState))
                    == (name == "State"));
            }
            foreach (var name in new[] { "ProgressRequestState", "ProgressAchievementId", "ProgressCurrent", "ProgressMax" })
                Check(NativeAchievementCompatibility.SupportsListRequest(
                    CopyContract(typeof(NativeAchievement), fieldOffset: name), typeof(NativePlayerState)));
        });
        test("Achievement request capabilities reject changed signatures and parameter widths", () =>
        {
            foreach (var name in new[] { "Instance", "IsComplete", "RequestCompletedAchievements", "RequestAchievementProgress", "ReceiveAchievementProgress" })
            {
                var changed = CopyContract(typeof(NativeAchievement), memberSignature: name);
                Check(NativeAchievementCompatibility.SupportsListRequest(changed, typeof(NativePlayerState))
                    == (name is not ("Instance" or "RequestCompletedAchievements")));
                Check(NativeAchievementCompatibility.SupportsProgressRequest(changed, typeof(NativePlayerState))
                    == (name is not ("Instance" or "RequestAchievementProgress" or "ReceiveAchievementProgress")));
            }
            var changedCompletionOnly = CopyContract(typeof(NativeAchievement), memberSignature: "IsComplete");
            Check(NativeAchievementCompatibility.SupportsListRequest(changedCompletionOnly, typeof(NativePlayerState)));
            Check(NativeAchievementCompatibility.SupportsProgressRequest(changedCompletionOnly, typeof(NativePlayerState)));
            foreach (var name in new[] { "RequestAchievementProgress", "ReceiveAchievementProgress" })
            {
                var changed = CopyContract(typeof(NativeAchievement), memberParameter: name);
                Check(NativeAchievementCompatibility.SupportsListRequest(changed, typeof(NativePlayerState)));
                Check(!NativeAchievementCompatibility.SupportsProgressRequest(changed, typeof(NativePlayerState)));
            }
        });
        test("Achievement capability rejects changed instance indirection and player readiness layouts", () =>
        {
            Check(!NativeAchievementCompatibility.SupportsListRequest(typeof(NativeAchievement), CopyContract(typeof(NativePlayerState), indirectInstance: true)));
            Check(!NativeAchievementCompatibility.SupportsProgressRequest(typeof(NativeAchievement), CopyContract(typeof(NativePlayerState), indirectInstance: true)));
            Check(!NativeAchievementCompatibility.SupportsListRequest(typeof(NativeAchievement), CopyContract(typeof(NativePlayerState), fieldOffset: "IsLoaded")));
            Check(!NativeAchievementCompatibility.SupportsProgressRequest(typeof(NativeAchievement), CopyContract(typeof(NativePlayerState), fieldType: "IsLoaded")));
            Check(!NativeAchievementCompatibility.SupportsProgressRequest(typeof(NativeAchievement), CopyContract(typeof(NativePlayerState), memberSignature: "Instance")));
            Check(!NativeAchievementCompatibility.SupportsProgressRequest(typeof(NativeAchievement), CopyContract(typeof(NativePlayerState), size: 0x930)));
            Check(!NativeAchievementCompatibility.SupportsProgressRequest(CopyContract(typeof(NativeAchievement), size: 0x850), typeof(NativePlayerState)));
        });
    }
}
