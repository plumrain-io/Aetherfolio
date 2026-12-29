using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

internal static class SettingsAbout
{
    private static readonly string Version = typeof(SettingsAbout).Assembly.GetName().Version?.ToString(3) ?? "—";

    public static ProjectLink? Draw(ITextLocalizer text, ISharedImmediateTexture? logo)
    {
        var title = text.T("settings.about.version", new
        {
            version = Version
        });
        var style = ImGui.GetStyle();
        var width = ImGui.GetContentRegionAvail().X;
        var linkWidth = (ProjectLink.All.Count - 1) * style.ItemSpacing.X;
        foreach (var link in ProjectLink.All)
            linkWidth += ImGui.CalcTextSize(text.T("settings.about." + link.Id)).X + style.FramePadding.X * 2;

        DrawLogo(text, logo, width);
        if (ImGui.GetItemRectSize().X + style.ItemSpacing.X + Math.Max(linkWidth, ImGui.CalcTextSize(title).X) <= width)
            ImGui.SameLine();

        ProjectLink? clicked = null;
        ImGui.BeginGroup();
        try
        {
            ImGui.AlignTextToFramePadding();
            // 缩窄窗口时用本帧可见宽度换行，不能沿用上一帧滚动内容的宽度。
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
            try
            {
                ImGui.TextUnformatted(title);
            }
            finally { ImGui.PopTextWrapPos(); }
            for (var i = 0; i < ProjectLink.All.Count; i++)
            {
                var link = ProjectLink.All[i];
                var key = "settings.about." + link.Id;
                var label = text.T(key);
                if (i > 0)
                    ActionFlow.Next(label);
                if (TextChoice.Button(key, label))
                    clicked = link;
                if (ImGui.IsItemHovered() || ImGui.IsItemFocused())
                    Theme.Tooltip(text.T(key + "Hint") + "\n" + link.Url.AbsoluteUri, allowFocused: true);
            }
        }
        finally { ImGui.EndGroup(); }
        return clicked;
    }

    private static void DrawLogo(ITextLocalizer text, ISharedImmediateTexture? logo, float available)
    {
        // 横版反白稿按 400:101 等比显示，四周各留至少四分之一图高。纹理未就绪时保持占位不跳动。
        var size = new Vector2(Theme.Space(144), Theme.Space(144) * 101 / 400);
        var padding = new Vector2(Theme.Space(10));
        var box = size + padding * 2;
        if (box.X > available)
        {
            Theme.Wrapped(text.T("settings.about.brand"));
            return;
        }
        ImGui.Dummy(box);
        if (!ImGui.IsItemVisible())
            return;
        var start = ImGui.GetItemRectMin();
        var draw = ImGui.GetWindowDrawList();
        if (logo?.GetWrapOrDefault() is { } texture)
            draw.AddImage(texture.Handle, start + padding, start + padding + size);
        else
        {
            var brand = text.T("settings.about.brand");
            draw.AddText(start + (box - ImGui.CalcTextSize(brand)) / 2, ImGui.GetColorU32(Theme.Text), brand);
        }
    }
}
