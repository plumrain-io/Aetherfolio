using System.Numerics;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

internal static partial class AetherfolioTheme
{
    /// <summary>查询帮助中的方括号语法使用强调色，按当前字体和内容宽度换行，不保留派生缓存。</summary>
    public static void WrappedSyntax(string value)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = Math.Max(1, ImGui.GetContentRegionAvail().X);
        var lineHeight = ImGui.GetTextLineHeight();
        var x = 0f;
        var y = 0f;
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(new(start.X, float.MinValue), new(start.X + width, float.MaxValue), true);
        try
        {
            for (var offset = 0; offset < value.Length;)
            {
                if (value[offset] is '\r' or '\n')
                {
                    if (value[offset++] == '\r' && offset < value.Length && value[offset] == '\n')
                        offset++;
                    x = 0;
                    y += lineHeight;
                    continue;
                }
                var close = value[offset] == '[' ? value.IndexOf(']', offset + 1) : -1;
                var highlighted = close >= 0 && !value.AsSpan(offset, close - offset).ContainsAny('\r', '\n');
                var next = value.AsSpan(offset + 1).IndexOfAny('[', '\r', '\n');
                var end = highlighted ? close + 1 : next < 0 ? value.Length : offset + next + 1;
                var run = value[offset..end];
                offset = end;
                // 示例尽量整段换行；窄于单个示例时仍允许拆行，避免撑宽窗口。
                var runWidth = ImGui.CalcTextSize(run).X;
                if (highlighted && x > 0 && runWidth <= width && runWidth > width - x)
                {
                    x = 0;
                    y += lineHeight;
                }
                while (run.Length > 0)
                {
                    if (x == 0)
                        run = run.TrimStart(' ', '\t');
                    if (run.Length == 0)
                        break;
                    var count = SyntaxPrefixLength(run, width - x);
                    if (count == 0 && x > 0)
                    {
                        x = 0;
                        y += lineHeight;
                        continue;
                    }
                    // 极窄区域至少消费一个完整码点；裁剪只约束绘制，不制造横向滚动条。
                    if (count == 0)
                        count = char.IsHighSurrogate(run[0]) && run.Length > 1 ? 2 : 1;
                    var part = run[..count];
                    draw.AddText(start + new Vector2(x, y), ImGui.GetColorU32(highlighted ? Accent : Muted), part);
                    x += ImGui.CalcTextSize(part).X;
                    run = run[count..];
                    if (run.Length > 0)
                    {
                        x = 0;
                        y += lineHeight;
                    }
                }
            }
        }
        finally
        {
            draw.PopClipRect();
        }
        ImGui.Dummy(new(width, y + lineHeight));
    }

    private static int SyntaxPrefixLength(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width)
            return text.Length;
        var low = 0;
        var high = text.Length;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (ImGui.CalcTextSize(text[..middle]).X <= width)
                low = middle;
            else
                high = middle - 1;
        }
        if (low > 0 && low < text.Length && char.IsHighSurrogate(text[low - 1]) && char.IsLowSurrogate(text[low]))
            low--;
        return low;
    }
}
