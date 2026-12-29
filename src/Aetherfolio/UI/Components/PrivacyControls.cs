using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

internal static class PrivacyControls
{
    public static void Draw(Workspace state, string id)
    {
        var hidden = state.Privacy.MaskNames;
        if (ImGui.Checkbox(state.Text.T("privacy.maskNames") + "###" + id, ref hidden))
            state.Privacy.SetMaskNames(hidden);
        if (ImGui.IsItemHovered())
            AetherfolioTheme.Tooltip(state.Text.T("privacy.hint"));
        if (state.Privacy.ErrorKey is { } error)
        {
            ImGui.SameLine();
            ImGui.TextColored(AetherfolioTheme.Warning, "(!)");
            if (ImGui.IsItemHovered())
                AetherfolioTheme.Tooltip(state.Text.T(error));
        }
    }
}
