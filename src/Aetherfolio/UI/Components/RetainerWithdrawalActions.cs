using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>主窗口、独立目录与持有检索共用，不因加入需求改变当前页面。</summary>
internal static class RetainerWithdrawalActions
{
    public static void Menu(Workspace state, ItemKey key, Action? openMainWindow = null)
    {
        if (ImGui.MenuItem(state.Text.T("retainer.withdraw.list.add"), false, state.CanEditRetainerWithdrawalList))
            state.AddRetainerWithdrawalItem(key);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            AetherfolioTheme.Tooltip(state.Text.T(state.CanEditRetainerWithdrawalList
                ? "retainer.withdraw.list.addHint" : "retainer.withdraw.list.unavailable"));
        if (ImGui.MenuItem(state.Text.T("retainer.withdraw.list.open")))
        {
            state.OpenRetainerWithdrawalList();
            openMainWindow?.Invoke();
        }
    }
}
