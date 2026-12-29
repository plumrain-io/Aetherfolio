using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

internal static class ItemNameInteraction
{
    // 紧跟实际命中控件调用，早于上下文菜单和覆盖绘制的纯文字。
    // 树节点传入标签起点，避免双击折叠箭头时误复制名称。
    public static bool Draw(
        Workspace state,
        string name,
        uint itemId,
        float? labelStartScreenX = null,
        bool showNotice = true,
        float? labelEndScreenX = null)
    {
        if (!ItemNameGesture.IsCopyRequested(state.CopyItemNameOnDoubleClick.Value, labelStartScreenX, labelEndScreenX))
            return false;
        ExceptionBoundary.Run("ui.itemName.copy", () =>
        {
            ImGui.SetClipboardText(name);
            if (showNotice)
                state.NoticeKey = "info.nameCopied";
            state.Trace.Event("ui.itemName.copy", $"itemId={itemId}");
        }, (operation, error) => state.Trace.Fault(operation, error));
        // 命中的双击已消费；复制失败也不再把同一次输入用来切换详情。
        return true;
    }
}
