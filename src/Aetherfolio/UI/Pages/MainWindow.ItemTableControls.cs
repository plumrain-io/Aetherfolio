using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private bool ItemColumnApplicable(string key) => key switch
    {
        "select" => itemBatchMode,
        "quality" => state.BrowseScope != ItemBrowseScope.Catalog,
        "market" => state.Storage.Any(x => x.Source == "retainer" && x.Container == RetainerMarketSnapshot.ContainerId),
        _ => true
    };

    private bool ItemColumnCore(string key) => key is "item" or "current" or "retainer" or "select"
        || state.BrowseScope == ItemBrowseScope.Personal && key is "tag" or "retain";

    private bool ItemColumnVisible(ItemTableColumn column, int mode, bool applicable)
    {
        if (!applicable)
            return false;
        if (ItemColumnCore(column.Key))
            return true;
        if (itemTable.Columns.TryGetValue(column.Key, out var visible))
            return visible;
        return column.DefaultVisible && (!ItemComponents.AutomaticColumns || column.Priority <= mode);
    }

    private void DrawItemTableTools(IReadOnlyList<ItemTableColumn> columns, int mode)
    {
        var count = itemTable.Filters.Count;
        var label = T("table.filters", new
        {
            count
        });
        if (ImGui.Button(label + "###items.table.filters"))
            ImGui.OpenPopup("items.table.filters.popup");
        ImGui.SetNextWindowSizeConstraints(new(Theme.Space(280), 0), new(Theme.Space(480), Theme.Space(600)));
        if (ImGui.BeginPopup("items.table.filters.popup"))
        {
            try
            {
                ImGui.TextDisabled(T("table.pageScope"));
                foreach (var column in columns.Where(x => x.Filterable))
                {
                    ImGui.TextUnformatted(column.Header);
                    var value = itemTable.Filter(column.Key);
                    ImGui.SetNextItemWidth(Theme.Space(260));
                    if (TextInput.Draw("###items.filter." + column.Key, ref value, UserInputLimits.ColumnFilter))
                        itemTable.SetFilter(column.Key, value);
                }
                if (Button("table.clearFilters", "items.table.clearFilters"))
                    itemTable.ClearFilters();
            }
            finally
            {
                ImGui.EndPopup();
            }
        }
        ImGui.SameLine();
        if (Button("table.columns", "items.table.columns"))
            ImGui.OpenPopup("items.table.columns.popup");
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("table.autoHidden"));
        if (ImGui.BeginPopup("items.table.columns.popup"))
        {
            try
            {
                ImGui.Checkbox(Label("table.autoColumns", "items.table.autoColumns"), ref ItemComponents.AutomaticColumns);
                ImGui.Separator();
                foreach (var column in columns)
                {
                    var applicable = ItemColumnApplicable(column.Key);
                    if (!applicable)
                        continue;
                    var core = ItemColumnCore(column.Key);
                    var visible = ItemColumnVisible(column, mode, applicable);
                    ImGui.BeginDisabled(core);
                    try
                    {
                        if (ImGui.Checkbox(column.Header + "###column." + column.Key, ref visible))
                            itemTable.SetColumnVisible(column.Key, visible);
                    }
                    finally
                    {
                        ImGui.EndDisabled();
                    }
                }
                if (Button("table.resetColumns", "items.table.resetColumns"))
                {
                    itemTable.ResetColumns();
                    ItemComponents.AutomaticColumns = true;
                    ItemComponents.ResetColumnWidths = true;
                }
            }
            finally
            {
                ImGui.EndPopup();
            }
        }
        if (itemTable.Sorts.Count > 0)
        {
            ImGui.SameLine();
            if (ImGui.Button(T("table.sorts", new
            {
                count = itemTable.Sorts.Count
            }) + "###items.table.sorts"))
                ImGui.OpenPopup("items.table.sorts.popup");
            if (ImGui.BeginPopup("items.table.sorts.popup"))
            {
                try
                {
                    foreach (var sort in itemTable.Sorts)
                    {
                        var column = columns.FirstOrDefault(x => x.Key == sort.Key);
                        ImGui.TextUnformatted((column?.Header ?? sort.Key) + (sort.Descending ? " ↓" : " ↑"));
                    }
                    if (Button("table.clearSorts", "items.table.clearSorts"))
                        itemTable.AcceptSortSpecs([], true);
                }
                finally
                {
                    ImGui.EndPopup();
                }
            }
        }
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("table.quantityHelp") + "\n" + T("table.pageScope"));
    }
}
