using System.Reflection;
using System.Runtime.InteropServices;

using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Aetherfolio.Game;

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal unsafe delegate void NativeItemTooltipGenerateDelegate(
    AddonItemDetail* addon,
    NumberArrayData* numberArray,
    StringArrayData* stringArray);

internal static class NativeItemTooltipCompatibility
{
    private const string StringArrayWriteSignature =
        "E8 ?? ?? ?? ?? FF C7 B3";

    public static bool IsSupported(Type atkArrayData, Type numberArrayData, Type stringArrayData)
        => HasLayout(atkArrayData, 0x28)
            && HasField(atkArrayData, "Size", 0x8, typeof(int))
            && HasLayout(numberArrayData, 0x30)
            && HasField(numberArrayData, "IntArray", 0x28, typeof(int).MakePointerType())
            && HasLayout(stringArrayData, 0x38)
            && HasField(stringArrayData, "StringArray", 0x28, "InteropGenerator.Runtime.CStringPointer*")
            && HasField(stringArrayData, "ManagedStringArray", 0x30, "InteropGenerator.Runtime.CStringPointer*")
            && HasStringArrayWriteContract(stringArrayData)
            && HasGenerateItemTooltipHookSignature(
                typeof(AddonItemDetail),
                numberArrayData,
                stringArrayData,
                typeof(NativeItemTooltipGenerateDelegate));

    public static bool HasGenerateItemTooltipHookSignature(
        Type addonItemDetail,
        Type numberArrayData,
        Type stringArrayData,
        Type delegateType)
    {
        var targetMethod = addonItemDetail.GetMethod(
            "GenerateItemTooltip",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            types:
            [
                numberArrayData.MakePointerType(),
                stringArrayData.MakePointerType(),
            ],
            modifiers: null);
        var invokeMethod = delegateType.GetMethod("Invoke");
        if (targetMethod is null || targetMethod.IsStatic || invokeMethod is null
            || targetMethod.ReturnType != invokeMethod.ReturnType)
            return false;

        var targetParameters = targetMethod.GetParameters();
        var delegateParameters = invokeMethod.GetParameters();
        return targetParameters.Length == 2
            && targetParameters[0].ParameterType == numberArrayData.MakePointerType()
            && targetParameters[1].ParameterType == stringArrayData.MakePointerType()
            && delegateParameters.Length == 3
            && delegateParameters[0].ParameterType == addonItemDetail.MakePointerType()
            && delegateParameters[1].ParameterType == numberArrayData.MakePointerType()
            && delegateParameters[2].ParameterType == stringArrayData.MakePointerType();
    }

    private static bool HasLayout(Type type, int expectedSize)
    {
        var layout = type.StructLayoutAttribute;
        return layout is { Value: LayoutKind.Explicit } && layout.Size == expectedSize;
    }

    private static bool HasField(Type type, string name, int expectedOffset, Type expectedType)
    {
        var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return field is not null
            && field.FieldType == expectedType
            && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == expectedOffset;
    }

    private static bool HasField(Type type, string name, int expectedOffset, string expectedTypeName)
    {
        var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return field is not null
            && field.FieldType.ToString() == expectedTypeName
            && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == expectedOffset;
    }

    private static bool HasStringArrayWriteContract(Type stringArrayData)
    {
        var methods = stringArrayData.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var generatedOverload = methods.Any(method =>
        {
            if (method.Name != "SetValue" || method.ReturnType != typeof(void))
                return false;

            var parameters = method.GetParameters();
            return parameters.Length == 5
                && parameters[0].ParameterType == typeof(int)
                && parameters[1].ParameterType == typeof(ReadOnlySpan<byte>)
                && parameters[2].ParameterType == typeof(bool)
                && parameters[3].ParameterType == typeof(bool)
                && parameters[4].ParameterType == typeof(bool);
        });
        if (!generatedOverload)
            return false;

        foreach (var method in methods)
        {
            if (method.Name != "SetValue")
                continue;

            var parameters = method.GetParameters();
            if (parameters.Length != 5 || parameters[0].ParameterType != typeof(int)
                || parameters[1].ParameterType.FullName != "InteropGenerator.Runtime.CStringPointer"
                || parameters[2].ParameterType != typeof(bool)
                || parameters[3].ParameterType != typeof(bool)
                || parameters[4].ParameterType != typeof(bool))
                continue;

            var memberFunction = method.CustomAttributes.FirstOrDefault(attribute =>
                attribute.AttributeType.FullName == "InteropGenerator.Runtime.Attributes.MemberFunctionAttribute");
            return memberFunction?.ConstructorArguments.FirstOrDefault().Value is string signature
                && string.Equals(signature, StringArrayWriteSignature, StringComparison.Ordinal);
        }

        return false;
    }
}
