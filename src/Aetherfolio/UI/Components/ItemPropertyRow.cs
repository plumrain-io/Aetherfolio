using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>详情的标签和值共享列宽，长文本在各自单元内换行。</summary>
internal static class ItemPropertyRow
{
    public static void Draw(string label, string value)
    {
        ImGui.PushID(label);
        try
        {
            if (!ImGui.BeginTable("property", 2, ImGuiTableFlags.SizingStretchProp))
                return;
            try
            {
                ImGui.TableSetupColumn("###label", ImGuiTableColumnFlags.WidthStretch, 2);
                ImGui.TableSetupColumn("###value", ImGuiTableColumnFlags.WidthStretch, 1);
                ImGui.TableNextColumn();
                AetherfolioTheme.Wrapped(label, true);
                ImGui.TableNextColumn();
                AetherfolioTheme.Wrapped(value);
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }
}
