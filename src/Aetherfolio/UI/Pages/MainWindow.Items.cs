using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private ref bool showItemFilters => ref state.ItemPage.ShowFilters;
    private void OpenItemInformation(ItemFact item, bool hq)
    {
        // Only a new session chooses its default host. An explicitly detached detail stays floating.
        var wasOpen = state.ItemInformation.IsOpen;
        state.OpenItemInformation(item, hq);
        if (!wasOpen && CanAttachInformation)
            Information?.Attach();
    }
    private void DrawItemsCore()
    {
        var activeSaved = state.SavedFilters.FirstOrDefault(x => x.Id == activeSavedFilter);
        if (activeSaved is not null && activeSaved.Filter != ItemBrowseFilter.FromQuery(state.CurrentItemQuery()))
            activeSavedFilter = null;
        if (Button("page.refresh.inventory", "items.refresh", true))
        {
            if (state.ItemCatalogFailed)
                state.LoadItemCatalog();
            else
            {
                state.RequestRefresh();
                state.BrowseItems(false);
            }
        }
        if (state.BrowseScope == ItemBrowseScope.Inventory && !itemBatchMode)
        {
            ActionFlow.Next(T("storage.preview"));
            using (var style = Theme.Button(false, showSlotView))
                if (ImGui.Button(Label("storage.preview", "items.view.preview")))
                    showSlotView = true;
            ActionFlow.Next(T("storage.list"));
            using (var style = Theme.Button(false, !showSlotView))
                if (ImGui.Button(Label("storage.list", "items.view.list")))
                    showSlotView = false;
        }
        ActionFlow.Next(T("storage.source"), Theme.Space(160));
        DrawStorageSourceChoice();
        if (state.BrowseScope == ItemBrowseScope.Catalog)
        {
            var ownedOnly = state.CatalogOwnedOnly.Value;
            if (ImGui.Checkbox(Label("browse.ownedOnly", "items.ownedOnly"), ref ownedOnly))
                state.SetCatalogOwnedOnly(ownedOnly);
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("browse.ownedOnlyHint"));
            if (state.CatalogOwnedOnly.ErrorKey is { } preferenceError)
                Theme.Wrapped(T(preferenceError), color: Theme.Warning);
        }
        var query = state.Query;
        var filterLabel = HasItemFilters ? "browse.filtersActive" : "browse.filters";
        var actionsWidth = ImGui.CalcTextSize(T("common.search")).X + ImGui.CalcTextSize(T(filterLabel)).X
            + ImGui.GetStyle().FramePadding.X * 4 + ImGui.GetStyle().ItemSpacing.X * 2;
        var inlineActions = ImGui.GetContentRegionAvail().X >= Theme.Space(220) + actionsWidth;
        var submitted = itemSearchInput.Draw(state, "items.query", state.BrowseRegex ? "search.regexQuery" : "browse.query", ref query,
            Math.Max(Theme.Space(160), ImGui.GetContentRegionAvail().X - (inlineActions ? actionsWidth : 0)),
            tooltipKey: state.BrowseRegex ? "search.regexHint" : "browse.queryHint");
        state.Query = query;
        if (inlineActions)
            ImGui.SameLine();
        if (Button("common.search", "items.search", true) || submitted)
        {
            itemSearchInput.Resolve(state, query);
            state.SubmitItemSearch();
        }
        ImGui.SameLine();
        using (var style = Theme.Button(false, showItemFilters || HasItemFilters))
            if (ImGui.Button(Label(filterLabel, "items.filters.toggle")))
                showItemFilters = !showItemFilters;
        DrawCategoryNavigation();
        if (showItemFilters)
        {
            DrawSavedItemFilterControls();
            DrawItemFilters();
        }
        DrawSaveItemFilterDialog();
        DrawItemBrowseStatus();
        ActionFlow.Next(T(itemBatchMode ? "batch.close" : "batch.open"));
        DrawItemBatchToolbar();
        // 批量编辑保留页面内面板；单物品详情由独立窗口承载。
        var sideDetail = itemBatchMode && ImGui.GetContentRegionAvail().X >= Theme.Space(760);
        var height = Math.Max(Theme.Space(140), ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() - Theme.Space(8));
        if (sideDetail && ImGui.BeginTable("items.workspace", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable))
        {
            try
            {
                ImGui.TableSetupColumn("###list", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("###detail", ImGuiTableColumnFlags.WidthFixed, Math.Min(Theme.Space(340), ImGui.GetContentRegionAvail().X * 0.44f));
                ImGui.TableNextColumn();
                DrawInventoryContent(height);
                ImGui.TableNextColumn();
                DrawItemBatchPanel(height + ImGui.GetFrameHeightWithSpacing());
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        else
        {
            DrawInventoryContent(itemBatchMode ? height * .52f : height);
            if (itemBatchMode)
                DrawItemBatchPanel(Math.Max(Theme.Space(120), ImGui.GetContentRegionAvail().Y));
        }
    }
    private bool HasItemFilters => state.BrowseCategory.Length > 0 || state.BrowseTag.Length > 0
        || state.BrowseQuality != ItemQualityFilter.Any || state.BrowsePolicy != ItemPolicyFilter.Any || state.BrowseSort != ItemBrowseSort.Id
        || state.BrowseSource != (state.BrowseScope == ItemBrowseScope.Catalog ? InventorySourceFilter.All : InventorySourceFilter.Current)
        || state.BrowseOwner != 0 || state.BrowseContainer.HasValue
        || state.BrowseMin.HasValue || state.BrowseMax.HasValue || state.BrowseStatus.HasValue || state.BrowseReverse
        || !state.BrowseRegex || state.SearchOptions != new ItemSearchOptions() || state.BrowseCategoryGroup.HasValue;
    private void DrawItemBrowseStatus()
    {
        var snapshot = state.Game.Snapshot;
        var quality = T("ui.inventoryQuality." + snapshot.Quality.ToString().ToLowerInvariant());
        var explanation = quality;
        if (snapshot.CapturedAt is { } captured)
        {
            var time = captured.ToLocalTime().ToString("HH:mm:ss", state.Text.Culture);
            explanation += "\n" + T("inventory.timestamp", new
            {
                time
            });
        }
        explanation += "\n\n" + T("storage.currentScope") + "    " + quality;
        explanation += "\n" + T("preview.retainerScope", new
        {
            count = state.RetainerInventory.Owners.Count(x => x.InventoryCapturedAt is not null),
            total = state.RetainerInventory.Owners.Count
        }) + "    " + ReadAt(state.RetainerInventory.CapturedAt);
        explanation += "\n" + T("storage.source.saddlebags") + "    "
            + ReadAt(state.SaddlebagInventory.CapturedAt(SaddlebagGroup.Normal));
        if (state.SaddlebagInventory.CapturedAt(SaddlebagGroup.Premium) is not null)
            explanation += "\n" + T("storage.saddlebagPremium") + "    " + ReadAt(state.SaddlebagInventory.CapturedAt(SaddlebagGroup.Premium));
        if (state.InventoryPending)
            explanation += "\n\n" + T(state.InventoryRefreshDeferred ? "storage.refreshDeferred" : "storage.refreshPending");
        if (!state.SaddlebagInventory.CacheWritable)
            explanation += "\n" + T("storage.saddlebagCacheReadOnly");
        if (!state.CharacterInventory.CacheWritable)
            explanation += "\n" + T("inventory.cacheReadOnly");
        var waiting = state.InventoryPending && !state.InventoryRefreshDeferred;

        string ReadAt(DateTimeOffset? at) => at is { } time
            ? T("inventory.timestamp", new
            {
                time = time.ToLocalTime().ToString("HH:mm:ss", state.Text.Culture)
            })
            : T("preview.unread");

        // 统计、加载、错误与操作共享固定的一行；按钮不会把状态行从文字高度撑成按钮高度。
        var retry = state.ItemCatalogFailed ? "browse.retryCatalog" : state.ItemBrowseFailed ? "browse.retry" : null;
        var reset = HasItemFilters || state.Query.Length > 0 || state.ItemBrowseFailed;

        var summary = state.ItemCatalogFailed ? T("browse.catalogFailed")
            : state.ItemBrowseFailed ? T(state.ItemQueryError ?? "common.failed")
            : state.ItemsBusy ? T("common.loading")
            : showSlotView && state.BrowseScope == ItemBrowseScope.Inventory
                ? T("storage.slotSummary", new
                {
                    count = state.ItemResults.Total
                })
                : T("browse.summary", new
                {
                    count = state.ItemResults.Total,
                    page = state.ItemResults.Page + 1,
                    pages = state.ItemResults.PageCount
                });
        var actionsWidth = reset ? StatusActionWidth("browse.reset") : 0;
        Theme.StatusLine(summary + " · " + quality, explanation,
            retry is not null || state.InventoryRefreshDeferred ? Theme.Warning : Theme.Muted, state.ItemsBusy || waiting,
            Math.Max(1, ImGui.GetContentRegionAvail().X - actionsWidth));
        if (reset)
        {
            ImGui.SameLine();
            if (Button("browse.reset", "items.reset"))
                state.ResetItemFilters();
        }

    }

    private string InventoryActivityLabels(InventoryActivityBlock activity)
    {
        var labels = new List<string>(6);
        if (activity.HasFlag(InventoryActivityBlock.Crafting))
            labels.Add(T("storage.activity.crafting"));
        if (activity.HasFlag(InventoryActivityBlock.PreparingToCraft))
            labels.Add(T("storage.activity.preparingCraft"));
        if (activity.HasFlag(InventoryActivityBlock.ExecutingCraftingAction))
            labels.Add(T("storage.activity.craftingAction"));
        if (activity.HasFlag(InventoryActivityBlock.Gathering))
            labels.Add(T("storage.activity.gathering"));
        if (activity.HasFlag(InventoryActivityBlock.ExecutingGatheringAction))
            labels.Add(T("storage.activity.gatheringAction"));
        if (activity.HasFlag(InventoryActivityBlock.Fishing))
            labels.Add(T("storage.activity.fishing"));
        return string.Join("、", labels);
    }

    private float StatusActionWidth(string key) => ImGui.CalcTextSize(T(key)).X
        + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X;

    private void DrawItemFilters()
    {
        DrawStorageFilters();
        if (!ImGui.BeginTable("items.filters", ImGui.GetContentRegionAvail().X >= Theme.Space(800) ? 4 : 2, ImGuiTableFlags.SizingStretchSame))
            return;
        var changed = false;
        try
        {
            ImGui.TableNextColumn();
            var tag = state.BrowseTag;
            changed |= StringFilter("browse.tag", "items.tag", state.ItemTags, ref tag);
            state.BrowseTag = tag;
            ImGui.TableNextColumn();
            var quality = (int)state.BrowseQuality;
            changed |= ChoiceFilter("browse.quality", "items.quality", ["browse.all", "browse.nq", "browse.hq"], ref quality);
            state.BrowseQuality = (ItemQualityFilter)quality;
            ImGui.TableNextColumn();
            var policy = (int)state.BrowsePolicy;
            changed |= ChoiceFilter("browse.policy", "items.policy", ["browse.all", "browse.tagged", "browse.protected", "browse.excess", "browse.shortage"], ref policy);
            state.BrowsePolicy = (ItemPolicyFilter)policy;
            ImGui.TableNextColumn();
            var sort = (int)state.BrowseSort;
            changed |= ChoiceFilter("browse.sort", "items.sort", ["browse.sort.id", "browse.sort.name", "browse.sort.quantity", "browse.sort.excess"], ref sort);
            state.BrowseSort = (ItemBrowseSort)sort;
        }
        finally
        {
            ImGui.EndTable();
        }
        changed |= DrawQuantityFilters();
        changed |= DrawStaticItemFilters();
        if (changed)
            state.BrowseItems();
    }
    private bool StringFilter(string label, string id, IReadOnlyList<string> choices, ref string value)
    {
        ImGui.TextUnformatted(T(label));
        ImGui.SetNextItemWidth(-1);
        if (!TextChoice.BeginCombo(id, value.Length == 0 ? T("browse.all") : value))
            return false;
        var changed = false;
        try
        {
            if (ImGui.Selectable(T("browse.all") + "###all", value.Length == 0))
            {
                value = "";
                changed = true;
            }
            foreach (var choice in choices)
            {
                ImGui.PushID(Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(choice)));
                try
                {
                    if (TextChoice.Draw("choice", choice, value == choice))
                    {
                        value = choice;
                        changed = true;
                    }
                }
                finally
                {
                    ImGui.PopID();
                }
            }
        }
        finally
        {
            ImGui.EndCombo();
        }
        return changed;
    }
    private bool ChoiceFilter(string label, string id, string[] keys, ref int value)
    {
        ImGui.TextUnformatted(T(label));
        ImGui.SetNextItemWidth(-1);
        var choices = keys.Select(TKey => T(TKey)).ToArray();
        return ImGui.Combo("###" + id, ref value, choices, choices.Length);
    }

    private void DrawItemRows(float height)
    {
        var results = state.ItemResults;
        var catalog = state.BrowseScope == ItemBrowseScope.Catalog;
        var columns = ItemTableColumns(results.Rows, catalog);
        var available = ImGui.GetContentRegionAvail().X;
        var applicable = columns.Select(x => ItemColumnApplicable(x.Key)).ToArray();
        var fullWidth = columns.Where((x, i) => applicable[i] && (ItemColumnCore(x.Key) || itemTable.ColumnVisible(x.Key, x.DefaultVisible)))
            .Sum(x => x.Width + ImGui.GetStyle().CellPadding.X * 2);
        var mode = available >= fullWidth ? 2 : available >= Theme.Space(650) ? 1 : 0;
        DrawItemTableTools(columns, mode);
        height = Math.Max(Theme.Space(80), height - ImGui.GetFrameHeightWithSpacing());
        if (state.ItemsBusy || state.ItemBrowseFailed)
        {
            itemProjection.Release();
            ImGui.Dummy(new(0, height));
            return;
        }
        if (results.Rows.Count == 0)
        {
            itemProjection.Release();
            Child("items.empty", new(0, height), false, () =>
            {
                Theme.Wrapped(T(state.BrowseScope == ItemBrowseScope.Inventory && state.Game.Snapshot.Quality is DataQuality.Unknown or DataQuality.Unavailable
                    ? "ui.inventory.empty" : "browse.empty"), true);
                if (Button("browse.reset", "items.empty.reset"))
                    state.ResetItemFilters();
            });
            return;
        }
        var enabled = columns.Select((x, i) => ItemColumnVisible(x, mode, applicable[i])).ToArray();
        var innerWidth = Math.Max(available, columns.Where((_, i) => enabled[i]).Sum(x => x.Width + ImGui.GetStyle().CellPadding.X * 2));
        const string layout = "items.rows";
        var restoreScroll = ItemComponents.RestoreScroll;
        if (!ImGui.BeginTable(layout, columns.Count, AdaptiveTable.Flags, new(0, height), innerWidth))
            return;
        try
        {
            if (restoreScroll)
                ImGui.SetScrollY(state.ItemPage.ScrollY);
            ItemComponents.TableLayout = layout;
            ItemComponents.RestoreScroll = false;
            var headerFilters = mode == 2 && ItemComponents.AutomaticColumns;
            if (ItemComponents.ResetColumnWidths)
                AdaptiveTable.ResetColumns();
            var batchColumn = -1;
            for (var i = 0; i < columns.Count; i++)
            {
                var column = columns[i];
                if (column.Key == "select" && enabled[i])
                    batchColumn = i;
                AdaptiveTable.SetupColumn(column.Header, column.UserId, column.Width, column.Minimum,
                    enabled[i], column.Flags, ItemComponents.ResetColumnWidths);
            }
            ItemComponents.ResetColumnWidths = false;
            AdaptiveTable.FreezeIdentity(itemBatchMode ? 2 : 1, headerFilters ? 2 : 1, available);
            itemTable.DrawHeaders(ItemComponents.ColumnKeys, preserveHiddenSorts: true);
            if (headerFilters)
                LocalTableUi.DrawFilterRow(itemTable, ItemComponents.FilterColumns);
            var displayRows = ApplyItemTable(results.Rows, catalog);
            if (displayRows.Count == 0)
                LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
            var rowLayout = new TableRowLayout(Theme.Space(24));
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(displayRows.Count, rowLayout.Height);
                while (clipper.Step())
                    for (var index = clipper.DisplayStart; index < clipper.DisplayEnd; index++)
                    {
                        var row = displayRows[index];
                        var pair = row.CatalogQualities;
                        var actionRow = pair?.Matching(state.ItemPage.SelectedKey?.ItemId == row.Item.Id
                            ? state.ItemPage.SelectedKey.Value.IsHQ : row.Key.IsHQ) ?? row;
                        ImGui.PushID($"item.{row.Key.ItemId}.{row.Key.IsHQ}");
                        try
                        {
                            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowLayout.Height);
                            for (var columnIndex = 0; columnIndex < columns.Count; columnIndex++)
                            {
                                if (columnIndex == batchColumn || !ImGui.TableSetColumnIndex(columnIndex))
                                    continue;
                                var key = columns[columnIndex].Key;
                                var target = DrawItemCellSelection(row, actionRow, key == "item" ? "name" : key, rowLayout.ContentHeight);
                                if (key != "item")
                                    rowLayout.AlignText();
                                switch (key)
                                {
                                    case "item":
                                        DrawTableItemIcon(row.Item.IconId, rowLayout);
                                        if (pair is null && row.Key.IsHQ)
                                        {
                                            ImGui.TextColored(Theme.Accent, "HQ");
                                            ImGui.SameLine();
                                        }
                                        var flagged = pair == null && row.Item.Facts?.Equippable == true
                                            && state.Game.EquipmentMarks?.HasMarkedInstance(row.Locations, DateTimeOffset.UtcNow) == true;
                                        var registered = row.Item.Facts?.Equippable == true
                                            && state.Game.EquipmentMarks?.HasRegistration(row.Item.Id, DateTimeOffset.UtcNow) == true;
                                        ImGui.TextUnformatted((flagged ? T("gear.check") + " · " : "")
                                            + (registered ? T("gear.sameName") + " · " : "") + row.Item.Name);
                                        if (target.IsActive)
                                            ItemTooltip.Show(state, textures, state.Game.FindItem(row.Item.Id), row.Item.Name,
                                                pair is null ? row.Key.IsHQ : null, target);
                                        break;
                                    case "id":
                                        ImGui.TextDisabled(row.Item.Id.ToString(state.Text.Culture));
                                        break;
                                    case "quality":
                                        ImGui.TextUnformatted(row.Key.IsHQ ? "HQ" : "NQ");
                                        break;
                                    case "current":
                                    case "retainer":
                                    case "equipped":
                                    case "armory":
                                    case "saddlebag":
                                    case "market":
                                        DrawAlignedNumber(columns[columnIndex].FilterValue(row) ?? "?");
                                        if (target.IsActive)
                                            Theme.Tooltip(CatalogHoldingsTooltip(row), target: target);
                                        break;
                                    case "retain":
                                        DrawItemTableText(RetainTableText(row), target);
                                        break;
                                    case "tag":
                                        DrawItemTableText(ItemTagsText(row), target);
                                        break;
                                    case "location":
                                        DrawItemLocationCell(row, catalog, target);
                                        break;
                                }
                            }
                            // 与配方表相同，最后绘制勾选框，不让其基线改变整格命中区。
                            if (batchColumn >= 0 && ImGui.TableSetColumnIndex(batchColumn))
                                DrawItemBatchCheck(row);
                            if (LocalTableUi.BeginRowMenu())
                            {
                                try
                                {
                                    DrawItemMenuEntries(new(row.Item.Id, row.Item.Name, row.Item.Category, row.Item.CanHq, row.Item.IconId),
                                        actionRow.Key, includeInspect: true, chooseQuality: catalog);
                                }
                                finally
                                {
                                    ImGui.EndPopup();
                                }
                            }
                        }
                        finally
                        {
                            ImGui.PopID();
                        }
                    }
            }
            finally
            {
                try
                {
                    clipper.End();
                }
                finally
                {
                    clipper.Destroy();
                }
            }
            if (!restoreScroll)
                state.ItemPage.ScrollY = ImGui.GetScrollY();
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private static void DrawItemTableText(string text, Theme.TooltipTarget target)
    {
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.TextUnformatted(text);
        if (target.IsActive && ImGui.CalcTextSize(text).X > width)
            Theme.Tooltip(text, target: target);
    }

    private void DrawItemLocationCell(ItemBrowseRow row, bool catalog, Theme.TooltipTarget target)
    {
        var pair = row.CatalogQualities;
        var locations = pair is null ? row.Locations : (pair.MatchesNq ? pair.Nq!.Locations : [])
            .Concat(pair.MatchesHq ? pair.Hq!.Locations : []).ToArray();
        ImGui.TextUnformatted(locations.Count == 1 ? LocationLabel(locations[0])
            : locations.Count > 1 ? T("storage.locationCount", new
            {
                count = locations.Count
            }) : "");
        if (locations.Count == 0 || !target.IsActive)
            return;
        if (locations.Count == 1)
        {
            StoragePositionTooltip.Show(state, locations[0]);
            return;
        }
        var preview = string.Join("\n", locations.Take(8).Select(location => LocationLabel(location) + " · "
            + (catalog ? location.Item.IsHQ ? "HQ " : "NQ " : "") + state.FormatCount(location.Quantity)));
        if (locations.Count > 8)
            preview += "\n" + T("storage.moreLocations", new
            {
                count = locations.Count - 8
            });
        Theme.Tooltip(preview, target: target);
    }

    private static string ItemTagsText(ItemBrowseRow row) => row.CatalogQualities is not { } pair
        ? string.Join(" · ", row.Tags)
        : string.Join(" · ", (pair.Nq?.Tags ?? []).Select(x => "NQ: " + x).Concat((pair.Hq?.Tags ?? []).Select(x => "HQ: " + x)));


    private Theme.TooltipTarget DrawItemCellSelection(ItemBrowseRow row, ItemBrowseRow actionRow, string cell, float height)
    {
        var position = ImGui.GetCursorPos();
        var start = ImGui.GetCursorScreenPos().X;
        var selected = state.ItemPage.SelectedKey is { } key
            && (state.BrowseScope == ItemBrowseScope.Catalog ? key.ItemId == row.Item.Id : key == row.Key);
        var clicked = ImGui.Selectable("###select." + cell, selected, ImGuiSelectableFlags.AllowDoubleClick, new(0, height));
        var target = Theme.CaptureTooltipTarget();
        var labelStart = start + Theme.Space(20) + ImGui.GetStyle().ItemSpacing.X;
        if (row.CatalogQualities is null && row.Key.IsHQ)
            labelStart += ImGui.CalcTextSize("HQ").X + ImGui.GetStyle().ItemSpacing.X;
        var copied = cell == "name" && ItemNameInteraction.Draw(state, row.Item.Name, row.Item.Id,
            labelStartScreenX: labelStart, labelEndScreenX: labelStart + ImGui.CalcTextSize(row.Item.Name).X);
        LocalTableUi.OpenRowMenuOnItemClick();
        if (clicked && !copied)
        {
            var wasOpen = state.ItemInformation.IsOpen;
            state.SelectItem(actionRow);
            if (!wasOpen && CanAttachInformation)
                Information?.Attach();
        }
        ImGui.SetCursorPos(position);
        return target;
    }

    private IReadOnlyList<ItemBrowseRow> ApplyItemTable(IReadOnlyList<ItemBrowseRow> rows, bool catalog)
        => itemProjection.Get(rows, itemTable, ItemComponents.GetProjectionColumns,
            factsVersion: (catalog ? 2 : 0) | (state.Privacy.MaskNames ? 8 : 0),
            context: state.Text.Locale, factsSource: state.RetainerInventory.Owners);

    private IReadOnlyList<ItemTableColumn> ItemTableColumns(IReadOnlyList<ItemBrowseRow> rows, bool catalog)
    {
        var layout = new ItemTableLayoutKey(catalog, state.Privacy.MaskNames, state.Text.Locale, ImGui.GetFontSize(), Theme.Space(1),
            ImGui.GetStyle().CellPadding.X, ImGui.GetStyle().ItemSpacing.X);
        var component = ItemComponents;
        if (ReferenceEquals(component.ColumnRows, rows) && component.ColumnLayout == layout)
            return component.Columns;
        var columns = new List<ItemTableColumn>();
        void Add(string key, uint id, string header, float minimum, float preferred, int priority, bool defaultVisible,
            Func<ItemBrowseRow, string?> value, Comparison<ItemBrowseRow> comparer, bool sortable = true)
        {
            var min = Math.Max(Theme.Space(minimum), ImGui.CalcTextSize(header).X + ImGui.GetStyle().FramePadding.X * 2 + Theme.Space(16));
            columns.Add(new(key, id, header,
                (sortable ? ImGuiTableColumnFlags.None : ImGuiTableColumnFlags.NoSort)
                    | (key is "item" or "select" ? ImGuiTableColumnFlags.NoReorder : ImGuiTableColumnFlags.None),
                min, Math.Max(min, Theme.Space(preferred)), priority, defaultVisible, sortable, value, comparer));
        }
        Add("item", 3, T("ui.table.item"), 170, Math.Clamp(ItemNameColumnWidth(rows.Select(x => x.Item.Name)) / Theme.Scale + 28, 180, 220),
            0, true, x => x.Item.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Item.Name, b.Item.Name));
        Add("select", 1, T("batch.select"), catalog ? 112 : 62, catalog ? 112 : 62, 0, true, _ => "", (_, _) => 0, false);
        Add("id", 2, T("browse.id"), 68, 68, 2, false, x => x.Item.Id.ToString(state.Text.Culture), (a, b) => a.Item.Id.CompareTo(b.Item.Id));
        Add("quality", 4, T("browse.quality"), 60, 60, 1, true, x => x.Key.IsHQ ? "HQ" : "NQ", (a, b) => a.Key.IsHQ.CompareTo(b.Key.IsHQ), sortable: !catalog);
        Add("current", 5, T("storage.currentColumn"), catalog ? 120 : 85, catalog ? 138 : 100, 0, true,
            x => CatalogQuantity(x, y => y.Current.Quantity), (a, b) => CompareQuantity(a, b, y => y.Current.Quantity));
        Add("equipped", 13, T("storage.source.equipped"), catalog ? 120 : 85, catalog ? 138 : 100, 1, true,
            x => CatalogQuantity(x, y => y.EquippedKnownQuantity), (a, b) => CompareQuantity(a, b, y => y.EquippedKnownQuantity));
        Add("armory", 12, T("storage.source.armory"), catalog ? 120 : 85, catalog ? 138 : 100, 1, true,
            x => CatalogQuantity(x, y => y.ArmoryKnownQuantity), (a, b) => CompareQuantity(a, b, y => y.ArmoryKnownQuantity));
        Add("retainer", 6, T("storage.retainerColumn"), catalog ? 120 : 85, catalog ? 138 : 100, 0, true,
            x => CatalogQuantity(x, y => y.RetainersKnownQuantity), (a, b) => CompareQuantity(a, b, y => y.RetainersKnownQuantity));
        Add("saddlebag", 7, T("storage.saddlebagColumn"), catalog ? 120 : 85, catalog ? 138 : 100, 1, true,
            x => CatalogQuantity(x, y => y.SaddlebagKnownQuantity), (a, b) => CompareQuantity(a, b, y => y.SaddlebagKnownQuantity));
        Add("market", 11, T("storage.retainerMarket"), catalog ? 120 : 85, catalog ? 138 : 100, 2, false,
            x => ItemTablePresentation.Quantity(x, y => y.RetainerMarketKnownQuantity, n => state.FormatCount(n), y => y.MarketEstimated),
            (a, b) => CompareQuantity(a, b, y => y.RetainerMarketKnownQuantity));
        Add("retain", 8, T("browse.retainColumn"), 120, 150, 2, true, RetainTableText,
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(RetainTableText(a), RetainTableText(b)));
        Add("tag", 9, T("browse.tag"), 120, 160, 2, true, ItemTagsText,
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(ItemTagsText(a), ItemTagsText(b)));
        Add("location", 10, T("ui.table.location"), 130, 170, 2, false, LocationTableText,
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(LocationTableText(a), LocationTableText(b)));
        component.ColumnRows = rows;
        component.ColumnLayout = layout;
        component.Columns = columns;
        component.ColumnKeys = columns.ToDictionary(x => x.UserId, x => x.Key);
        component.FilterColumns = columns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable,
            Sensitive: state.Privacy.MaskNames && x.Key == "location")).ToArray();
        component.ProjectionColumns = columns.Select(x => new LocalTableColumn<ItemBrowseRow>(x.Key, x.FilterValue, x.Comparer)).ToArray();
        return component.Columns;
    }


    private int CompareQuantity(ItemBrowseRow left, ItemBrowseRow right, Func<ItemHoldings, long?> selector)
    {
        var a = left.CatalogQualities is { } leftPair
            ? new[] { leftPair.Nq, leftPair.Hq }.OfType<ItemBrowseRow>().Select(x => selector(x.Holdings)).Where(x => x.HasValue).DefaultIfEmpty().Max()
            : selector(left.Holdings);
        var b = right.CatalogQualities is { } rightPair
            ? new[] { rightPair.Nq, rightPair.Hq }.OfType<ItemBrowseRow>().Select(x => selector(x.Holdings)).Where(x => x.HasValue).DefaultIfEmpty().Max()
            : selector(right.Holdings);
        return Nullable.Compare(a, b);
    }

    private string RetainTableText(ItemBrowseRow row) => ItemTablePresentation.Retain(row, x => RetainLabel(x));

    private string LocationTableText(ItemBrowseRow row)
        => string.Join(" ", (row.CatalogQualities is { } pair
            ? new[] { pair.Nq, pair.Hq }.OfType<ItemBrowseRow>().SelectMany(x => x.Locations)
            : row.Locations).Select(LocationLabel));

    private sealed record ItemTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Minimum, float Width,
        int Priority, bool DefaultVisible, bool Filterable, Func<ItemBrowseRow, string?> FilterValue,
        Comparison<ItemBrowseRow> Comparer);
    private string CatalogQuantity(ItemBrowseRow row, Func<ItemHoldings, long?> quantity)
        => ItemTablePresentation.Quantity(row, quantity, x => state.FormatCount(x));
    private string CatalogHoldingsTooltip(ItemBrowseRow row)
        => row.CatalogQualities is not { } pair ? HoldingsTooltip(row.Key, row.Holdings)
            : string.Join("\n\n", new[] { pair.Nq, pair.Hq }.OfType<ItemBrowseRow>().Select(x => HoldingsTooltip(x.Key, x.Holdings)));
    private string RetainLabel(ItemBrowseRow? row)
        => row is null ? "-" : row.IsProtected ? T("browse.protected")
            : row.ExcessQuantity > 0 ? T("browse.excessCount", new
            {
                count = state.FormatCount(row.ExcessQuantity)
            })
            : row.RetainShortage > 0 ? T("browse.shortageCount", new
            {
                count = state.FormatCount(row.RetainShortage)
            })
            : row.RetainQuantity > 0 ? state.FormatCount(row.RetainQuantity) : T("browse.unset");
    private static void DrawAlignedNumber(string text)
    {
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X));
        ImGui.TextUnformatted(text);
    }
    private static float ItemNameColumnWidth(IEnumerable<string> names)
    {
        // 按当前结果实际字宽取上界，限制占比；完整名称始终可悬停查看。
        var measured = names.Select(x => ImGui.CalcTextSize(x).X).DefaultIfEmpty(Theme.Space(120)).Max();
        return Math.Clamp(measured + Theme.Space(32), Theme.Space(160), Theme.Space(272));
    }
    private void DrawItemPagination()
    {
        var components = ItemComponents;
        if (components.ObservedPage != state.ItemResults.Page)
        {
            components.ObservedPage = state.ItemResults.Page;
            components.PageInput = state.ItemResults.Page + 1;
        }
        ImGui.BeginDisabled(state.ItemsBusy || state.ItemResults.Page <= 0);
        try
        {
            if (ImGui.Button("<###items.previous"))
                SetItemPage(state.ItemResults.Page - 1);
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T("browse.previous"));
        ImGui.SameLine();
        ImGui.BeginDisabled(state.ItemsBusy);
        try
        {
            var submitted = NumberInput.DrawInt("###items.page", ref components.PageInput, 1,
                state.ItemResults.PageCount, ImGuiInputTextFlags.EnterReturnsTrue);
            if (submitted || ImGui.IsItemDeactivatedAfterEdit())
                SetItemPage(Math.Clamp(components.PageInput, 1, state.ItemResults.PageCount) - 1);
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ImGui.SameLine();
        ImGui.TextUnformatted(T("table.pageOf", new
        {
            pages = state.ItemResults.PageCount
        }));
        ImGui.SameLine();
        ImGui.BeginDisabled(state.ItemsBusy || state.ItemResults.Page >= state.ItemResults.PageCount - 1);
        try
        {
            if (ImGui.Button(">###items.next"))
                SetItemPage(state.ItemResults.Page + 1);
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T("browse.next"));
        ActionFlow.Next(T("table.pageSize"), Theme.Space(85));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(T("table.pageSize"));
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Theme.Space(65));
        var sizeIndex = state.ItemPage.PageSize switch
        {
            60 => 1,
            100 => 2,
            _ => 0
        };
        ImGui.BeginDisabled(state.ItemsBusy);
        try
        {
            if (ImGui.Combo("###items.pageSize", ref sizeIndex, ["30", "60", "100"], 3))
            {
                state.ItemPage.PageSize = sizeIndex switch
                {
                    1 => 60,
                    2 => 100,
                    _ => 30
                };
                SetItemPage(0, force: true);
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }
    private void SetItemPage(int page, bool force = false)
    {
        page = Math.Clamp(page, 0, Math.Max(0, state.ItemResults.PageCount - 1));
        ItemComponents.PageInput = page + 1;
        if (page == state.ItemResults.Page && !force)
            return;
        state.BrowsePage = page;
        state.ItemPage.ScrollY = 0;
        ItemComponents.RestoreScroll = true;
        state.BrowseItems(false);
    }
    private void LocateItem(StorageLocation location)
    {
        if (!StorageMatchNavigator.CanLocate(location))
            return;
        Navigate(WorkspacePage.Inventory);
        state.ResetItemFilters(requestBrowse: false);
        state.BrowseSource = location.Source == "current" ? InventorySourceFilter.Current
            : location.Source == "equipped" ? InventorySourceFilter.Equipped
            : location.Source == "armory" ? InventorySourceFilter.Armory
            : location.Source == "saddlebag" ? InventorySourceFilter.Saddlebags : InventorySourceFilter.Retainers;
        state.BrowseOwner = location.Owner;
        state.BrowseContainer = location.Container;
        state.BrowseItems();
        showSlotView = true;
        locatedSlot = location;
    }
}
