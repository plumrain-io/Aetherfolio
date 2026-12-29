using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

internal static class RelatedRecipeLayout
{
    public static bool BeginTable(int rows, bool hasTree)
    {
        // 表头、纯文本、SmallButton 都是单行。短列表由 ImGui 自然收高，长列表才独立滚动。
        var line = MathF.Ceiling(ImGui.GetTextLineHeight() + ImGui.GetStyle().CellPadding.Y * 2);
        var available = ImGui.GetContentRegionAvail().Y;
        var limit = hasTree ? (available - ImGui.GetStyle().ItemSpacing.Y) * .5f : available;
        var visibleLines = Math.Max(2, (int)(limit / line));
        var scroll = rows + 1 > visibleLines;
        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable;
        if (scroll)
            flags |= ImGuiTableFlags.ScrollY;
        if (!ImGui.BeginTable("related.recipes", 5, flags, new(0, scroll ? visibleLines * line : 0)))
            return false;
        if (scroll)
            ImGui.TableSetupScrollFreeze(0, 1);
        return true;
    }

    public static bool BeginTree(uint recipeId)
        => ImGui.BeginChild("related.materials." + recipeId, new(0,
            Math.Max(ImGui.GetTextLineHeight(), ImGui.GetContentRegionAvail().Y)));
}
