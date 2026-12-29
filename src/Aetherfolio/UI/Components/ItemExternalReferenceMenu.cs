using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

internal static class ItemExternalReferenceMenu
{
    public static void Draw(Workspace state, uint itemId)
    {
        if (!ImGui.BeginMenu(state.Text.T("external.menu")))
            return;
        try
        {
            DrawEntries(state, itemId);
        }
        finally
        {
            ImGui.EndMenu();
        }
    }

    public static void DrawEntries(Workspace state, uint itemId)
    {
        foreach (var site in Enum.GetValues<ItemReferenceSite>())
        {
            if (state.ExternalReferenceUrl(itemId, site) is not null
                && ImGui.MenuItem(state.Text.T("external." + site.ToString().ToLowerInvariant())))
                state.OpenExternalReference(itemId, site);
        }
    }
}
