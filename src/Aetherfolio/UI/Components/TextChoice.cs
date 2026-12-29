using System.Numerics;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>自由文本选项：业务ID与完整名称分开，绘制文字不改变当前命中控件。</summary>
internal static class TextChoice
{
    /// <summary>可变业务名称不参与控件身份，名称中的##也按原文显示。</summary>
    public static bool Button(string id, string text, Vector2 size = default)
    {
        var start = ImGui.GetCursorScreenPos();
        var padding = ImGui.GetStyle().FramePadding;
        var measured = ImGui.CalcTextSize(text, false);
        var width = size.X == 0 ? Math.Min(measured.X + padding.X * 2, Math.Max(1, ImGui.GetContentRegionAvail().X)) : size.X;
        var clicked = ImGui.Button("###" + id, new(width, size.Y == 0 ? measured.Y + padding.Y * 2 : size.Y));
        if (ImGui.IsItemVisible())
        {
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(min + new Vector2(padding.X, 0), max - new Vector2(padding.X, 0), true);
            draw.AddText(start + new Vector2(padding.X, Math.Max(0, (max.Y - min.Y - measured.Y) / 2)),
                ImGui.GetColorU32(ImGuiCol.Text), text);
            draw.PopClipRect();
        }
        return clicked;
    }

    /// <summary>Clickable literal text whose contents never participate in ImGui identity parsing.</summary>
    public static bool ClickableLabel(string id, string text)
    {
        var position = ImGui.GetCursorScreenPos();
        var measured = ImGui.CalcTextSize(text, false);
        var clicked = ImGui.InvisibleButton("###" + id, measured);
        if (ImGui.IsItemVisible())
            ImGui.GetWindowDrawList().AddText(position, ImGui.GetColorU32(ImGuiCol.Text), text);
        return clicked;
    }

    public static bool BeginCombo(string id, string preview, ImGuiComboFlags flags = ImGuiComboFlags.None)
    {
        var position = ImGui.GetCursorScreenPos();
        var width = ImGui.CalcItemWidth();
        var padding = ImGui.GetStyle().FramePadding;
        var arrow = ImGui.GetFrameHeight();
        var color = ImGui.GetColorU32(ImGuiCol.Text);
        var draw = ImGui.GetWindowDrawList();
        // BeginCombo的预览同样会解释##；使用空预览，随后在原父窗裁剪区画完整原文。
        var open = ImGui.BeginCombo("###" + id, "", flags);
        var minimum = position + padding;
        var maximum = position + new Vector2(Math.Max(padding.X, width - arrow - padding.X), arrow - padding.Y);
        if (maximum.X > minimum.X && maximum.Y > minimum.Y)
        {
            draw.PushClipRect(minimum, maximum, true);
            draw.AddText(minimum, color, preview);
            draw.PopClipRect();
        }
        return open;
    }

    public static bool Draw(string id, string text, bool selected,
        ImGuiSelectableFlags flags = ImGuiSelectableFlags.None, bool showCheckmark = false)
    {
        var position = ImGui.GetCursorScreenPos();
        var measured = ImGui.CalcTextSize(text, false);
        var markerWidth = showCheckmark ? ImGui.GetFrameHeight() : 0;
        var height = Math.Max(measured.Y, showCheckmark ? ImGui.GetFrameHeight() : ImGui.GetTextLineHeight());
        // 隐藏label无法向弹出菜单报告文字宽度，必须以完整名称参与尺寸计算。
        var width = Math.Max(ImGui.GetContentRegionAvail().X,
            measured.X + markerWidth + ImGui.GetStyle().FramePadding.X);
        var activated = ImGui.Selectable("###" + id, selected, flags, new(width, height));
        if (!ImGui.IsItemVisible())
            return activated;

        var draw = ImGui.GetWindowDrawList();
        var color = ImGui.GetColorU32(ImGuiCol.Text);
        if (showCheckmark && selected)
        {
            var start = position + new Vector2(markerWidth * 0.17f, height * 0.52f);
            var unit = markerWidth * 0.1f;
            draw.AddLine(start, start + new Vector2(unit, unit), color, Math.Max(1, unit * 0.5f));
            draw.AddLine(start + new Vector2(unit, unit),
                start + new Vector2(unit * 3, -unit * 1.3f), color, Math.Max(1, unit * 0.5f));
        }
        draw.AddText(position + new Vector2(markerWidth, (height - measured.Y) * 0.5f), color, text);
        return activated;
    }

    /// <summary>复选框名称通过绘制列表按原文呈现，允许自由文本包含ImGui标签分隔符。</summary>
    public static bool Checkbox(string id, string text, ref bool selected)
    {
        var changed = ImGui.Checkbox("###" + id, ref selected);
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        var textSize = ImGui.CalcTextSize(text, false);
        var height = ImGui.GetFrameHeight();
        var activated = ImGui.InvisibleButton("###" + id + ".label", new(textSize.X, height));
        if (ImGui.IsItemVisible())
        {
            var minimum = ImGui.GetItemRectMin();
            ImGui.GetWindowDrawList().AddText(minimum + new Vector2(0, (height - textSize.Y) * 0.5f),
                ImGui.GetColorU32(ImGuiCol.Text), text);
        }
        if (activated)
        {
            selected = !selected;
            changed = true;
        }
        return changed;
    }
}
