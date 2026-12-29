using System.Text;

using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private bool organizationChecklistVisible;
    private readonly LocalTableState checklistTable;
    private readonly LocalTableProjection<InventoryOrganizationEntry> checklistProjection = new();

    private void DrawOrganizationChecklist()
    {
        if (Button("checklist.back", "checklist.back"))
        {
            organizationChecklistVisible = false;
            checklistProjection.Release();
            return;
        }
        var visibleEntries = ApplyChecklistTable(state.OrganizationChecklist.Entries);
        Theme.Wrapped(T("sim.all", new
        {
            count = state.OrganizationChecklist.Entries.Count,
            hidden = state.OrganizationChecklist.Entries.Count - visibleEntries.Count,
            hiddenDone = state.OrganizationChecklist.Entries.Count(x => x.Completed) - visibleEntries.Count(x => x.Completed),
            done = state.OrganizationChecklist.Entries.Count(x => x.Completed)
        }), true);
        ActionFlow.Next(T("checklist.copy"));
        if (Button("checklist.copy", "checklist.copy"))
            CopyOrganizationChecklist();
        ActionFlow.Next(T("checklist.clearCompleted"));
        if (Button("checklist.clearCompleted", "checklist.clearCompleted"))
            state.OrganizationChecklist.ClearCompleted();
        var eligible = state.OrganizationChecklist.Entries.Count(RetainerWithdrawalList.CanPrepare);
        Theme.Wrapped(T("rules.prepareScope", new
        {
            count = eligible,
            hidden = eligible - visibleEntries.Count(RetainerWithdrawalList.CanPrepare)
        }), true);
        ImGui.BeginDisabled(!state.CanEditRetainerWithdrawalList || eligible == 0);
        try
        {
            if (Button("retainer.withdraw.list.fromChecklist", "checklist.withdrawal"))
                PrepareOrganizationWithdrawal();
        }
        finally { ImGui.EndDisabled(); }
        Theme.StatusLine(T("checklist.count", new
        {
            count = state.OrganizationChecklist.Entries.Count
        }), T("checklist.hint"), Theme.Muted);
        if (state.OrganizationChecklist.Entries.Count == 0)
        {
            checklistProjection.Release();
            Theme.Wrapped(T("checklist.empty"), true);
            return;
        }
        DrawOrganizationSimulation();
        var columns = ChecklistTableColumns();
        if (!ImGui.BeginTable("checklist.rows", columns.Count, AdaptiveTable.Flags,
            new(0, Math.Max(1, ImGui.GetContentRegionAvail().Y)), Math.Max(ImGui.GetContentRegionAvail().X, Theme.Space(800))))
            return;
        try
        {
            foreach (var column in columns)
                AdaptiveTable.SetupColumn(column.Header, column.UserId, column.Width, column.Width, flags: column.Flags);
            AdaptiveTable.FreezeIdentity(2, 1, ImGui.GetContentRegionAvail().X);
            checklistTable.DrawHeaders(columns.ToDictionary(x => x.UserId, x => x.Key));
            LocalTableUi.DrawFilterRow(checklistTable,
                columns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable,
                    Sensitive: state.Privacy.MaskNames && x.Key == "locations")).ToArray());
            var rows = ApplyChecklistTable(state.OrganizationChecklist.Entries);
            if (rows.Count == 0)
                LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
            foreach (var entry in rows)
            {
                ImGui.PushID(entry.Id.ToString("N"));
                try
                {
                    var row = entry.Row;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var done = entry.Completed;
                    if (ImGui.Checkbox("###done", ref done))
                        entry.Completed = done;
                    ImGui.TableNextColumn();
                    ImGui.TextWrapped(row.Item.Name + QualityMark(row.Key));
                    ItemNameInteraction.Draw(state, row.Item.Name, row.Item.Id);
                    DrawItemContextMenu(new(row.Item.Id, row.Item.Name, row.Item.Category, row.Item.CanHq, row.Item.IconId), row.Key);
                    ImGui.TextDisabled(state.FormatCount(row.Quantity));
                    ImGui.TableNextColumn();
                    ImGui.TextWrapped(OptimizationFindingSummary(row, entry.Query.Rule));
                    if (state.Simulation?.Rows.FirstOrDefault(x => x.Id == entry.Id) is { } allocation)
                        DrawAllocation(allocation);
                    if (state.OrganizationEntryNeedsReview(entry))
                        Theme.Wrapped(T("checklist.changed"), color: Theme.Warning);
                    ImGui.TableNextColumn();
                    DrawOptimizationLocations(OptimizationLocationDisplay(row));
                    ImGui.TableNextColumn();
                    if (entry.BoundSlot is { } slot)
                        Theme.Wrapped(LocationLabel(slot) + " × " + state.FormatCount(slot.Quantity), true);
                    DrawOrganizationEditor(entry);
                    if (Button("optimization.basis", "basis"))
                        ImGui.OpenPopup("checklist.basis");
                    ImGui.SetNextWindowSizeConstraints(new(Theme.Space(260), 0), new(Theme.Space(480), Theme.Space(430)));
                    if (ImGui.BeginPopup("checklist.basis"))
                    {
                        try
                        {
                            ImGui.TextUnformatted(row.Item.Name + QualityMark(row.Key));
                            if (state.OrganizationEntryNeedsReview(entry))
                                Theme.Wrapped(T("checklist.changed"), color: Theme.Warning);
                            DrawOptimizationDetail(row, entry.Query.Rule);
                        }
                        finally { ImGui.EndPopup(); }
                    }
                    ActionFlow.Next(T("checklist.remove"));
                    if (Button("checklist.remove", "remove"))
                        state.OrganizationChecklist.Remove(entry.Id);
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

    private IReadOnlyList<InventoryOrganizationEntry> ApplyChecklistTable(
        IReadOnlyList<InventoryOrganizationEntry> rows)
        => checklistProjection.Get(rows, checklistTable, ChecklistProjectionColumns,
            factsVersion: state.OrganizationChecklist.Revision,
            context: state.Text.Locale + "|" + state.Privacy.MaskNames,
            factsSource: state.RetainerInventory.Owners);

    private IReadOnlyList<LocalTableColumn<InventoryOrganizationEntry>> ChecklistProjectionColumns()
        => ChecklistTableColumns()
            .Select(x => new LocalTableColumn<InventoryOrganizationEntry>(x.Key, x.FilterValue, x.Comparer)).ToArray();

    private IReadOnlyList<ChecklistTableColumn> ChecklistTableColumns() =>
    [
        new("done", 1, T("checklist.done"), ImGuiTableColumnFlags.WidthFixed,
            Theme.Space(55), true, x => x.Completed ? "done" : "pending",
            (a, b) => a.Completed.CompareTo(b.Completed)),
        new("item", 2, T("ui.table.item"), ImGuiTableColumnFlags.WidthFixed,
            Theme.Space(180), true, x => x.Row.Item.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Row.Item.Name, b.Row.Item.Name)),
        new("basis", 3, T("checklist.basis"), ImGuiTableColumnFlags.WidthStretch,
            Theme.Space(250), true, x => T(OptimizationRuleKeys[(int)x.Query.Rule]) + " " + OptimizationFinding(x.Row, x.Query.Rule),
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(
                OptimizationFinding(a.Row, a.Query.Rule), OptimizationFinding(b.Row, b.Query.Rule))),
        new("locations", 4, T("optimization.locations"), ImGuiTableColumnFlags.WidthStretch,
            Theme.Space(220), true, x => string.Join(" ", x.Row.Locations.Select(LocationLabel)),
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(
                string.Join(" ", a.Row.Locations.Select(LocationLabel)), string.Join(" ", b.Row.Locations.Select(LocationLabel)))),
        new("actions", 5, T("optimization.actions"), ImGuiTableColumnFlags.NoSort,
            Theme.Space(130), false, _ => null, (_, _) => 0),
    ];

    private sealed record ChecklistTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Width,
        bool Filterable, Func<InventoryOrganizationEntry, string?> FilterValue,
        Comparison<InventoryOrganizationEntry> Comparer);

    private void CopyOrganizationChecklist()
    {
        try
        {
            var text = new StringBuilder(T("checklist.exportTitle")).AppendLine().AppendLine(T("checklist.hint"));
            foreach (var entry in state.OrganizationChecklist.Entries)
            {
                var row = entry.Row;
                text.AppendLine().Append(entry.Completed ? "[x] " : "[ ] ").Append(row.Item.Name).Append(row.Key.IsHQ ? " HQ" : " NQ")
                    .Append(" · ").Append(state.FormatCount(row.Quantity)).Append(" · ").AppendLine(T(OptimizationRuleKeys[(int)entry.Query.Rule]));
                text.AppendLine(OptimizationFinding(row, entry.Query.Rule));
                if (entry.Origin != null || entry.Destination != null || entry.Requested != null)
                {
                    text.Append(T("rules.from")).Append(": ").Append(entry.Origin is { } from ? OptimizationStorageLabel(from) : T("rules.auto"))
                        .Append(" → ").Append(entry.Destination is { } to ? OptimizationStorageLabel(to) : T("rules.auto"))
                        .Append(" × ").AppendLine(entry.Requested is { } count ? state.FormatCount(count) : T("rules.auto"));
                    if (entry.BoundSlot is { } slot)
                        text.Append(T("rules.slot")).Append(": ").Append(LocationLabel(slot)).Append(" × ").AppendLine(state.FormatCount(slot.Quantity));
                }
                text.AppendLine(T("optimization.policy", new
                {
                    protection = T(row.Protected ? "common.yes" : "common.no"),
                    retain = row.RetainQuantity > 0 ? state.FormatCount(row.RetainQuantity) : T("opt.review.nofloor")
                }));
                if (state.OrganizationEntryNeedsReview(entry))
                    text.AppendLine(T("checklist.changed"));
                foreach (var location in row.Locations)
                    text.Append("  ").Append(LocationLabel(location)).Append(" · ").AppendLine(state.FormatCount(location.Quantity));
            }
            ImGui.SetClipboardText(text.ToString());
            state.NoticeKey = "common.exported";
            state.Trace.Event("inventory.checklist.copy", $"entries={state.OrganizationChecklist.Entries.Count}");
        }
        catch (Exception ex)
        {
            state.Trace.Fault("inventory.checklist.copy", ex);
            state.NoticeKey = "common.failed";
        }
    }
}
