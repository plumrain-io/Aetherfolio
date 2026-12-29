using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>只消费当前角色的托管库存；查询、分页与主页面和目录检索互不干扰。</summary>
public sealed class OwnedItemSearchWindow(Workspace state, Action openDetails, Action<ItemKey> filterByItem, Action<Guid> filterByTag,
    Action<ItemKey> openVendorLocations, Action openMainWindow, ITextureProvider textures)
    : WorkspaceWindow(state.Text, "owned.title", "Aetherfolio.OwnedSearch"), IDisposable
{
    private readonly ExceptionCircuitBreaker drawing = new();
    private StyleScope? windowStyle;
    private bool focusInput;
    private readonly ItemSearchInput searchInput = new();
    private ItemBrowseRow? selected;
    private long observedScope = -1, observedResults = -1;
    private string contextTagName = "";
    private readonly LocalTableState table = new("quick.owned-items", state.LocalTableStates);
    private readonly LocalTableProjection<ItemBrowseRow> tableProjection = new();
    private long reconciledProjection = -1;
    private ItemKey? reconciledSelection;
    private static readonly string[] QualityKeys = ["browse.all", "browse.nq", "browse.hq"];
    private string T(string key, object? args = null) => state.Text.T(key, args);

    public void OpenSearch(string? query)
    {
        drawing.Reset();
        focusInput = true;
        selected = null;
        Size = new(640, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new(460, 320), MaximumSize = new(float.MaxValue, float.MaxValue) };
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        state.SearchOwnedItems(query);
        Restore();
    }
    private void Report(string operation, Exception error) => state.Trace.Fault(operation, error);
    private void Close()
    {
        IsOpen = false;
        selected = null;
        tableProjection.Release();
        state.CloseOwnedSearch();
        state.LocalTableStates.Flush();
    }
    public override void OnClose() => ExceptionBoundary.Run("ui.owned.close", Close, Report);
    public override void PreDraw() => drawing.Run("ui.owned.preDraw", () => windowStyle = Theme.Window(), Report, Close);
    public override void PostDraw()
    {
        var style = windowStyle;
        windowStyle = null;
        ExceptionBoundary.Run("ui.owned.postDraw", () => style?.Dispose(), Report, Close);
    }
    public override void Draw() => drawing.Run("ui.owned.draw", DrawCore, Report, Close);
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
        if (observedResults != state.OwnedResultsRevision)
        {
            observedResults = state.OwnedResultsRevision;
            selected = state.OwnedResults.Rows.FirstOrDefault(x => x.Key == selected?.Key)
                ?? state.OwnedResults.Rows.FirstOrDefault();
        }
        DrawQuery();
        DrawFilters();
        DrawStatus();
        var height = Math.Max(1, ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * 2);
        DrawResults(height);
        DrawFooter();
    }
    private void DrawQuery()
    {
        var query = state.OwnedQuery;
        var buttonWidth = ImGui.CalcTextSize(T("common.search")).X + ImGui.GetStyle().FramePadding.X * 2;
        if (focusInput)
        {
            ImGui.SetKeyboardFocusHere();
            focusInput = false;
        }
        var submitted = searchInput.Draw(state, "owned.query", "search.regexQuery", ref query,
            Math.Max(1, ImGui.GetContentRegionAvail().X - buttonWidth - ImGui.GetStyle().ItemSpacing.X),
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        state.OwnedQuery = query;
        ImGui.SameLine();
        if (ImGui.Button(T("common.search") + "###owned.search") || submitted)
        {
            searchInput.Resolve(state, query);
            state.SearchOwnedItems(query);
        }
    }
    private void DrawFilters()
    {
        if (!ImGui.BeginTable("owned.filters", 2, ImGuiTableFlags.SizingStretchSame))
            return;
        try
        {
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(T("storage.source"));
            if (InventorySourceChoices.Draw("owned.source", state.OwnedSource, key => T(key), out var source))
            {
                state.OwnedSource = source;
                state.SearchOwnedItems();
            }
            ImGui.TableNextColumn();
            if (Choice("browse.quality", "owned.quality", QualityKeys, (int)state.OwnedQuality) is { } quality)
            {
                state.OwnedQuality = (ItemQualityFilter)quality;
                state.SearchOwnedItems();
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }
    private int? Choice(string label, string id, string[] keys, int value)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(T(label));
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("###" + id, T(keys[value])))
            return null;
        try
        {
            for (var i = 0; i < keys.Length; i++)
                if (ImGui.Selectable(T(keys[i]) + "###" + id + "." + i, value == i))
                    return i;
            return null;
        }
        finally
        {
            ImGui.EndCombo();
        }
    }
    private void DrawStatus()
    {
        // 名称目录失败不阻止按ID检索已有数量，同时保留本窗口的显式重试入口。
        var error = state.OwnedError ?? (state.ItemCatalogFailed ? "owned.catalogFailed" : null);
        var empty = state.OwnedResults.Total == 0;
        var status = state.OwnedBusy ? T("common.loading") : error is not null ? T(error)
            : empty ? T("owned.empty") : T("owned.results", new
            {
                count = state.OwnedResults.Total,
                page = state.OwnedResults.Page + 1,
                pages = state.OwnedResults.PageCount
            });
        var retryKey = error == "quick.paused" ? "quick.resume" : "browse.retry";
        var retryWidth = error is null ? 0 : ImGui.CalcTextSize(T(retryKey)).X
            + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X;
        Theme.StatusLine(status, status + "\n" + T(empty ? "owned.emptyHint" : "owned.hint"),
            error is null ? Theme.Muted : Theme.Warning, state.OwnedBusy, Math.Max(1, ImGui.GetContentRegionAvail().X - retryWidth));
        if (error is null)
            return;
        ImGui.SameLine();
        if (ImGui.Button(T(retryKey) + "###owned.retry"))
        {
            if (error == "quick.paused")
                state.RequestRefresh();
            if (state.ItemCatalogFailed)
                state.LoadItemCatalog();
            state.SearchOwnedItems();
        }
    }
    private void DrawResults(float height)
    {
        if (state.OwnedResults.Rows.Count == 0)
        {
            ReconcileSelection(ApplyTable(state.OwnedResults.Rows));
            Theme.Wrapped(T("browse.localFilterEmpty"), true);
            return;
        }
        var columns = OwnedTableColumns();
        var minimum = Theme.Space(180) + columns.Skip(1).Sum(x => x.Width + 2 * ImGui.GetStyle().CellPadding.X);
        if (!ImGui.BeginTable("owned.results", columns.Count,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.ScrollX | ImGuiTableFlags.SizingStretchProp
            | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate,
            new(0, height), Math.Max(minimum, ImGui.GetContentRegionAvail().X)))
            return;
        try
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            foreach (var column in columns)
                ImGui.TableSetupColumn(column.Header, column.Flags, column.Width, column.UserId);
            table.DrawHeaders(columns.ToDictionary(x => x.UserId, x => x.Key));
            LocalTableUi.DrawFilterRow(table, columns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable)).ToArray());
            var rows = ApplyTable(state.OwnedResults.Rows);
            ReconcileSelection(rows);
            if (rows.Count == 0)
                LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
            foreach (var row in rows)
            {
                ImGui.PushID((int)row.Key.ItemId);
                ImGui.PushID(row.Key.IsHQ ? 1 : 0);
                try
                {
                    DrawItem(row);
                }
                finally
                {
                    ImGui.PopID();
                    ImGui.PopID();
                }
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private IReadOnlyList<ItemBrowseRow> ApplyTable(IReadOnlyList<ItemBrowseRow> rows)
        => tableProjection.Get(rows, table, ProjectionColumns, context: state.Text.Locale);

    private IReadOnlyList<LocalTableColumn<ItemBrowseRow>> ProjectionColumns()
        => OwnedTableColumns()
            .Select(x => new LocalTableColumn<ItemBrowseRow>(x.Key, x.FilterValue, x.Comparer)).ToArray();

    private void ReconcileSelection(IReadOnlyList<ItemBrowseRow> rows)
    {
        if (reconciledProjection == tableProjection.Revision && reconciledSelection == selected?.Key)
        {
            return;
        }
        if (selected is { } current)
        {
            selected = rows.FirstOrDefault(x => x.Key == current.Key) ?? rows.FirstOrDefault();
        }
        reconciledProjection = tableProjection.Revision;
        reconciledSelection = selected?.Key;
    }

    private IReadOnlyList<OwnedTableColumn> OwnedTableColumns() =>
    [
        new("item", 1, T("ui.table.item"), ImGuiTableColumnFlags.WidthStretch, 1, true,
            x => x.Item.Name + " " + (x.Key.IsHQ ? "HQ" : "NQ"),
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Item.Name, b.Item.Name)),
        new("current", 2, T("storage.currentColumn"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(86), true,
            x => x.Holdings.Current.Quantity?.ToString(state.Text.Culture) ?? "-", (a, b) => Nullable.Compare(a.Holdings.Current.Quantity, b.Holdings.Current.Quantity)),
        new("equipped", 7, T("storage.source.equipped"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(86), true,
            x => x.Holdings.EquippedKnownQuantity?.ToString(state.Text.Culture) ?? "-", (a, b) => Nullable.Compare(a.Holdings.EquippedKnownQuantity, b.Holdings.EquippedKnownQuantity)),
        new("armory", 6, T("storage.source.armory"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(86), true,
            x => x.Holdings.ArmoryKnownQuantity?.ToString(state.Text.Culture) ?? "-", (a, b) => Nullable.Compare(a.Holdings.ArmoryKnownQuantity, b.Holdings.ArmoryKnownQuantity)),
        new("retainer", 3, T("storage.retainerColumn"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(86), true,
            x => x.Holdings.RetainersKnownQuantity?.ToString(state.Text.Culture) ?? "-", (a, b) => Nullable.Compare(a.Holdings.RetainersKnownQuantity, b.Holdings.RetainersKnownQuantity)),
        new("market", 5, T("storage.retainerMarket"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(78), true,
            x => x.Holdings.RetainerMarketKnownQuantity?.ToString(state.Text.Culture) ?? "-", (a, b) => Nullable.Compare(a.Holdings.RetainerMarketKnownQuantity, b.Holdings.RetainerMarketKnownQuantity)),
        new("saddlebag", 4, T("storage.saddlebagColumn"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(78), true,
            x => x.Holdings.SaddlebagKnownQuantity?.ToString(state.Text.Culture) ?? "-", (a, b) => Nullable.Compare(a.Holdings.SaddlebagKnownQuantity, b.Holdings.SaddlebagKnownQuantity)),
    ];

    private sealed record OwnedTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Width,
        bool Filterable, Func<ItemBrowseRow, string?> FilterValue, Comparison<ItemBrowseRow> Comparer);
    private void DrawItem(ItemBrowseRow row)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var flags = ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.OpenOnArrow;
        if (!state.CopyItemNameOnDoubleClick.Value)
            flags |= ImGuiTreeNodeFlags.OpenOnDoubleClick;
        if (selected?.Key == row.Key)
            flags |= ImGuiTreeNodeFlags.Selected;
        if (state.OwnedResults.Total == 1)
            ImGui.SetNextItemOpen(true, ImGuiCond.Once);
        var labelX = ImGui.GetCursorPosX() + ImGui.GetTreeNodeToLabelSpacing();
        var labelStartScreenX = ImGui.GetCursorScreenPos().X + ImGui.GetTreeNodeToLabelSpacing();
        var open = ImGui.TreeNodeEx("###owned.item", flags);
        // TreeNode成功已取得树作用域；后续菜单/提示失败也必须TreePop。
        try
        {
            if (ImGui.IsItemClicked())
                selected = row;
            ItemNameInteraction.Draw(state, row.Item.Name, row.Item.Id, labelStartScreenX);
            DrawContextMenu(row);
            DrawTreeLabel(labelX, row.Item.Name + QualityMark(row.Key));
            if (ImGui.IsItemHovered())
                ItemTooltip.Show(state, textures, state.Game.FindItem(row.Item.Id), row.Item.Name, row.Key.IsHQ);
            ImGui.TableNextColumn();
            Number(state.FormatCount(row.Holdings.Current.Quantity), row.Holdings.Current.Quality != DataQuality.Fresh);
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("owned.currentState", new
                {
                    quality = T("ui.inventoryQuality." + row.Holdings.Current.Quality.ToString().ToLowerInvariant())
                }));
            ImGui.TableNextColumn();
            Number(state.FormatCount(row.Holdings.EquippedKnownQuantity));
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("storage.equippedHint"));
            ImGui.TableNextColumn();
            Number(state.FormatCount(row.Holdings.ArmoryKnownQuantity));
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("storage.armoryHint"));
            ImGui.TableNextColumn();
            Number(state.FormatCount(row.Holdings.RetainersKnownQuantity), true);
            ImGui.TableNextColumn();
            Number((row.Holdings.MarketEstimated ? "≈" : "") + state.FormatCount(row.Holdings.RetainerMarketKnownQuantity), true);
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("storage.retainerMarketHint"));
            ImGui.TableNextColumn();
            Number(state.FormatCount(row.Holdings.SaddlebagKnownQuantity), true);
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("storage.saddlebagCacheHint"));
            if (open)
                DrawLocations(row);
        }
        finally
        {
            if (open)
            {
                ImGui.TableSetColumnIndex(0);
                ImGui.TreePop();
            }
        }
    }
    private void DrawLocations(ItemBrowseRow row)
    {
        var owners = state.RetainerInventory.DisplayOrder.Order(
            row.Locations.GroupBy(x => (x.Source, x.Owner)), x => x.Key.Source, x => x.Key.Owner).ToArray();
        foreach (var owner in owners)
        {
            ImGui.PushID(owner.Key.Source);
            ImGui.PushID(owner.Key.Owner);
            try
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (owners.Length == 1)
                    ImGui.SetNextItemOpen(true, ImGuiCond.Once);
                var labelX = ImGui.GetCursorPosX() + ImGui.GetTreeNodeToLabelSpacing();
                var open = ImGui.TreeNodeEx("###owned.owner", ImGuiTreeNodeFlags.SpanAvailWidth);
                try
                {
                    DrawContextMenu(row);
                    DrawTreeLabel(labelX, owner.Key.Source == "current" ? T("storage.source.current")
                        : StorageLabels.SourceOwner(state, owner.Key.Source, owner.Key.Owner));
                    ImGui.TableNextColumn();
                    if (owner.Key.Source == "current")
                        Number(state.FormatCount(owner.Sum(x => x.Quantity)), owner.Any(x => x.Quality != DataQuality.Fresh));
                    ImGui.TableNextColumn();
                    if (owner.Key.Source == "equipped")
                        Number(state.FormatCount(owner.Sum(x => x.Quantity)), owner.Any(x => x.Quality != DataQuality.Fresh));
                    ImGui.TableNextColumn();
                    if (owner.Key.Source == "armory")
                        Number(state.FormatCount(owner.Sum(x => x.Quantity)), owner.Any(x => x.Quality != DataQuality.Fresh));
                    ImGui.TableNextColumn();
                    if (owner.Key.Source == "retainer")
                        Number(state.FormatCount(OwnerQuantity(owner, false)), true);
                    ImGui.TableNextColumn();
                    if (owner.Key.Source == "retainer")
                        Number((owner.Any(x => x.IsMarketEstimate) ? "≈" : "") + state.FormatCount(OwnerQuantity(owner, true)), true);
                    ImGui.TableNextColumn();
                    if (owner.Key.Source == "saddlebag")
                        Number(state.FormatCount(owner.Sum(x => x.Quantity)), true);
                    if (open)
                        foreach (var location in owner.OrderBy(x => x.Container).ThenBy(x => x.Slot))
                            DrawLocation(row, location);
                }
                finally
                {
                    if (open)
                    {
                        ImGui.TableSetColumnIndex(0);
                        ImGui.TreePop();
                    }
                }
            }
            finally
            {
                ImGui.PopID();
                ImGui.PopID();
            }
        }
    }
    private static long? OwnerQuantity(IEnumerable<StorageLocation> owner, bool sale)
    {
        var rows = owner.Where(x => (x.Container == RetainerMarketSnapshot.ContainerId) == sale).ToArray();
        return rows.Length == 0 ? null : rows.Sum(x => x.Quantity);
    }
    private void DrawLocation(ItemBrowseRow row, StorageLocation location)
    {
        ImGui.PushID((int)location.Container);
        ImGui.PushID(location.Slot);
        try
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(T("owned.location", new
            {
                container = StorageLabels.Container(state, location.Container),
                slot = StorageLabels.Position(state, location)
            }));
            DrawContextMenu(row);
            if (ImGui.IsItemHovered())
                StoragePositionTooltip.Show(state, location);
            ImGui.TableNextColumn();
            if (location.Source == "current")
                Number(state.FormatCount(location.Quantity), location.Quality != DataQuality.Fresh);
            ImGui.TableNextColumn();
            if (location.Source == "equipped")
                Number(state.FormatCount(location.Quantity), location.Quality != DataQuality.Fresh);
            ImGui.TableNextColumn();
            if (location.Source == "armory")
                Number(state.FormatCount(location.Quantity), location.Quality != DataQuality.Fresh);
            ImGui.TableNextColumn();
            if (location.Source == "retainer" && location.Container != RetainerMarketSnapshot.ContainerId)
                Number(state.FormatCount(location.Quantity), true);
            ImGui.TableNextColumn();
            if (location.Source == "retainer" && location.Container == RetainerMarketSnapshot.ContainerId)
                Number((location.IsMarketEstimate ? "≈" : "") + state.FormatCount(location.Quantity), true);
            ImGui.TableNextColumn();
            if (location.Source == "saddlebag")
                Number(state.FormatCount(location.Quantity), true);
        }
        finally
        {
            ImGui.PopID();
            ImGui.PopID();
        }
    }
    private static void DrawTreeLabel(float labelX, string value)
    {
        // 空标签节点的SameLine起点可能落在箭头内；用节点起点及宿主字体间距定位文字。
        ImGui.SameLine(0, 0);
        ImGui.SetCursorPosX(labelX);
        ImGui.TextUnformatted(value);
    }
    private static unsafe string QualityMark(ItemKey item)
    {
        if (!item.IsHQ)
            return "";
        var glyph = ImGui.GetFont().FindGlyphNoFallback(0xE03C);
        return glyph != null && glyph->Visible != 0 ? " \uE03C" : " HQ";
    }
    private string ItemHint(ItemBrowseRow row) => row.Item.Name + "\n#" + row.Item.Id + " · " + (row.Key.IsHQ ? "HQ" : "NQ")
        + " · " + (row.Item.NativeCategory?.Name ?? row.Item.Category);
    private static void Number(string text, bool historical = false)
    {
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X));
        if (historical)
            ImGui.TextColored(Theme.Warning, text);
        else
            ImGui.TextUnformatted(text);
    }
    private void DrawContextMenu(ItemBrowseRow row)
    {
        if (!ImGui.BeginPopupContextItem("owned.context", ImGuiPopupFlags.MouseButtonRight))
            return;
        try
        {
            selected = row;
            if (ImGui.MenuItem(T("info.copyName")))
                CopyName(row);
            NotebookActions.Menu(state, row.Item.Id);
            ItemExternalReferenceMenu.Draw(state, row.Item.Id);
            RetainerWithdrawalActions.Menu(state, row.Key, openMainWindow);
            if (ImGui.MenuItem(T(row.Key.IsHQ ? "info.itemLinkHq" : "info.itemLinkNq"), false, state.CanPrintItemLink))
                state.RequestItemLink(row.Key);
            ItemTagContextMenu.Draw(state, row.Key, ref contextTagName, filterByTag);
            if (ImGui.MenuItem(T("browse.filterThisItem")))
                filterByItem(row.Key);
            if (ImGui.MenuItem(T("quick.details")))
                Details(row);
            if (state.HasKnownVendorSource(row.Key) && ImGui.MenuItem(T("info.findVendorLocations")))
                openVendorLocations(row.Key);
        }
        finally
        {
            ImGui.EndPopup();
        }
    }
    private void CopyName(ItemBrowseRow row)
    {
        ImGui.SetClipboardText(row.Item.Name);
        state.NoticeKey = "info.nameCopied";
        state.Trace.Event("ui.owned.copyName", $"itemId={row.Key.ItemId}");
    }
    private void Details(ItemBrowseRow row)
    {
        state.OpenItemInformation(row);
        openDetails();
    }
    private void DrawFooter()
    {
        ImGui.BeginDisabled(state.OwnedBusy || state.OwnedResults.Page <= 0);
        try
        {
            if (ImGui.Button(T("browse.previous") + "###owned.previous"))
            {
                state.OwnedPage--;
                state.SearchOwnedItems(resetPage: false);
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(state.OwnedBusy || state.OwnedResults.Page >= state.OwnedResults.PageCount - 1);
        try
        {
            if (ImGui.Button(T("browse.next") + "###owned.next"))
            {
                state.OwnedPage++;
                state.SearchOwnedItems(resetPage: false);
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ImGui.BeginDisabled(selected is null || state.OwnedBusy);
        try
        {
            if (ImGui.Button(T("info.copyName") + "###owned.copy") && selected is { } copy)
                CopyName(copy);
            ImGui.SameLine();
            ImGui.BeginDisabled(!state.CanPrintItemLink);
            try
            {
                if (ImGui.Button(T("info.itemLink") + "###owned.link") && selected is { } link)
                    state.RequestItemLink(link.Key);
            }
            finally
            {
                ImGui.EndDisabled();
            }
            ImGui.SameLine();
            if (ImGui.Button(T("quick.details") + "###owned.details") && selected is { } details)
                Details(details);
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }
    public void Dispose() => Close();
}
