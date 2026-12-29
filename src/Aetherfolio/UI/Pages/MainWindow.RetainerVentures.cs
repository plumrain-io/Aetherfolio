using System.Globalization;

using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private const int RetainerVenturePageSize = 35;
    private readonly ItemSearchInput retainerVentureSearchInput = new();
    private readonly RetainerVentureBrowser retainerVentures = new();
    private string retainerVentureQuery = "";
    private RetainerVentureQuery? retainerVenturePageQuery;
    private int retainerVenturePage;
    private int? retainerVentureOwner;
    private uint retainerVentureSelected;
    private bool retainerVentureDetailsOpen;
    private IReadOnlyList<RetainerVentureRow> retainerVentureFilteredRows = [];
    private string? retainerVentureFilterError;
    private readonly LocalTableState retainerVentureTable;
    private readonly LocalTableProjection<RetainerVentureRow> retainerVentureProjection = new();
    private LocalTablePage<RetainerVentureRow>? retainerVentureSelectionPage;
    private string? ventureColumnLocale;
    private IReadOnlyList<RetainerVentureTableColumn> ventureColumns = [];

    private void ReleaseRetainerVentureRows()
    {
        retainerVentures.Clear();
        retainerVentureFilteredRows = [];
        retainerVentureFilterError = null;
        ReleaseRetainerVentureTable();
    }

    private void ReleaseRetainerVentureTable()
    {
        retainerVentureProjection.Release();
        retainerVentureSelectionPage = null;
    }

    private void DrawRetainerVentureCatalog()
    {
        state.UseKnowledge();
        var owner = state.RetainerInventory.Owners.FirstOrDefault(x => x.Alias == retainerVentureOwner);
        if (retainerVentureOwner is not null && owner is null)
            SelectRetainerVentureOwner(null);
        DrawRetainerVentureOwnerSelector(owner);
        owner = state.RetainerInventory.Owners.FirstOrDefault(x => x.Alias == retainerVentureOwner);
        if (owner is not null)
        {
            if (ImGui.CollapsingHeader(Label("retainer.page.equipment", "retainer.equipment.panel")))
                DrawRetainerEquipment(owner);
        }

        if (state.KnowledgeFailed)
        {
            Theme.Wrapped(T("info.failed"), color: Theme.Warning);
            if (Button("browse.retry", "retainer.venture.knowledgeRetry"))
                state.RetryKnowledge();
            ReleaseRetainerVentureRows();
            return;
        }
        if (state.Knowledge is not { VentureDataAvailable: true } knowledge)
        {
            Theme.Wrapped(T("info.venturesUnavailable"), color: Theme.Warning);
            if (Button("browse.retry", "retainer.venture.ventureRetry"))
                state.RetryKnowledge();
            ReleaseRetainerVentureRows();
            return;
        }
        DrawRetainerVentureFilters();
        BuildRetainerVentureFilter(knowledge, owner);
        if (retainerVentureFilterError is { } error)
        {
            ReleaseRetainerVentureTable();
            Theme.Wrapped(T(error), color: Theme.Warning);
            return;
        }
        if (retainerVentureFilteredRows.Count == 0)
        {
            ReleaseRetainerVentureTable();
            Theme.Wrapped(T(owner is not null && owner.Profession is not { IsValid: true }
                ? "retainer.ventureProfessionUnknown" : "retainer.ventureEmpty"), true);
            return;
        }
        DrawRetainerVentureResults();
    }

    private void DrawRetainerVentureOwnerSelector(RetainerOwner? selected)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(T("retainer.page.ventureScope"));
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Math.Min(Theme.Space(270), ImGui.GetContentRegionAvail().X));
        ImGui.SetNextWindowSizeConstraints(new(0, 0), new(float.MaxValue,
            ImGui.GetTextLineHeightWithSpacing() * (state.RetainerInventory.Owners.Count + 2)
            + ImGui.GetStyle().WindowPadding.Y * 2));
        if (TextChoice.BeginCombo("retainer.venture.owner", selected is null ? T("retainer.ventureAllOwners") : RetainerVentureOwnerLabel(selected)))
        {
            try
            {
                if (TextChoice.Draw("all", T("retainer.ventureAllOwners"), selected is null))
                    SelectRetainerVentureOwner(null);
                foreach (var owner in state.RetainerInventory.Owners)
                    if (TextChoice.Draw(owner.Alias.ToString(CultureInfo.InvariantCulture), RetainerVentureOwnerLabel(owner),
                        owner.Alias == retainerVentureOwner))
                        SelectRetainerVentureOwner(owner.Alias);
            }
            finally { ImGui.EndCombo(); }
        }
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("retainer.ventureCatalogHint"));
    }

    private string RetainerVentureOwnerLabel(RetainerOwner owner)
        => OwnerLabel(owner.Alias) + (owner.Profession is { IsValid: true } profession
            ? " · " + JobFilterSelection.JobLabel(state.Text, profession.ClassJobId,
                state.Game.FindClassJob(profession.ClassJobId) ?? T("job.unknown")) + " " + profession.Level.ToString(state.Text.Culture) : "");

    private void SelectRetainerVentureOwner(int? owner)
    {
        if (retainerVentureOwner == owner)
            return;
        retainerVentureOwner = owner;
        SetRetainerVenturePage(0);
        ClearRetainerVentureSelection();
    }

    private void DrawRetainerVentureFilters()
    {
        var query = retainerVentureQuery;
        var buttonWidth = ImGui.CalcTextSize(T("common.search")).X + ImGui.GetStyle().FramePadding.X * 2;
        var submitted = retainerVentureSearchInput.Draw(state, "retainer.venture.query", "search.regexQuery", ref query,
            Math.Max(1, ImGui.GetContentRegionAvail().X - buttonWidth - ImGui.GetStyle().ItemSpacing.X),
            tooltipKey: "search.phoneticHint");
        ImGui.SameLine();
        submitted |= Button("common.search", "retainer.venture.search");
        if (submitted)
        {
            retainerVentureSearchInput.Resolve(state, query);
            SetRetainerVenturePage(0);
            retainerVentures.RetryQuery();
        }
        if (query != retainerVentureQuery)
        {
            retainerVentureQuery = query;
            state.CaptureRetainerVentureView(query);
            SetRetainerVenturePage(0);
        }
    }

    private void BuildRetainerVentureFilter(ItemKnowledgeIndex knowledge, RetainerOwner? owner)
    {
        var query = new RetainerVentureQuery(retainerVentureQuery, retainerVentureOwner is not null, owner?.Profession);
        // 释放缓存或静态事实重发不等于用户改变条件；只保留轻量条件和页码，
        // 实际结果增减交给公共分页钳制，不因此强持旧目录或结果集合。
        if (retainerVenturePageQuery is null)
            retainerVenturePageQuery = query;
        else if (retainerVenturePageQuery != query)
        {
            SetRetainerVenturePage(0);
            retainerVenturePageQuery = query;
        }
        var result = retainerVentures.Query(knowledge, state.ItemCatalog, state.ItemNamesRevision, query);
        retainerVentureFilteredRows = result.Rows;
        retainerVentureFilterError = result.ErrorCode;
    }

    private void DrawRetainerVentureResults()
    {
        var pageRows = RetainerVenturePageRows(out _, out _);
        var selected = pageRows.FirstOrDefault(x => x.Source.TaskId == retainerVentureSelected);
        if (!retainerVentureDetailsOpen || selected is null)
        {
            DrawRetainerVentureTable();
            return;
        }
        if (ImGui.GetContentRegionAvail().X < Theme.Space(850))
        {
            if (Button("optimization.backToList", "retainer.venture.back"))
            {
                ClearRetainerVentureSelection();
                return;
            }
            DrawRetainerVentureDetail(selected);
            return;
        }
        if (!ImGui.BeginTable("retainer.venture.workspace", 2, ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
            return;
        try
        {
            ImGui.TableSetupColumn("###retainer.venture.list", ImGuiTableColumnFlags.WidthStretch, 1.7f);
            ImGui.TableSetupColumn("###retainer.venture.detail", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableNextColumn();
            Child("retainer.venture.list", new(0, 0), false, () => selected = DrawRetainerVentureTable());
            ImGui.TableNextColumn();
            Child("retainer.venture.detail", new(0, 0), true, () =>
            {
                if (retainerVentureDetailsOpen && selected is not null)
                {
                    if (Button("browse.closeDetail", "retainer.venture.closeDetail"))
                        ClearRetainerVentureSelection();
                    if (retainerVentureDetailsOpen)
                        DrawRetainerVentureDetail(selected);
                }
            });
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private RetainerVentureRow? DrawRetainerVentureTable()
    {
        var footerHeight = ImGui.GetFrameHeightWithSpacing() * 2;
        var tableHeight = Math.Max(Theme.Space(100), ImGui.GetContentRegionAvail().Y - footerHeight);
        var width = ImGui.GetContentRegionAvail().X;
        var layout = RetainerVentureLayout.ForWidth(width);
        var columns = RetainerVentureTableColumns();
        var hiddenCount = 0;
        for (var i = layout.ColumnCount; i < columns.Count; i++)
            if (retainerVentureTable.Filter(columns[i].Key).Length > 0)
                hiddenCount++;
        if (hiddenCount > 0)
            tableHeight = Math.Max(Theme.Space(100), tableHeight - (hiddenCount + 1) * ImGui.GetFrameHeightWithSpacing());
        if (!ImGui.BeginTable(layout.TableId, layout.ColumnCount,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable
            | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate, new(0, tableHeight)))
            return null;
        IReadOnlyList<RetainerVentureRow> rows;
        int pages, displayCount;
        try
        {
            ImGui.TableSetupScrollFreeze(0, 2);
            var tableColumns = columns.Take(layout.ColumnCount);
            foreach (var column in tableColumns)
                layout.SetupColumn(column.Header, column.UserId);
            retainerVentureTable.DrawHeaders(tableColumns.ToDictionary(x => x.UserId, x => x.Key));
            LocalTableUi.DrawFilterRow(retainerVentureTable,
                tableColumns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable)).ToArray(),
                allFilterableColumns: RetainerVentureLayout.FilterKeys);
            // 以实际列表宽度和本帧表头为准；详情分栏不能在父宽度与子宽度间反复投影。
            rows = RetainerVenturePageRows(out pages, out displayCount);
            if (rows.Count == 0)
                LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
            foreach (var row in rows)
                DrawRetainerVentureRow(row, layout.Compact, layout.Narrow);
        }
        finally
        {
            ImGui.EndTable();
        }
        if (hiddenCount > 0)
        {
            Theme.Wrapped(T("retainer.venture.hiddenFilters", new
            {
                count = hiddenCount
            }), color: Theme.Muted);
            for (var i = layout.ColumnCount; i < columns.Count; i++)
            {
                var column = columns[i];
                var value = retainerVentureTable.Filter(column.Key);
                if (value.Length == 0)
                    continue;
                var label = T("retainer.ventureHiddenFilter", new
                {
                    column = column.Header,
                    value
                });
                if (TextChoice.Button("retainer.venture.clearHidden." + column.Key, label))
                    retainerVentureTable.SetFilter(column.Key, "");
                if (ImGui.IsItemHovered())
                    Theme.Tooltip(label);
            }
        }
        Theme.StatusLine(T("retainer.ventureCount", new
        {
            count = displayCount,
            page = retainerVenturePage + 1,
            pages
        }), T("retainer.ventureCatalogHint"), Theme.Accent);
        ImGui.BeginDisabled(retainerVenturePage == 0);
        try
        {
            if (Button("browse.previous", "retainer.venture.previous"))
                SetRetainerVenturePage(retainerVenturePage - 1);
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ImGui.SameLine();
        ImGui.TextUnformatted(T("retainer.venturePage", new
        {
            page = retainerVenturePage + 1,
            pages
        }));
        ImGui.SameLine();
        ImGui.BeginDisabled(retainerVenturePage >= pages - 1);
        try
        {
            if (Button("browse.next", "retainer.venture.next"))
                SetRetainerVenturePage(retainerVenturePage + 1);
        }
        finally
        {
            ImGui.EndDisabled();
        }
        return rows.FirstOrDefault(x => x.Source.TaskId == retainerVentureSelected);
    }

    // 三种布局按相同顺序显示前 2/4/6 列。只缓存本地化列定义，不保留查询行。
    private IReadOnlyList<RetainerVentureTableColumn> RetainerVentureTableColumns()
    {
        if (ventureColumnLocale == state.Text.Locale)
            return ventureColumns;
        ventureColumns =
        [
            new("item", 1, T("ui.table.item"),
                true, x => x.Item.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Item.Name, b.Item.Name)),
            new("task", 2, T("retainer.ventureTask"),
                true, x => RetainerVentureJobFilter(x.Source) + " " + x.Source.Level.ToString(state.Text.Culture),
                (a, b) => a.Source.Level.CompareTo(b.Source.Level)),
            new("quantities", 3, T("retainer.ventureQuantityTiers"), true, x => string.Join(" / ", x.Source.QuantityTiers),
                (a, b) => a.Source.QuantityTiers.FirstOrDefault().CompareTo(b.Source.QuantityTiers.FirstOrDefault())),
            new("duration", 4, T("retainer.ventureDuration"), true, x => x.Source.MaxMinutes.ToString(state.Text.Culture),
                (a, b) => a.Source.MaxMinutes.CompareTo(b.Source.MaxMinutes)),
            new("itemLevel", 5, T("retainer.ventureItemLevel"), true, x => x.Source.RequiredItemLevel.ToString(state.Text.Culture),
                (a, b) => a.Source.RequiredItemLevel.CompareTo(b.Source.RequiredItemLevel)),
            new("gathering", 6, T("retainer.ventureGathering"), true, x => x.Source.RequiredGathering.ToString(state.Text.Culture),
                (a, b) => a.Source.RequiredGathering.CompareTo(b.Source.RequiredGathering))
        ];
        ventureColumnLocale = state.Text.Locale;
        return ventureColumns;
    }

    private IReadOnlyList<LocalTableColumn<RetainerVentureRow>> RetainerVentureProjectionColumns()
        // 投影使用稳定完整列集；窄布局只裁剪可见控件，不改变已保存筛选的含义。
        => RetainerVentureTableColumns()
            .Select(x => new LocalTableColumn<RetainerVentureRow>(x.Key, x.FilterValue, x.Comparer)).ToArray();

    private IReadOnlyList<RetainerVentureRow> RetainerVenturePageRows(out int pages, out int displayCount)
    {
        var page = retainerVentureProjection.GetPage(retainerVentureFilteredRows, retainerVentureTable,
            RetainerVentureProjectionColumns, retainerVenturePage, RetainerVenturePageSize,
            context: state.Text.Locale);
        displayCount = page.Total;
        pages = page.PageCount;
        SetRetainerVenturePage(page.Page);
        if (ReferenceEquals(retainerVentureSelectionPage, page))
        {
            return page.Rows;
        }
        retainerVentureSelectionPage = page;
        if (page.Rows.All(x => x.Source.TaskId != retainerVentureSelected))
        {
            retainerVentureSelected = page.Rows.FirstOrDefault()?.Source.TaskId ?? 0;
            retainerVentureDetailsOpen = false;
            retainerVentureTable.SetSelectedId(null);
        }
        return page.Rows;
    }

    private void SetRetainerVenturePage(int page)
    {
        if (page is < 0 or > LocalTableStateStore.MaximumPageIndex)
            return;
        retainerVenturePage = page;
        retainerVentureTable.SetPage(page);
    }

    private void ClearRetainerVentureSelection()
    {
        retainerVentureSelected = 0;
        retainerVentureDetailsOpen = false;
        retainerVentureTable.SetSelectedId(null);
    }

    private sealed record RetainerVentureTableColumn(
        string Key, uint UserId, string Header,
        bool Filterable, Func<RetainerVentureRow, string?> FilterValue,
        Comparison<RetainerVentureRow> Comparer);

    private void DrawRetainerVentureRow(RetainerVentureRow row, bool compact, bool narrow)
    {
        var source = row.Source;
        ImGui.PushID((int)source.TaskId);
        try
        {
            var name = row.Item.Name;
            var height = ImGui.GetFrameHeight() * (narrow ? 2 : 1) + ImGui.GetStyle().CellPadding.Y * 2;
            ImGui.TableNextRow(ImGuiTableRowFlags.None, height);
            ImGui.TableNextColumn();
            var rowTop = ImGui.GetCursorPosY();
            if (ImGui.Selectable("###retainer.venture.row", retainerVentureSelected == source.TaskId,
                ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowDoubleClick | ImGuiSelectableFlags.AllowItemOverlap, new(0, height)))
            {
                retainerVentureSelected = source.TaskId;
                retainerVentureDetailsOpen = true;
                retainerVentureTable.SetSelectedId(source.TaskId);
            }
            // 交互紧跟整行命中控件；仅悬停或菜单打开后才解析完整详情。
            ItemNameInteraction.Draw(state, name, row.Item.Id);
            if (ImGui.IsItemHovered())
                ItemTooltip.Show(state, textures, state.Game.FindItem(row.Item.Id), name);
            DrawItemContextMenu(null, new(row.Item.Id), includeInspect: true);
            ImGui.SetCursorPosY(rowTop + (height - ImGui.GetTextLineHeight()) * 0.5f);
            ImGui.TextUnformatted(name);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            var jobName = RetainerVentureJobName(source, compact: true);
            if (narrow)
            {
                ImGui.TextUnformatted(jobName + " · Lv " + source.Level.ToString(state.Text.Culture));
                ImGui.TextDisabled(string.Join(" / ", source.QuantityTiers) + " · " + T("retainer.ventureDurationValue",
                    new
                    {
                        minutes = source.MaxMinutes,
                        cost = source.VentureCost
                    }));
                return;
            }
            ImGui.TextUnformatted(jobName + " · Lv " + source.Level.ToString(state.Text.Culture));
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(string.Join(" / ", source.QuantityTiers));
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(T("retainer.ventureDurationValue", new
            {
                minutes = source.MaxMinutes,
                cost = source.VentureCost
            }));
            if (!compact)
            {
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(source.RequiredItemLevel > 0 ? source.RequiredItemLevel.ToString(state.Text.Culture) : "—");
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(source.RequiredGathering > 0 ? source.RequiredGathering.ToString(state.Text.Culture) : "—");
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private string RetainerVentureJobName(ItemVentureSource source, bool compact = false)
        => source.ClassJobIds is [var id]
            ? JobFilterSelection.JobLabel(state.Text, id, state.Game.FindClassJob(id) ?? source.Jobs, compact)
            : source.Jobs;

    private string RetainerVentureJobFilter(ItemVentureSource source)
        => source.ClassJobIds is [var id]
            ? JobFilterSelection.JobFilterText(state.Text, id, state.Game.FindClassJob(id) ?? source.Jobs)
            : source.Jobs;

    private void DrawRetainerVentureDetail(RetainerVentureRow row)
    {
        if (state.Game.FindItem(row.Item.Id) is not { } item)
        {
            Theme.Wrapped(T("common.unknown"), true);
            return;
        }
        var next = itemInfo.Draw("retainer.venture.detail", item, new(row.Item.Id), new(null, DataQuality.Unknown));
        if (next.ItemId != row.Item.Id)
            ClearRetainerVentureSelection();
        var source = row.Source;
        ImGui.Separator();
        ImGui.TextUnformatted(T("retainer.ventureRequirements"));
        Theme.Wrapped(T("info.ventureRequirements", new
        {
            jobs = RetainerVentureJobName(source),
            level = source.Level,
            cost = source.VentureCost,
            minutes = source.MaxMinutes
        }));
        if (source.RequiredItemLevel > 0)
            Theme.Wrapped(T("info.ventureItemLevel", new
            {
                level = source.RequiredItemLevel
            }));
        if (source.RequiredGathering > 0)
            Theme.Wrapped(T("info.ventureGathering", new
            {
                gathering = source.RequiredGathering
            }));
        Theme.Wrapped(T("info.ventureQuantities", new
        {
            quantities = string.Join(" / ", source.QuantityTiers)
        }));
        if (source.YieldTiers.Count > 0)
        {
            var stat = T(source.QuantityStat == RetainerVentureStat.ItemLevel
                ? "retainer.ventureItemLevel" : "retainer.equipmentPerception");
            Theme.Wrapped(T("retainer.ventureTiers", new
            {
                stat,
                tiers = string.Join(" · ", source.YieldTiers.Select(x => $"{x.Minimum} → {x.Quantity}"))
            }), true);
        }
        var owner = state.RetainerInventory.Owners.FirstOrDefault(x => x.Alias == retainerVentureOwner);
        if (owner?.Profession is { } profession)
        {
            var assessment = RetainerVentureEligibility.Assess(source, profession, state.RetainerInventory.Equipment(owner.Alias));
            Theme.Wrapped(T(assessment.GearMeetsMinimum switch
            {
                true => "retainer.ventureGearMeets",
                false => "retainer.ventureGearBelow",
                _ => "retainer.ventureGearUnknown"
            }), color: assessment.GearMeetsMinimum == true ? Theme.Success : Theme.Warning);
            if (assessment.ExpectedQuantity is { } quantity)
                Theme.Wrapped(T("retainer.ventureExpected", new
                {
                    quantity
                }), color: Theme.Accent);
        }
        Theme.Wrapped(T("retainer.ventureEligibilityLimit"), color: Theme.Muted);
    }

    private void DrawRetainerEquipment(RetainerOwner owner)
    {
        var equipment = state.RetainerInventory.Equipment(owner.Alias);
        if (equipment is null)
        {
            Theme.Wrapped(T("retainer.equipmentUnobserved"), true);
            return;
        }
        // 默认仅显示紧凑属性摘要；14个部位与镶嵌由用户主动展开，避免挤压探险目录。
        Theme.Wrapped(T("retainer.equipmentSummary", new
        {
            ilvl = equipment.AverageItemLevel?.ToString(state.Text.Culture) ?? "—",
            gathering = equipment.Gathering?.ToString(state.Text.Culture) ?? "—",
            perception = equipment.Perception?.ToString(state.Text.Culture) ?? "—"
        }), color: Theme.Accent);
        Theme.Tooltip(T("retainer.equipmentCaptured", new
        {
            time = equipment.CapturedAt.ToLocalTime().ToString("g", state.Text.Culture)
        }));
        if (!ImGui.CollapsingHeader(T("retainer.equipmentDetails") + "###retainer.equipment"))
            return;
        if (!ImGui.BeginTable("retainer.equipment.rows", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable
            | ImGuiTableFlags.SizingStretchProp))
            return;
        try
        {
            ImGui.TableSetupColumn(T("retainer.equipmentSlot"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(85));
            ImGui.TableSetupColumn(T("common.item"));
            ImGui.TableSetupColumn(T("retainer.equipmentMateria"));
            ImGui.TableHeadersRow();
            foreach (var slot in equipment.Slots)
            {
                if (slot.Slot is 5 or 13)
                    continue;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(T(EquipmentSlotChoices.TextKey((ItemEquipmentSlot)slot.Slot)));
                ImGui.TableNextColumn();
                var item = slot.Item is { } key ? state.Game.FindItem(key.ItemId) : null;
                ImGui.TextUnformatted(item is null ? "—" : item.Name + (slot.Item!.Value.IsHQ ? " HQ" : ""));
                if (item is not null)
                {
                    ItemNameInteraction.Draw(state, item.Name, item.Id);
                    if (ImGui.IsItemHovered())
                        ItemTooltip.Show(state, textures, item, item.Name, slot.Item!.Value.IsHQ);
                }
                ImGui.TableNextColumn();
                var melds = slot.Materia.Where(x => x.Id != 0)
                    .Select(x => state.Game.FindMateria(x.Id, x.Grade)?.Name ?? T("common.unknown")).ToArray();
                Theme.Wrapped(melds.Length == 0 ? "—" : string.Join(" / ", melds));
            }
        }
        finally { ImGui.EndTable(); }
    }
}
