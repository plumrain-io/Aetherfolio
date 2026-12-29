using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>在当前内容区或表格单元内续排动作，空间不足时保留下一行。</summary>
internal static class ActionFlow
{
    public static void Next(string text, float trailingWidth = 0)
    {
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var width = ImGui.CalcTextSize(text).X + ImGui.GetStyle().FramePadding.X * 2 + trailingWidth;
        if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + width <= right)
            ImGui.SameLine();
    }
}
