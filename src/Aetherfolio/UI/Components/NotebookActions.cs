using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>笔记动作共用相同状态、可用性解释和请求入口；UI不读取原生Agent。</summary>
internal static class NotebookActions
{
    public static void Menu(Workspace state, uint itemId, uint recipeId = 0)
    {
        if (recipeId != 0)
            Draw(state, NotebookKind.Crafting, itemId, recipeId, true, "craft");
        Draw(state, NotebookKind.Gathering, itemId, 0, true, "gather");
    }
    public static void Button(Workspace state, NotebookKind kind, uint itemId, uint recipeId = 0, string id = "notebook")
        => Draw(state, kind, itemId, recipeId, false, id);
    // 按正文的缩放计算点击区域，图标字体只负责字形。
    public static float IconSize => Theme.Space(32);

    public static void IconButton(Workspace state, NotebookKind kind, uint itemId, FontAwesomeIcon icon, string id)
        => Draw(state, kind, itemId, 0, false, id, icon);

    private static void Draw(Workspace state, NotebookKind kind, uint itemId, uint recipeId, bool menu, string id,
        FontAwesomeIcon? icon = null)
    {
        var reason = state.NotebookAvailability(kind, itemId, recipeId);
        if (reason == NotebookBlockReason.NotApplicable)
            return;
        var label = state.Text.T(kind == NotebookKind.Crafting ? "notebook.crafting" : "notebook.gathering");
        var key = kind == NotebookKind.Crafting ? "crafting" : "gathering";
        var enabled = reason == NotebookBlockReason.None;
        var clicked = false;
        ImGui.BeginDisabled(!enabled);
        try
        {
            using var style = Theme.Button(false);
            if (menu)
                clicked = ImGui.MenuItem(label + "###notebook." + key);
            else if (icon is { } glyph)
            {
                var size = new Vector2(IconSize);
                ImGui.PushFont(UiBuilder.IconFont);
                try
                {
                    clicked = ImGui.Button(glyph.ToIconString() + "###" + id + "." + key, size);
                }
                finally
                {
                    ImGui.PopFont();
                }
            }
            else
                clicked = ImGui.Button(label + "###" + id + "." + key);
        }
        finally
        {
            ImGui.EndDisabled();
        }
        var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        if (icon is not null && (hovered || ImGui.IsItemFocused()))
            Theme.Tooltip(enabled ? label : label + "\n" + state.Text.T(Workspace.NotebookNotice(reason)),
                allowFocused: true);
        else if (!enabled && hovered)
            Theme.Tooltip(state.Text.T(Workspace.NotebookNotice(reason)));
        if (clicked)
            state.RequestNotebook(kind, itemId, recipeId);
        if (reason is NotebookBlockReason.Failed or NotebookBlockReason.IndexFailed)
        {
            var retryLabel = state.Text.T("notebook.retry") + "###notebook.retry." + key;
            var retry = menu ? ImGui.MenuItem(retryLabel) : ImGui.SmallButton(retryLabel);
            if (retry)
                state.RetryNotebooks();
        }
    }
}
