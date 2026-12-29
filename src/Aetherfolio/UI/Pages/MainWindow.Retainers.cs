using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private enum RetainerPageTab
    {
        Inventory,
        Withdrawal,
        Ventures
    }

    private RetainerPageTab retainerPageTab;
    private RetainerPageTab? requestedRetainerTab;

    private void DrawRetainers()
    {
        SynchronizeRetainerWithdrawalUi();
        DrawRetainerAutomationStatus();
        if (!ImGui.BeginTabBar("retainers.sections", ImGuiTabBarFlags.FittingPolicyScroll))
            return;
        try
        {
            // 当前帧内的行操作留到下一帧切页，避免同帧两个页签同时提交内容。
            var requested = requestedRetainerTab;
            DrawRetainerTab(RetainerPageTab.Inventory, "retainer.page.inventory", DrawRetainerInventory, requested);
            DrawRetainerTab(RetainerPageTab.Withdrawal, "retainer.page.withdrawal", DrawRetainerWithdrawalList, requested);
            DrawRetainerTab(RetainerPageTab.Ventures, "retainer.page.ventures", DrawRetainerVentureCatalog, requested);
        }
        finally
        {
            ImGui.EndTabBar();
        }
    }

    private void DrawRetainerTab(RetainerPageTab tab, string textKey, Action draw, RetainerPageTab? requested)
    {
        var flags = requested == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        if (!ImGui.BeginTabItem(Label(textKey, "retainers.tab." + tab), flags))
            return;
        try
        {
            if (requestedRetainerTab == tab)
                requestedRetainerTab = null;
            if (retainerPageTab != tab)
            {
                // 页签内切换保留有界导入/数量草稿与本次任务凭据；离开整个雇员页才释放。
                if (retainerPageTab == RetainerPageTab.Withdrawal)
                    withdrawalListProjection.Release();
                if (retainerPageTab == RetainerPageTab.Inventory)
                    ReleaseRetainerSummary();
                if (retainerPageTab == RetainerPageTab.Ventures)
                    ReleaseRetainerVentureRows();
                retainerPageTab = tab;
            }
            Child("retainers.content." + tab, Vector2.Zero, false, draw);
        }
        finally
        {
            ImGui.EndTabItem();
        }
    }

    private void DrawRetainerInventory()
    {
        DrawRetainerRefreshActions();
        Theme.StatusLine(T("retainer.page.inventorySummary", new
        {
            count = state.RetainerInventory.Owners.Count
        }),
            T("storage.cacheHint") + "\n" + T("retainer.page.ownerHint"), Theme.Muted);
        if (state.RetainerInventory.EmptyRechecks > 0)
            Theme.Wrapped(T("storage.emptyRecheck", new
            {
                count = state.RetainerInventory.EmptyRechecks
            }), color: Theme.Warning);
        if (state.RetainerInventory.CachedOwners > 0 && !state.RetainerInventory.CacheWritable)
            Theme.Wrapped(T("storage.cacheReadOnly"), color: Theme.Warning);
        if (state.RetainerInventory.CacheLoadFailure is { } cacheFailure)
        {
            Theme.Wrapped(T("storage.retainerCacheIssue." + cacheFailure.Code.ToString().ToLowerInvariant()),
                color: Theme.Warning);
            if (cacheFailure.RequiresReset)
                Theme.Wrapped(T("storage.retainerCacheIssue.rebuildHint"), true);
        }
        if (state.RetainerInventory.Owners.Count > 0 && !state.RetainerInventory.RosterCacheWritable)
            Theme.Wrapped(T("storage.rosterReadOnly"), color: Theme.Warning);
        var compact = ImGui.GetContentRegionAvail().X < Theme.Space(700);
        var retainerColumns = RetainerSummaryTableColumns(compact);
        if (state.RetainerInventory.Owners.Count > 0 && ImGui.BeginTable(
            compact ? "retainers.inventory.compact" : "retainers.inventory.full", retainerColumns.Count,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp
            | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.Sortable
            | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate, new(0, Math.Max(ImGui.GetFrameHeight() * 3, ImGui.GetContentRegionAvail().Y))))
        {
            try
            {
                foreach (var column in retainerColumns)
                    ImGui.TableSetupColumn(column.Header, column.Flags, column.Width, column.UserId);
                ImGui.TableSetupScrollFreeze(0, 2);
                retainerSummaryTable.DrawHeaders(retainerColumns.ToDictionary(x => x.UserId, x => x.Key));
                LocalTableUi.DrawFilterRow(retainerSummaryTable,
                    retainerColumns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable,
                    Sensitive: state.Privacy.MaskNames && x.Key == "retainer")).ToArray());
                var visibleRetainerRows = RetainerSummaryRows(retainerColumns);
                if (visibleRetainerRows.Count == 0)
                    LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
                foreach (var row in visibleRetainerRows)
                {
                    var owner = row.Owner;
                    ImGui.PushID(owner.Alias);
                    try
                    {
                        var rowHeight = ImGui.GetFrameHeight();
                        ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight + ImGui.GetStyle().CellPadding.Y * 2);
                        var selected = retainerVentureOwner == owner.Alias;
                        ImGui.TableNextColumn();
                        var rowTop = ImGui.GetCursorPosY();
                        // 整行进入该雇员的探险范围；库存按钮独立命中。
                        if (ImGui.Selectable("###retainer.owner.row", selected,
                            ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap,
                            new(0, rowHeight)))
                        {
                            SelectRetainerVentureOwner(owner.Alias);
                            requestedRetainerTab = RetainerPageTab.Ventures;
                        }
                        if (ImGui.IsItemHovered())
                            Theme.Tooltip(T("retainer.page.ownerHint"));
                        ImGui.SetCursorPosY(rowTop + ImGui.GetStyle().FramePadding.Y);
                        ImGui.TextUnformatted(OwnerLabel(owner.Alias));
                        ImGui.SameLine();
                        if (owner.Profession is { } profession)
                            jobFilters.DrawSummary(profession.ClassJobId, profession.Level, state.Text,
                                T("retainer.professionHint", new
                                {
                                    time = state.RetainerInventory.RosterCapturedAt is { } rosterAt
                                    ? rosterAt.ToLocalTime().ToString("g", state.Text.Culture) : T("common.unknown")
                                }));
                        else
                            ImGui.TextDisabled(T("retainer.professionUnknown"));
                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextUnformatted(RetainerBagSummary(row));
                        if (ImGui.IsItemHovered())
                            Theme.Tooltip(T("storage.positionCaptureHint") + "\n" +
                                (owner.InventoryCapturedAt is { } inventoryAt
                                    ? T("storage.capturedAt", new
                                    {
                                        time = inventoryAt.ToLocalTime().ToString("g", state.Text.Culture)
                                    })
                                    : T("ui.retainerState.unobserved")));
                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextUnformatted(RetainerMarketSummary(row));
                        if (ImGui.IsItemHovered())
                            Theme.Tooltip(T("retainer.page.marketHint") + "\n" +
                                (owner.MarketCapturedAt is { } marketAt
                                    ? T("storage.capturedAt", new
                                    {
                                        time = marketAt.ToLocalTime().ToString("g", state.Text.Culture)
                                    })
                                    : T("retainer.page.inventoryUnread")));
                        if (!compact)
                        {
                            ImGui.TableNextColumn();
                            ImGui.AlignTextToFramePadding();
                            ImGui.TextDisabled(owner.InventoryCapturedAt is { } sampled
                                ? sampled.ToLocalTime().ToString("g", state.Text.Culture)
                                : T("common.unknown"));
                        }
                        ImGui.TableNextColumn();
                        if (Button("storage.open", "retainers.open"))
                        {
                            Navigate(WorkspacePage.Inventory);
                            state.ResetItemFilters(requestBrowse: false);
                            state.BrowseSource = InventorySourceFilter.Retainers;
                            state.BrowseOwner = owner.Alias;
                            state.BrowseItems();
                            showSlotView = true;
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
                ImGui.EndTable();
            }
        }
        if (state.RetainerInventory.Owners.Count == 0)
        {
            ReleaseRetainerSummary();
            retainerVentureOwner = null;
        }
        if (state.RetainerInventory.Owners.Count == 0)
            Theme.Wrapped(T("retainer.page.inventoryEmpty"), true);
    }

    private IReadOnlyList<RetainerSummaryRow> RetainerSummaryRows(IReadOnlyList<RetainerSummaryTableColumn> columns)
    {
        var owners = state.RetainerInventory.Owners;
        var containers = state.RetainerInventory.Containers;
        var capacity = state.StorageCapacity;
        if (retainerSummaryRows is null || observedSummaryOwners is null || observedSummaryContainers is null || observedSummaryCapacity is null
            || !observedSummaryOwners.TryGetTarget(out var previousOwners) || !ReferenceEquals(previousOwners, owners)
            || !observedSummaryContainers.TryGetTarget(out var previousContainers) || !ReferenceEquals(previousContainers, containers)
            || !observedSummaryCapacity.TryGetTarget(out var previousCapacity) || !ReferenceEquals(previousCapacity, capacity))
        {
            retainerSummaryRows = owners.Select(owner =>
            {
                var usage = capacity.FirstOrDefault(x => x.Storage.Source == "retainer"
                    && x.Storage.Owner == owner.Alias);
                return new RetainerSummaryRow(owner, RetainerInventorySummary.Create(owner.Alias, containers, usage));
            }).ToArray();
            observedSummaryOwners = new(owners);
            observedSummaryContainers = new(containers);
            observedSummaryCapacity = new(capacity);
        }
        return retainerSummaryProjection.Get(retainerSummaryRows, retainerSummaryTable,
            () => columns.Select(x => new LocalTableColumn<RetainerSummaryRow>(x.Key, x.FilterValue, x.Comparer)).ToArray(),
            factsVersion: columns.Count * 2 + (state.Privacy.MaskNames ? 1 : 0), context: state.Text.Locale);
    }

    private void ReleaseRetainerSummary()
    {
        retainerSummaryProjection.Release();
        observedSummaryOwners = null;
        observedSummaryContainers = null;
        observedSummaryCapacity = null;
        retainerSummaryRows = null;
    }

    private string RetainerBagSummary(RetainerSummaryRow row)
    {
        var usage = row.Inventory.Usage;
        if (usage is not null && usage.Unknown < usage.Capacity)
            return T(usage.Unknown == 0 ? "retainer.page.bagUsed" : "retainer.page.bagPartial", new
            {
                occupied = usage.Occupied,
                capacity = usage.Capacity,
                read = usage.Capacity - usage.Unknown
            });
        return T(row.Inventory.QuantitiesRead ? "retainer.page.bagQuantityOnly" : "retainer.page.inventoryUnread");
    }

    private string RetainerMarketSummary(RetainerSummaryRow row) => row.Inventory.MarketListings is { } listings
        ? T("retainer.page.marketListings", new
        {
            count = listings,
            free = RetainerMarketSnapshot.Capacity - listings
        }) : T("retainer.page.inventoryUnread");

    private void ReleaseRetainerPageCaches()
    {
        ReleaseRetainerSummary();
        ReleaseRetainerVentureRows();
        ReleaseRetainerWithdrawalUi();
        retainerPageTab = RetainerPageTab.Inventory;
        requestedRetainerTab = RetainerPageTab.Inventory;
    }

    private IReadOnlyList<RetainerSummaryTableColumn> RetainerSummaryTableColumns(bool compact)
    {
        var columns = new List<RetainerSummaryTableColumn>
        {
            new("retainer", 1, T("retainer.page.owner"), ImGuiTableColumnFlags.WidthStretch, 1.4f, true,
                x => OwnerLabel(x.Owner.Alias) + " " + (x.Owner.Profession?.Level.ToString(state.Text.Culture) ?? ""),
                (a, b) => StringComparer.OrdinalIgnoreCase.Compare(OwnerLabel(a.Owner.Alias), OwnerLabel(b.Owner.Alias))),
            new("records", 3, T("retainer.page.bagUsage"), ImGuiTableColumnFlags.WidthStretch, 1.8f, true,
                RetainerBagSummary,
                (a, b) => Nullable.Compare(BagOccupied(a), BagOccupied(b))),
            new("market", 6, T("retainer.page.market"), ImGuiTableColumnFlags.WidthFixed,
                ImGui.CalcTextSize(T("retainer.page.marketListings", new { count = 10, free = 10 })).X + Theme.Space(12), true,
                RetainerMarketSummary,
                (a, b) => Nullable.Compare(a.Inventory.MarketListings, b.Inventory.MarketListings))
        };
        if (!compact)
        {
            columns.Add(new("capturedAt", 4, T("storage.capturedAtLabel"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(150), true,
                x => x.Owner.InventoryCapturedAt?.ToLocalTime().ToString("g", state.Text.Culture) ?? "",
                (a, b) => Nullable.Compare(a.Owner.InventoryCapturedAt, b.Owner.InventoryCapturedAt)));
        }
        columns.Add(new("open", 5, T("retainer.withdraw.list.actions"), ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort,
            Math.Max(Theme.Space(85), ImGui.CalcTextSize(T("storage.open")).X + ImGui.GetStyle().FramePadding.X * 2),
            false, _ => "", (_, _) => 0));
        return columns;
    }

    private static int? BagOccupied(RetainerSummaryRow row) => row.Inventory.Usage is { } usage
        && usage.Unknown < usage.Capacity ? usage.Occupied : null;

    private sealed record RetainerSummaryRow(RetainerOwner Owner, RetainerInventorySummary Inventory);

    private sealed record RetainerSummaryTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Width,
        bool Filterable, Func<RetainerSummaryRow, string?> FilterValue,
        Comparison<RetainerSummaryRow> Comparer);
}
