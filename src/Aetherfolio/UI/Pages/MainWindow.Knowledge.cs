using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private void DrawItemLinkButton(ItemKey item, string id)
    {
        ImGui.BeginDisabled(!state.CanPrintItemLink);
        try
        {
            if (Button("info.itemLink", id))
                state.RequestItemLink(item);
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }
}
