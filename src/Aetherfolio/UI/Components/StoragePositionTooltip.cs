using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.UI;

internal static class StoragePositionTooltip
{
    public static void Show(Workspace state, StorageLocation location)
    {
        var container = state.Storage.FirstOrDefault(x => x.Source == location.Source && x.Owner == location.Owner && x.Container == location.Container);
        var grid = StoragePositionGrid.Create(container, location);
        var text = state.Text;
        var owner = location.Source == "current" ? text.T("storage.source.current")
            : StorageLabels.SourceOwner(state, location.Source, location.Owner);
        if (location.Source == "armory")
            owner += " · " + StorageLabels.Container(state, location.Container);
        var lines = new List<string> { owner + " · " + StorageLabels.Position(state, location) };
        if (grid is not null)
        {
            lines.Add(text.T("storage.gridPosition", new
            {
                row = grid.Row + 1,
                column = grid.Column + 1
            }));
        }
        lines.Add(text.T("storage.slotQuantity", new
        {
            count = state.FormatCount(location.Quantity)
        }) + (location.Quality == DataQuality.Fresh ? "" : " · "
            + text.T("ui.inventoryQuality." + location.Quality.ToString().ToLowerInvariant())));
        AetherfolioTheme.Tooltip(string.Join("\n", lines), grid);
    }
}
