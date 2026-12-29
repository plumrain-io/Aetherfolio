using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed class ItemSearchWindow(Workspace state, Action openDetails, Action<ItemKey> filterByItem, Action<Guid> filterByTag,
    Action<ItemKey> openVendorLocations, Action openMainWindow, ITextureProvider textures)
    : WorkspaceWindow(state.Text, "quick.title", "Aetherfolio.ItemSearch"), IDisposable
{
    private readonly ExceptionCircuitBreaker drawing = new();
    private StyleScope? windowStyle;
    private bool focusInput;
    private readonly ItemSearchInput searchInput = new();
    private CatalogItem? selected;
    private long observedScope = -1, observedResults = -1;
    private string contextTagName = "";
    private readonly LocalTableState table = new("quick.items", state.LocalTableStates);
    private readonly LocalTableProjection<ItemBrowseRow> tableProjection = new();
    private long reconciledProjection = -1;
    private uint? reconciledSelection;
    private string T(string key, object? args = null) => state.Text.T(key, args);
    public void OpenSearch(string? query)
    {
        drawing.Reset();
        focusInput = true;
        selected = null;
        Size = new(600, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new(420, 320), MaximumSize = new(float.MaxValue, float.MaxValue) };
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        state.SearchQuickItems(query);
        Restore();
    }
    private void Report(string operation, Exception error) => state.Trace.Fault(operation, error);
    public override void OnClose() => ExceptionBoundary.Run("ui.quick.close", Close, Report);
    private void Close()
    {
        IsOpen = false;
        selected = null;
        tableProjection.Release();
        state.CloseQuickSearch();
        state.LocalTableStates.Flush();
    }
    public override void PreDraw() => drawing.Run("ui.quick.preDraw", () => windowStyle = Theme.Window(), Report, Close);
    public override void PostDraw()
    {
        var style = windowStyle;
        windowStyle = null;
        ExceptionBoundary.Run("ui.quick.postDraw", () => style?.Dispose(), Report, Close);
    }
    public override void Draw() => drawing.Run("ui.quick.draw", DrawCore, Report, Close);
    private void DrawCore()
    {
        RepairRestoredBounds();
        using var style = Theme.Content();
        using var tooltipArea = Theme.TooltipArea();
        if (observedScope != state.PersonalScopeRevision)
        {
            observedScope = state.PersonalScopeRevision;
            selected = null;
            contextTagName = "";
            tableProjection.Release();
        }
        if (observedResults != state.QuickResultsRevision)
        {
            observedResults = state.QuickResultsRevision;
            selected = state.QuickResults.Rows.FirstOrDefault()?.Item;
        }
        var query = state.QuickQuery;
        if (focusInput)
        {
            ImGui.SetKeyboardFocusHere();
            focusInput = false;
        }
        var submitted = searchInput.Draw(state, "quick.query", "search.regexQuery", ref query,
            Math.Max(1, ImGui.GetContentRegionAvail().X - Theme.Space(68)), ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        state.QuickQuery = query;
        ImGui.SameLine();
        if (ImGui.Button(T("common.search") + "###quick.search") || submitted)
        {
            searchInput.Resolve(state, query);
            selected = null;
            state.SearchQuickItems(query);
        }
        var error = state.QuickError;
        var status = state.QuickBusy ? T("common.loading") : error is not null ? T(error)
            : T("quick.results", new
            {
                count = state.QuickResults.Total,
                page = state.QuickResults.Page + 1,
                pages = state.QuickResults.PageCount
            });
        var retryKey = error == "quick.paused" ? "quick.resume" : "browse.retry";
        var retryWidth = error is null ? 0 : ImGui.CalcTextSize(T(retryKey)).X
            + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X;
        Theme.StatusLine(status, status, error is null ? Theme.Muted : Theme.Warning, state.QuickBusy,
            Math.Max(1, ImGui.GetContentRegionAvail().X - retryWidth));
        if (error is not null)
        {
            ImGui.SameLine();
            if (ImGui.Button(T(retryKey) + "###quick.retry"))
            {
                if (error == "quick.paused")
                    state.RequestRefresh();
                if (state.ItemCatalogFailed)
                    state.LoadItemCatalog();
                state.SearchQuickItems();
            }
        }
        var height = Math.Max(Theme.Space(80), ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * 3);
        if (state.QuickResults.Rows.Count == 0)
        {
            ReconcileSelection(ApplyTable(state.QuickResults.Rows));
            Theme.Wrapped(T("browse.localFilterEmpty"), true);
        }
        else if (ImGui.BeginTable("quick.results", 3,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp
            | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate, new(0, height)))
        {
            try
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                var columns = QuickTableColumns();
                foreach (var column in columns)
                    ImGui.TableSetupColumn(column.Header, column.Flags, column.Width, column.UserId);
                table.DrawHeaders(columns.ToDictionary(x => x.UserId, x => x.Key));
                LocalTableUi.DrawFilterRow(table, columns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable)).ToArray());
                var rows = ApplyTable(state.QuickResults.Rows);
                ReconcileSelection(rows);
                if (rows.Count == 0)
                    LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
                foreach (var row in rows)
                {
                    ImGui.PushID((int)row.Item.Id);
                    try
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextDisabled(row.Item.Id.ToString(state.Text.Culture));
                        ImGui.TableNextColumn();
                        var position = ImGui.GetCursorPos();
                        if (ImGui.Selectable("###select", selected?.Id == row.Item.Id, ImGuiSelectableFlags.AllowDoubleClick, new(0, ImGui.GetTextLineHeight())))
                        {
                            selected = row.Item;
                        }
                        ItemNameInteraction.Draw(state, row.Item.Name, row.Item.Id);
                        DrawContextMenu(row.Item);
                        if (ImGui.IsItemHovered())
                            ItemTooltip.Show(state, textures, state.Game.FindItem(row.Item.Id), row.Item.Name, hq: null);
                        ImGui.SetCursorPos(position);
                        ImGui.TextUnformatted(row.Item.Name);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(row.Item.NativeCategory?.Name ?? row.Item.Category);
                    }
                    finally
                    {
                        ImGui.PopID();
                    }
                }
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        ImGui.BeginDisabled(state.QuickBusy || state.QuickResults.Page <= 0);
        try
        {
            if (ImGui.Button(T("browse.previous") + "###quick.previous"))
            {
                state.QuickPage--;
                state.SearchQuickItems(resetPage: false);
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(state.QuickBusy || state.QuickResults.Page >= state.QuickResults.PageCount - 1);
        try
        {
            if (ImGui.Button(T("browse.next") + "###quick.next"))
            {
                state.QuickPage++;
                state.SearchQuickItems(resetPage: false);
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ImGui.SameLine();
        var hq = state.QuickQuality == ItemQualityFilter.Hq;
        if (ImGui.Checkbox("HQ###quick.hq", ref hq))
        {
            state.QuickQuality = hq ? ItemQualityFilter.Hq : ItemQualityFilter.Nq;
            selected = null;
            state.SearchQuickItems();
        }
        ImGui.BeginDisabled(selected is null || state.QuickBusy);
        try
        {
            if (ImGui.Button(T("info.itemLink") + "###quick.link") && selected is { } item)
                state.RequestItemLink(new(item.Id, hq));
            ImGui.SameLine();
            if (ImGui.Button(T("quick.details") + "###quick.details") && selected is { } details)
            {
                state.OpenItemInformation(new(details.Id, details.Name, details.Category, details.CanHq, details.IconId), hq);
                openDetails();
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }
    private void DrawContextMenu(CatalogItem item)
    {
        if (!ImGui.BeginPopupContextItem("quick.context", ImGuiPopupFlags.MouseButtonRight))
            return;
        try
        {
            if (ImGui.MenuItem(T("info.copyName")))
            {
                ImGui.SetClipboardText(item.Name);
                state.NoticeKey = "info.nameCopied";
                state.Trace.Event("ui.quick.copyName", $"itemId={item.Id}");
            }
            var quickLink = new ItemKey(item.Id,
                item.CanHq && state.QuickQuality == ItemQualityFilter.Hq);
            if (ImGui.MenuItem(T(quickLink.IsHQ ? "info.itemLinkHq" : "info.itemLinkNq"), false, state.CanPrintItemLink))
                state.RequestItemLink(quickLink);
            NotebookActions.Menu(state, item.Id);
            ItemExternalReferenceMenu.Draw(state, item.Id);
            if (item.CanHq)
            {
                ItemTagContextMenu.DrawQualities(state, item.Id, ref contextTagName, filterByTag);
                foreach (var hq in new[] { false, true })
                {
                    if (!ImGui.BeginMenu(hq ? "HQ" : "NQ"))
                        continue;
                    try
                    {
                        DrawActions(new(item.Id, hq));
                    }
                    finally
                    {
                        ImGui.EndMenu();
                    }
                }
            }
            else
                DrawActions(new(item.Id));
        }
        finally
        {
            ImGui.EndPopup();
        }

        void DrawActions(ItemKey key)
        {
            RetainerWithdrawalActions.Menu(state, key, openMainWindow);
            if (ImGui.MenuItem(T(key.IsHQ ? "info.itemLinkHq" : "info.itemLinkNq"), false, state.CanPrintItemLink))
                state.RequestItemLink(key);
            if (!item.CanHq)
                ItemTagContextMenu.Draw(state, key, ref contextTagName, filterByTag);
            if (ImGui.MenuItem(T("browse.filterThisItem")))
                filterByItem(key);
            if (ImGui.MenuItem(T("quick.details")))
            {
                state.OpenItemInformation(new(item.Id, item.Name, item.Category, item.CanHq, item.IconId), key.IsHQ);
                openDetails();
            }
            if (state.HasKnownVendorSource(key) && ImGui.MenuItem(T("info.findVendorLocations")))
                openVendorLocations(key);
        }
    }

    private IReadOnlyList<ItemBrowseRow> ApplyTable(IReadOnlyList<ItemBrowseRow> rows)
        => tableProjection.Get(rows, table, ProjectionColumns, context: state.Text.Locale);

    private IReadOnlyList<LocalTableColumn<ItemBrowseRow>> ProjectionColumns()
        => QuickTableColumns()
            .Select(x => new LocalTableColumn<ItemBrowseRow>(x.Key, x.FilterValue, x.Comparer)).ToArray();

    private void ReconcileSelection(IReadOnlyList<ItemBrowseRow> rows)
    {
        if (reconciledProjection == tableProjection.Revision && reconciledSelection == selected?.Id)
        {
            return;
        }
        if (selected is { } current)
        {
            selected = rows.FirstOrDefault(x => x.Item.Id == current.Id)?.Item ?? rows.FirstOrDefault()?.Item;
        }
        reconciledProjection = tableProjection.Revision;
        reconciledSelection = selected?.Id;
    }

    private IReadOnlyList<QuickTableColumn> QuickTableColumns() =>
    [
        new("id", 1, T("browse.id"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(54), true,
            x => x.Item.Id.ToString(state.Text.Culture), (a, b) => a.Item.Id.CompareTo(b.Item.Id)),
        new("item", 2, T("ui.table.item"), ImGuiTableColumnFlags.WidthStretch, 2, true,
            x => x.Item.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Item.Name, b.Item.Name)),
        new("category", 3, T("browse.category"), ImGuiTableColumnFlags.WidthStretch, 1, true,
            x => x.Item.NativeCategory?.Name ?? x.Item.Category,
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Item.NativeCategory?.Name ?? a.Item.Category, b.Item.NativeCategory?.Name ?? b.Item.Category)),
    ];

    private sealed record QuickTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Width,
        bool Filterable, Func<ItemBrowseRow, string?> FilterValue, Comparison<ItemBrowseRow> Comparer);
    public void Dispose() => Close();
}
