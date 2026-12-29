using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private void DrawInventoryExport()
    {
        Section("inventoryExport.title", "inventoryExport.scope");
        ImGui.BeginDisabled(!state.CanExportInventory);
        try
        {
            if (Button("inventoryExport.export", "inventoryExport.export"))
                state.RequestInventoryExport();
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T("inventoryExport.hint"));

        ActionFlow.Next(T("common.cancel"));
        ImGui.BeginDisabled(!state.InventoryExportBusy);
        try
        {
            if (Button("common.cancel", "inventoryExport.cancel"))
                state.CancelInventoryExport();
        }
        finally
        {
            ImGui.EndDisabled();
        }

        var result = state.InventoryExportResult;
        ActionFlow.Next(T("inventoryExport.copyPath"));
        ImGui.BeginDisabled(result is null);
        try
        {
            if (Button("inventoryExport.copyPath", "inventoryExport.copyPath") && result is not null)
            {
                ImGui.SetClipboardText(result.FilePath);
                state.NoticeKey = "inventoryExport.pathCopied";
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }

        // 状态和路径始终各占一行，完成/复制的通知不会把后面的诊断表格挤动。
        var status = state.InventoryExportStatusKey;
        var color = status == "inventoryExport.failed" ? Theme.Error
            : status == "inventoryExport.complete" ? Theme.Success : Theme.Muted;
        var statusText = result is null ? T(status)
            : T(result.MissingFiles.Count == 0 ? "inventoryExport.complete" : "inventoryExport.partial",
                new
                {
                    files = result.FileCount,
                    missing = result.MissingFiles.Count
                });
        ImGui.TextColored(color, statusText);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(result is { MissingFiles.Count: > 0 }
                ? statusText + "\n" + string.Join("\n", result.MissingFiles) : statusText);
        var path = result?.FilePath ?? "";
        ImGui.SetNextItemWidth(-1);
        TextInput.WithHint("###inventoryExport.path", T("inventoryExport.pathHint"), ref path, 32767,
            ImGuiInputTextFlags.ReadOnly);
        if (result is not null && ImGui.IsItemHovered())
            Theme.Tooltip(path);
    }
}
