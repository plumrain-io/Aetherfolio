using System.Globalization;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>有界整数的位数、宽度和提交校验共用同一业务上限，不带无必要的步进按钮。</summary>
internal static class NumberInput
{
    private static readonly ImGui.ImGuiInputTextCallbackDelegate DigitsOnly = FilterDigit;

    public static int Digits(long maximum) => maximum.ToString(CultureInfo.InvariantCulture).Length;

    public static float Width(long maximum, string hint = "")
    {
        var digits = Digits(maximum);
        var widestDigit = 0f;
        for (var digit = 0; digit <= 9; digit++)
            widestDigit = Math.Max(widestDigit, ImGui.CalcTextSize(digit.ToString(CultureInfo.InvariantCulture)).X);
        return Math.Max(widestDigit * digits, ImGui.CalcTextSize(hint).X)
            + ImGui.GetStyle().FramePadding.X * 2 + AetherfolioTheme.Space(8);
    }

    public static void SetWidth(long maximum, string hint = "")
        => ImGui.SetNextItemWidth(Math.Max(1, Math.Min(ImGui.GetContentRegionAvail().X, Width(maximum, hint))));

    public static bool Text(string id, string hint, ref string input, long maximum,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
        // 旧筛选可能超过新客户端边界；先完整显示，只有实际编辑才按调用方范围提交。
        => ImGui.InputTextWithHint(id, hint, ref input, Math.Max(Digits(maximum), input.Length),
            flags | ImGuiInputTextFlags.CharsDecimal | ImGuiInputTextFlags.CallbackCharFilter, DigitsOnly);

    private static int FilterDigit(scoped ref ImGuiInputTextCallbackData data)
        => data.EventChar is >= '0' and <= '9' ? 0 : 1;

    public static bool DrawInt(string id, ref int value, int minimum, int maximum,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
    {
        SetWidth(Math.Max(maximum, value));
        var input = value.ToString(CultureInfo.InvariantCulture);
        var accepted = Text(id, "", ref input, maximum, flags | ImGuiInputTextFlags.AutoSelectAll);
        if (!accepted && !ImGui.IsItemDeactivatedAfterEdit())
            return false;
        if (!long.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            return false;
        var next = (int)Math.Clamp(number, minimum, maximum);
        var changed = next != value;
        value = next;
        return changed;
    }

    /// <summary>保留编辑草稿，回车或离开输入框后才发布数值；适用于修改后可能令当前行不再匹配本地筛选的表格。</summary>
    public static bool DrawIntOnSubmit(string id, IntegerInputDraft draft, ref int value,
        int minimum, int maximum, ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
    {
        draft.Synchronize(value);
        SetWidth(Math.Max(maximum, value));
        var submitted = Text(id, "", ref draft.Text, maximum,
            flags | ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.EnterReturnsTrue);
        var active = ImGui.IsItemActive();
        var deactivatedAfterEdit = ImGui.IsItemDeactivatedAfterEdit() || (!active && draft.WasActive);
        draft.WasActive = active;
        return (submitted || deactivatedAfterEdit) && draft.Commit(ref value, minimum, maximum);
    }
}

/// <summary>一个表格数字框的有界草稿；离开可见列表后仍可在重新出现时完成失焦提交。</summary>
internal sealed class IntegerInputDraft
{
    private int? observedValue;

    public string Text = "";
    public bool WasActive;
    public bool IsDirty => observedValue is { } value
        && !string.Equals(Text, value.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public void Synchronize(int value)
    {
        if (observedValue == value)
            return;
        if (!IsDirty)
            Text = value.ToString(CultureInfo.InvariantCulture);
        observedValue = value;
    }

    public bool Commit(ref int value, int minimum, int maximum)
    {
        if (minimum > maximum)
            throw new ArgumentOutOfRangeException(nameof(minimum));
        var previous = value;
        if (!int.TryParse(Text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            parsed = previous;
        value = Math.Clamp(parsed, minimum, maximum);
        Text = value.ToString(CultureInfo.InvariantCulture);
        observedValue = value;
        return value != previous;
    }

    public void Reset(int value)
    {
        Text = value.ToString(CultureInfo.InvariantCulture);
        observedValue = value;
        WasActive = false;
    }
}
