using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>
/// 名称双击与单击详情共用的输入判定；只保存待选中的稳定键，不持有行或计时器。
/// 窄窗会替换列表时，等待宿主的双击间隔，避免第一次点击抢走第二次点击。
/// </summary>
internal sealed class ItemNameGesture
{
    private double selectionDue;

    public uint PendingSelectionId
    {
        get; private set;
    }

    public static bool IsCopyRequested(bool enabled, float? labelStartScreenX = null, float? labelEndScreenX = null)
        => enabled
            && ImGui.IsItemHovered()
            && (!labelStartScreenX.HasValue || ImGui.GetMousePos().X >= labelStartScreenX.Value)
            && (!labelEndScreenX.HasValue || ImGui.GetMousePos().X <= labelEndScreenX.Value)
            && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);

    public void SelectAfterDoubleClick(uint id)
    {
        PendingSelectionId = id;
        selectionDue = ImGui.GetTime() + ImGui.GetIO().MouseDoubleClickTime;
    }

    public uint TakeSelection()
    {
        if (PendingSelectionId == 0 || ImGui.GetTime() < selectionDue
            || ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            return 0;
        }

        var id = PendingSelectionId;
        CancelSelection();
        return id;
    }

    public void CancelSelection()
    {
        PendingSelectionId = 0;
        selectionDue = 0;
    }
}
