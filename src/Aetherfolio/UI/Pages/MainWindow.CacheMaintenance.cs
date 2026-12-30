using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private void DrawCacheMaintenance()
    {
        Section("maintenance.title", "maintenance.scope");
        ImGui.BeginDisabled(!state.CanResetInventoryCache);
        try
        {
            if (Button("maintenance.clear", "maintenance.clear"))
                state.RequestInventoryCacheReset();
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (!state.InventoryCacheResetBusy && !state.CanResetInventoryCache)
            Theme.Wrapped(T("maintenance.noCharacter"), true);
        if (state.InventoryCacheResetConfirmation)
        {
            Theme.Wrapped(T("maintenance.confirmHint"), color: Theme.Warning);
            if (Button("maintenance.confirm", "maintenance.confirm"))
                state.ConfirmInventoryCacheReset();
            ActionFlow.Next(T("common.cancel"));
            if (Button("common.cancel", "maintenance.cancel"))
                state.CancelInventoryCacheReset();
        }
        if (state.InventoryCacheResetStatusKey is { } status)
            Theme.Wrapped(T(status), color: status == "maintenance.failed" ? Theme.Error : Theme.Accent);
    }
}
