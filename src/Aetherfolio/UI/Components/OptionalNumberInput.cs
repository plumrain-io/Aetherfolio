using System.Globalization;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>可空数字筛选：空文本表示不限，0保留为有效值；不把显示占位值写入业务条件。</summary>
internal static class OptionalNumberInput
{
    public static bool Draw(string id, string hint, ref int? value, int minimum, int maximum)
    {
        var input = value?.ToString(CultureInfo.InvariantCulture) ?? "";
        NumberInput.SetWidth(Math.Max(maximum, value ?? 0), hint);
        if (!NumberInput.Text(id, hint, ref input, maximum))
            return false;
        int? next;
        if (input.Length == 0)
            next = null;
        else if (int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            next = Math.Clamp(number, minimum, maximum);
        else
            return false;
        if (next == value)
            return false;
        value = next;
        return true;
    }
}
