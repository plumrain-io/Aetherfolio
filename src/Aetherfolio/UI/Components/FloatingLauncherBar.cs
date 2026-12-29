using System.Globalization;
using System.Numerics;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

internal enum FloatingLauncherAction
{
    None, OpenWorkspace, OpenMenu
}

/// <summary>紧凑入口的两个独立命中区。只处理绘制和手势，不拥有窗口或业务Session。</summary>
internal sealed class FloatingLauncherBar
{
    private readonly FloatingLauncherGesture gesture = new();

    public static Vector2 Measure(int minimizedCount, Vector2 available)
    {
        var height = Math.Max(AetherfolioTheme.Space(30), ImGui.GetTextLineHeight() + AetherfolioTheme.Space(12));
        var brand = AetherfolioTheme.Space(37) + ImGui.CalcTextSize("AF").X;
        var menu = height + (minimizedCount > 0
            ? ImGui.CalcTextSize(minimizedCount.ToString(CultureInfo.InvariantCulture)).X : 0);
        return Vector2.Min(new(brand + menu, height), Vector2.Max(Vector2.One, available));
    }

    public FloatingLauncherAction Draw(Vector2 size, int minimizedCount, ImTextureID? icon, bool mainOpen,
        bool menuOpen, string openHint, string menuHint, out Vector2 drag)
    {
        drag = Vector2.Zero;
        var start = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var rounding = Math.Min(size.Y / 2, AetherfolioTheme.Space(10));
        draw.AddRectFilled(start, start + size, ImGui.GetColorU32(AetherfolioTheme.Inset with
        {
            W = .94f
        }), rounding);
        var menuWidth = Math.Min(size.X * .48f, size.Y + (minimizedCount > 0
            ? ImGui.CalcTextSize(minimizedCount.ToString(CultureInfo.InvariantCulture)).X : 0));
        var brandWidth = size.X - menuWidth;
        ImGui.InvisibleButton("###launcher.workspace", new(brandWidth, size.Y));
        var brandHovered = ImGui.IsItemHovered();
        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
            gesture.Press(ImGui.GetMousePos());
        var dragging = gesture.Move(ImGui.GetMousePos(), AetherfolioTheme.Space(4));
        if (dragging && ImGui.IsMouseDown(ImGuiMouseButton.Left))
            drag = ImGui.GetIO().MouseDelta;
        var action = FloatingLauncherAction.None;
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left) && gesture.Release(brandHovered))
            action = FloatingLauncherAction.OpenWorkspace;
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            gesture.Reset();
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            action = FloatingLauncherAction.OpenMenu;
        if (brandHovered || mainOpen)
            draw.AddRectFilled(start, start + new Vector2(brandWidth, size.Y),
                ImGui.GetColorU32(AetherfolioTheme.AccentSurface with
                {
                    W = brandHovered ? .8f : .35f
                }), rounding);
        draw.PushClipRect(start, start + new Vector2(brandWidth, size.Y), true);
        try
        {
            var iconSize = Math.Max(1, Math.Min(AetherfolioTheme.Space(20), Math.Min(size.Y - AetherfolioTheme.Space(8), brandWidth - AetherfolioTheme.Space(12))));
            var iconStart = start + new Vector2(AetherfolioTheme.Space(6), (size.Y - iconSize) / 2);
            if (icon is { } texture)
                draw.AddImage(texture, iconStart, iconStart + new Vector2(iconSize));
            else
            {
                // 共享纹理尚未就绪时保留简洁书页标记，不等待加载或逐帧申请纹理。
                var center = iconStart + new Vector2(iconSize / 2);
                draw.AddLine(iconStart + new Vector2(0, iconSize * .2f), center + new Vector2(0, iconSize * .4f), ImGui.GetColorU32(AetherfolioTheme.Accent), 2);
                draw.AddLine(center + new Vector2(0, iconSize * .4f), iconStart + new Vector2(iconSize, iconSize * .2f), ImGui.GetColorU32(AetherfolioTheme.Accent), 2);
            }
            var textPosition = start + new Vector2(AetherfolioTheme.Space(31), (size.Y - ImGui.GetTextLineHeight()) / 2);
            if (textPosition.X + ImGui.CalcTextSize("AF").X <= start.X + brandWidth - AetherfolioTheme.Space(4))
                draw.AddText(textPosition, ImGui.GetColorU32(AetherfolioTheme.Text), "AF");
        }
        finally { draw.PopClipRect(); }
        if (brandHovered && !dragging && !menuOpen)
            AetherfolioTheme.Tooltip(openHint);

        ImGui.SameLine(0, 0);
        var menuStart = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton("###launcher.windows", new(menuWidth, size.Y)))
            action = FloatingLauncherAction.OpenMenu;
        var menuHovered = ImGui.IsItemHovered();
        if (menuHovered || menuOpen)
            draw.AddRectFilled(menuStart, menuStart + new Vector2(menuWidth, size.Y),
                ImGui.GetColorU32(AetherfolioTheme.AccentSurface), rounding);
        draw.AddLine(menuStart + new Vector2(0, AetherfolioTheme.Space(7)),
            menuStart + new Vector2(0, size.Y - AetherfolioTheme.Space(7)), ImGui.GetColorU32(AetherfolioTheme.Border));
        var centerX = menuStart.X + menuWidth / 2;
        if (minimizedCount > 0)
        {
            var count = minimizedCount.ToString(CultureInfo.InvariantCulture);
            var textWidth = ImGui.CalcTextSize(count).X;
            draw.AddText(menuStart + new Vector2(AetherfolioTheme.Space(5), (size.Y - ImGui.GetTextLineHeight()) / 2),
                ImGui.GetColorU32(AetherfolioTheme.Accent), count);
            centerX = menuStart.X + (menuWidth + textWidth + AetherfolioTheme.Space(5)) / 2;
        }
        var centerY = menuStart.Y + size.Y / 2;
        var direction = menuOpen ? -1 : 1;
        var arrow = AetherfolioTheme.Space(3);
        draw.AddLine(new(centerX - arrow, centerY - direction * arrow / 2), new(centerX, centerY + direction * arrow / 2),
            ImGui.GetColorU32(AetherfolioTheme.Text), Math.Max(1, AetherfolioTheme.Space(1.5f)));
        draw.AddLine(new(centerX, centerY + direction * arrow / 2), new(centerX + arrow, centerY - direction * arrow / 2),
            ImGui.GetColorU32(AetherfolioTheme.Text), Math.Max(1, AetherfolioTheme.Space(1.5f)));
        if (menuHovered && !menuOpen)
            AetherfolioTheme.Tooltip(menuHint);
        return action;
    }

    public void Reset() => gesture.Reset();

    public static bool RecoveryEntry(string id, string title, string icon, ImFontPtr iconFont, float width)
    {
        var start = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight();
        var clicked = ImGui.Selectable("###restore." + id, false, ImGuiSelectableFlags.None, new(width, height));
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(start, start + new Vector2(width, height), true);
        try
        {
            ImGui.PushFont(iconFont);
            try
            {
                draw.AddText(start + new Vector2(AetherfolioTheme.Space(3), (height - ImGui.GetTextLineHeight()) / 2), ImGui.GetColorU32(AetherfolioTheme.Accent), icon);
            }
            finally { ImGui.PopFont(); }
            draw.AddText(start + new Vector2(AetherfolioTheme.Space(28), (height - ImGui.GetTextLineHeight()) / 2), ImGui.GetColorU32(AetherfolioTheme.Text), title);
        }
        finally { draw.PopClipRect(); }
        return clicked;
    }
}
