using System.Numerics;
using System.Text;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>按业务字符数限制输入，避免将UTF-8字节容量误当成中文字符数。</summary>
internal static class TextInput
{
    private static readonly ImGui.ImGuiInputTextCallbackRefContextDelegate<int> LimitEdit = EnforceLength;

    public static bool Draw(string label, ref string value, int maximumLength,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
        => WithHint(label, "", ref value, maximumLength, flags);

    public static bool WithHint(string label, string hint, ref string value, int maximumLength,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
    {
        // 已有较长草稿只读入，不因绘制/聚焦而截断。新增和改名仍由业务层校验。
        var editLimit = Math.Max(maximumLength, value.Length);
        return ImGui.InputTextWithHint(label, hint, ref value, Capacity(editLimit),
            flags | ImGuiInputTextFlags.CallbackEdit, LimitEdit, ref editLimit);
    }

    public static bool Multiline(string label, ref string value, int maximumLength, Vector2 size)
    {
        var editLimit = Math.Max(maximumLength, value.Length);
        return ImGui.InputTextMultiline(label, ref value, Capacity(editLimit), size,
            ImGuiInputTextFlags.CallbackEdit, LimitEdit, ref editLimit);
    }

    private static int Capacity(int limit) => checked(limit * 3);

    private static int EnforceLength(scoped ref ImGuiInputTextCallbackData data, scoped ref int limit)
    {
        var bytes = data.BufTextSpan;
        var overflow = Encoding.UTF8.GetCharCount(bytes) - limit;
        if (overflow <= 0)
            return 0;
        // 超限时撤销光标前多出的输入，保住在中间插入时原有的后缀。
        var end = Math.Clamp(data.CursorPos, 0, bytes.Length);
        var start = end;
        while (overflow > 0 && start > 0)
        {
            Rune.DecodeLastFromUtf8(bytes[..start], out var rune, out var consumed);
            start -= consumed;
            overflow -= rune.Utf16SequenceLength;
        }
        if (start < end)
            data.DeleteChars(start, end - start);
        return 0;
    }
}
