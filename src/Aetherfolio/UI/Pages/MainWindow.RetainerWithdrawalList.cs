using System.Text.Json;

using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private static readonly JsonSerializerOptions WithdrawalExportOptions = new() { WriteIndented = true };
    private string retainerWithdrawalJson = "";
    private IReadOnlyList<RetainerWithdrawalItem>? retainerWithdrawalImport, submittedWithdrawalItems;
    private IReadOnlyDictionary<ItemKey, long>? submittedWithdrawalBaseline;
    private long retainerWithdrawalScope = -1, observedWithdrawalOpen;
    private string? retainerWithdrawalError;
    private bool editWithdrawalImport;
    private LocalTableState? withdrawalListTable;
    private readonly LocalTableProjection<RetainerWithdrawalItem> withdrawalListProjection = new();
    private readonly Dictionary<ItemKey, int> withdrawalQuantityEdits = [];
    private IReadOnlyList<RetainerWithdrawalItem>? observedWithdrawalItems;

    private void SynchronizeRetainerWithdrawalUi()
    {
        if (retainerWithdrawalScope != state.PersonalScopeRevision)
        {
            retainerWithdrawalScope = state.PersonalScopeRevision;
            ReleaseRetainerWithdrawalUi();
            observedWithdrawalOpen = 0;
        }
        if (observedWithdrawalOpen != state.RetainerWithdrawalOpenRevision)
        {
            observedWithdrawalOpen = state.RetainerWithdrawalOpenRevision;
            requestedRetainerTab = RetainerPageTab.Withdrawal;
        }
    }

    private void DrawRetainerWithdrawalList()
    {
        var importing = editWithdrawalImport || retainerWithdrawalImport is not null;
        if (!importing && !state.RetainerAutomationBusy && state.RetainerWithdrawalItems.Count > 0)
            DrawWithdrawalSources();
        var preview = state.WithdrawalPreview;
        ImGui.BeginDisabled(state.RetainerAutomationBusy || state.RetainerStartBlock is not null
            || importing || preview == null || preview.Plan.Visits.Count == 0
            || !state.WithdrawalPreviewCurrent(state.RetainerWithdrawalItems));
        try
        {
            if (Button("retainer.withdraw.start", "withdrawal.start", true)
                && CommitWithdrawalQuantityEdits())
            {
                var previousRemaining = state.RetainerWithdrawalRunning ? state.RetainerWithdrawalRemaining : null;
                if (state.StartPreviewedWithdrawal(state.RetainerWithdrawalItems))
                {
                    submittedWithdrawalItems = state.RetainerWithdrawalItems;
                    submittedWithdrawalBaseline = previousRemaining;
                }
                else
                    state.NoticeKey = "visit.recheck";
            }
        }
        finally { ImGui.EndDisabled(); }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T(state.RetainerStartBlock ?? (state.RetainerWithdrawalItems.Count == 0
                ? "retainer.withdraw.list.empty" : "retainer.withdraw.hint")));
        ActionFlow.Next(T("retainer.withdraw.list.clipboard"));
        ImGui.BeginDisabled(!state.CanEditRetainerWithdrawalList);
        try
        {
            if (Button("retainer.withdraw.list.clipboard", "withdrawal.clipboard"))
            {
                ClearWithdrawalImport();
                try
                {
                    retainerWithdrawalJson = ImGui.GetClipboardText();
                    if (retainerWithdrawalJson.Length > RetainerWithdrawal.MaximumJsonLength)
                    {
                        retainerWithdrawalJson = "";
                        throw new ArgumentException("Clipboard list exceeds the input limit.");
                    }
                    editWithdrawalImport = true;
                    ParseRetainerWithdrawalImport();
                }
                catch (Exception ex)
                {
                    retainerWithdrawalError = "retainer.withdraw.list.clipboardFailed";
                    state.Trace.Fault("inventory.withdrawalList.clipboard", ex);
                }
            }
            ActionFlow.Next(T("retainer.withdraw.list.input"));
            if (Button("retainer.withdraw.list.input", "withdrawal.input"))
                editWithdrawalImport = true;
        }
        finally { ImGui.EndDisabled(); }
        if (state.RetainerWithdrawalItems.Count > 0)
        {
            ActionFlow.Next(T("retainer.withdraw.list.more"));
            if (Button("retainer.withdraw.list.more", "withdrawal.more"))
                ImGui.OpenPopup("withdrawal.more.menu");
            if (ImGui.BeginPopup("withdrawal.more.menu"))
            {
                try
                {
                    if (ImGui.MenuItem(T("retainer.withdraw.list.copy")) && CommitWithdrawalQuantityEdits())
                    {
                        ImGui.SetClipboardText(JsonSerializer.Serialize(state.RetainerWithdrawalItems, WithdrawalExportOptions));
                        state.NoticeKey = "retainer.withdraw.list.copied";
                    }
                    if (ImGui.MenuItem(T("retainer.withdraw.list.clear"), false, state.CanEditRetainerWithdrawalList))
                        state.SaveRetainerWithdrawalItems([]);
                }
                finally { ImGui.EndPopup(); }
            }
        }
        Theme.StatusLine(T("retainer.withdraw.list.summary", new
        {
            count = state.RetainerWithdrawalItems.Count
        }),
            T("retainer.withdraw.list.hint") + "\n" + T("retainer.withdraw.hint"), Theme.Muted);
        if ((retainerWithdrawalError ?? state.RetainerWithdrawalListError) is { } error)
        {
            Theme.Wrapped(T(error), color: Theme.Warning);
            if (state.RetainerWithdrawalListError is not null && !state.RetainerAutomationBusy
                && Button("retainer.withdraw.list.retry", "withdrawal.retry"))
                state.RetryRetainerWithdrawalList();
        }
        DrawRetainerWithdrawalImport();
        if (editWithdrawalImport || retainerWithdrawalImport is not null)
            return;
        if (state.RetainerWithdrawalItems.Count == 0)
        {
            Theme.Wrapped(T("retainer.withdraw.list.empty"), true);
            return;
        }
        DrawRetainerWithdrawalRows();
    }

    private void DrawWithdrawalSources()
    {
        var mode = (int)state.PreviewMode;
        ImGui.SetNextItemWidth(Theme.Space(200));
        if (ImGui.Combo("###visit.mode", ref mode, [T("visit.fixed"), T("visit.topUp")], 2)
            && CommitWithdrawalQuantityEdits())
            state.PreviewWithdrawal(state.RetainerWithdrawalItems, state.WithdrawalPreview?.Allowed, (WithdrawalMode)mode);
        ActionFlow.Next(T("visit.preview"));
        if (Button("visit.preview", "visit.preview") && CommitWithdrawalQuantityEdits())
            state.PreviewWithdrawal(state.RetainerWithdrawalItems, state.WithdrawalPreview?.Allowed, (WithdrawalMode)mode);
        if (state.WithdrawalPreview is not { } preview)
            return;
        if (!state.WithdrawalPreviewCurrent(state.RetainerWithdrawalItems))
        {
            Theme.Wrapped(T("visit.recheck"), color: Theme.Warning);
            return;
        }
        var plan = preview.Plan;
        if (preview.TopUpLimits != null)
            Theme.Wrapped(T("visit.limit", new
            {
                limit = preview.Quantity
            }), color: Theme.Warning);
        Theme.Wrapped(T("visit.summary", new
        {
            kinds = preview.Items.Count,
            quantity = preview.Quantity,
            visits = plan.Visits.Count,
            allowed = preview.Allowed.Count,
            missing = plan.Missing.Values.Sum()
        }));
        if (Button("visit.all", "visit.all"))
            state.PreviewWithdrawal(preview.Items, mode: (WithdrawalMode)mode);
        foreach (var source in preview.Sources)
        {
            var alias = state.RetainerInventory.AliasFor(source.Token);
            var allow = preview.Allowed.Contains(source.Token);
            if (ImGui.Checkbox("###visit." + alias, ref allow))
            {
                var allowed = preview.Allowed.ToHashSet();
                if (allow)
                    allowed.Add(source.Token);
                else
                    allowed.Remove(source.Token);
                state.PreviewWithdrawal(preview.Items, allowed, (WithdrawalMode)mode);
            }
            ImGui.SameLine();
            var order = 0;
            foreach (var visit in plan.Visits)
            {
                order++;
                if (visit.Token == source.Token)
                    break;
            }
            var selected = plan.Visits.FirstOrDefault(x => x.Token == source.Token);
            var label = !allow ? T("visit.out") : source.CapturedAt == null ? T("common.unknown")
                : selected == null ? T("visit.backup") : T("visit.order", new
                {
                    order,
                    count = selected.Contribution.Values.Sum()
                });
            ImGui.TextUnformatted(OwnerLabel(alias) + " · " + label);
            if (selected != null && ImGui.IsItemHovered())
                Theme.Tooltip(string.Join("\n", preview.Items.Where(x => selected.Contribution.ContainsKey(x.Key))
                    .Select(x => WithdrawalItemName(x) + " × " + selected.Contribution[x.Key])));
        }
    }

    private void DrawRetainerWithdrawalImport()
    {
        if (!editWithdrawalImport && retainerWithdrawalImport is null)
            return;
        ImGui.BeginDisabled(!state.CanEditRetainerWithdrawalList);
        try
        {
            ImGui.Separator();
            Theme.Wrapped(T("retainer.withdraw.input"), true);
            if (TextInput.Multiline("###withdrawal.import", ref retainerWithdrawalJson, RetainerWithdrawal.MaximumJsonLength, new(-1, Theme.Space(80))))
            {
                retainerWithdrawalImport = null;
                retainerWithdrawalError = null;
            }
            if (Button("retainer.withdraw.preview", "withdrawal.preview"))
                ParseRetainerWithdrawalImport();
            ActionFlow.Next(T("common.cancel"));
            if (Button("common.cancel", "withdrawal.import.cancel"))
                ClearWithdrawalImport();
            if (retainerWithdrawalImport is not { } preview)
                return;
            Theme.Wrapped(T("retainer.withdraw.list.importPreview", new
            {
                count = preview.Count
            }));
            Child("withdrawal.import.preview", new(0, Theme.Space(90)), true, () =>
            {
                foreach (var row in preview)
                    Theme.Wrapped(WithdrawalItemName(row) + " × " + state.FormatCount(row.Quantity));
            });
            if (Button("retainer.withdraw.list.merge", "withdrawal.merge", true)
                && state.SaveRetainerWithdrawalItems(preview, merge: true))
                ClearWithdrawalImport();
            ActionFlow.Next(T("retainer.withdraw.list.replace"));
            if (Button("retainer.withdraw.list.replace", "withdrawal.replace")
                && state.SaveRetainerWithdrawalItems(preview))
                ClearWithdrawalImport();
            ImGui.Separator();
        }
        finally { ImGui.EndDisabled(); }
    }

    private void DrawRetainerWithdrawalRows()
    {
        SynchronizeWithdrawalQuantityEdits();
        withdrawalListTable ??= new("retainer.withdrawalList", state.LocalTableStates);
        var availableWidth = ImGui.GetContentRegionAvail().X;
        if (!ImGui.BeginTable("withdrawal.rows.full", ItemListTable.Withdrawal.Count, ItemListTable.Flags,
            new(0, Math.Max(ImGui.GetFrameHeight() * 3, ImGui.GetContentRegionAvail().Y))))
            return;
        var commitQuantities = false;
        ItemKey? remove = null;
        var runRemaining = state.RetainerWithdrawalRunning ? state.RetainerWithdrawalRemaining : null;
        // 新请求尚未被控制器接受或被拒绝时，不能把上一次运行的剩余量套到本次清单。
        var showRemaining = state.WithdrawalPreview == null && ReferenceEquals(submittedWithdrawalItems, state.RetainerWithdrawalItems)
            && runRemaining is not null && !ReferenceEquals(submittedWithdrawalBaseline, runRemaining);
        var limits = state.WithdrawalPreviewCurrent(state.RetainerWithdrawalItems)
            ? state.WithdrawalPreview?.TopUpLimits : showRemaining ? state.RunLimits : null;
        try
        {
            ItemListTable.SetupColumns(ItemListTable.Withdrawal, key => T(key), availableWidth);
            ItemListTable.DrawHeaders(ItemListTable.Withdrawal, withdrawalListTable);
            var rows = withdrawalListProjection.Get(state.RetainerWithdrawalItems, withdrawalListTable, () =>
            [
                new("item", WithdrawalItemName, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(WithdrawalItemName(a), WithdrawalItemName(b))),
                new("quantity", x => x.Quantity.ToString(state.Text.Culture), (a, b) => a.Quantity.CompareTo(b.Quantity))
            ], context: state.Text.Locale);
            if (rows.Count == 0)
                LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
            var rowLayout = new TableRowLayout(Theme.Space(20));
            foreach (var row in rows)
            {
                ImGui.PushID(row.ItemId + (row.Hq ? ":hq" : ":nq"));
                try
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var item = state.Game.FindItem(row.ItemId);
                    DrawTableItemIcon(item?.IconId ?? 0, rowLayout);
                    ImGui.TextUnformatted(WithdrawalItemName(row));
                    if (limits?.TryGetValue(row.Key, out var cap) == true)
                        ImGui.TextDisabled(T("visit.max", new
                        {
                            cap
                        }));
                    ImGui.TableNextColumn();
                    ImGui.BeginDisabled(!state.CanEditRetainerWithdrawalList);
                    var quantity = withdrawalQuantityEdits.GetValueOrDefault(row.Key, (int)row.Quantity);
                    // 不使用EnterReturnsTrue，确保失焦前的编辑值也能进入托管草稿；这里只收集，不逐键写盘。
                    NumberInput.DrawInt("###quantity", ref quantity, 1, (int)RetainerWithdrawalList.MaximumQuantity);
                    withdrawalQuantityEdits[row.Key] = quantity;
                    commitQuantities |= ImGui.IsItemDeactivatedAfterEdit();
                    ImGui.EndDisabled();
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(showRemaining && runRemaining!.TryGetValue(row.Key, out var remaining)
                        ? state.FormatCount(remaining) : "—");
                    ImGui.TableNextColumn();
                    ImGui.BeginDisabled(!state.CanEditRetainerWithdrawalList);
                    if (Button("common.remove", "remove"))
                        remove = row.Key;
                    ImGui.EndDisabled();
                }
                finally { ImGui.PopID(); }
            }
        }
        finally { ImGui.EndTable(); }
        if (commitQuantities || remove is not null)
            CommitWithdrawalQuantityEdits(remove);
    }

    private bool CommitWithdrawalQuantityEdits(ItemKey? remove = null)
    {
        SynchronizeWithdrawalQuantityEdits();
        var next = state.RetainerWithdrawalItems.Where(x => x.Key != remove).Select(x => x with
        {
            Quantity = Math.Clamp(withdrawalQuantityEdits.GetValueOrDefault(x.Key, (int)x.Quantity),
                1, (int)RetainerWithdrawalList.MaximumQuantity)
        }).ToArray();
        if (!next.SequenceEqual(state.RetainerWithdrawalItems) && !state.SaveRetainerWithdrawalItems(next))
            return false;
        withdrawalQuantityEdits.Clear();
        return true;
    }

    private void SynchronizeWithdrawalQuantityEdits()
    {
        if (ReferenceEquals(observedWithdrawalItems, state.RetainerWithdrawalItems))
            return;
        observedWithdrawalItems = state.RetainerWithdrawalItems;
        withdrawalQuantityEdits.Clear();
    }

    private string WithdrawalItemName(RetainerWithdrawalItem row)
        => (state.Game.FindItem(row.ItemId)?.Name ?? $"#{row.ItemId}") + (row.Hq ? " HQ" : " NQ");

    private void ParseRetainerWithdrawalImport()
    {
        try
        {
            var parsed = RetainerWithdrawal.Parse(retainerWithdrawalJson);
            if (parsed.Remaining.Keys.Any(key => state.Game.FindItem(key.ItemId) is not { } item || key.IsHQ && !item.CanHq))
                throw new ArgumentException();
            retainerWithdrawalImport = parsed.Remaining.Select(x => new RetainerWithdrawalItem(x.Key.ItemId, x.Value, x.Key.IsHQ)).ToArray();
            retainerWithdrawalError = null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or OverflowException)
        {
            retainerWithdrawalImport = null;
            retainerWithdrawalError = "retainer.withdraw.invalid";
        }
    }

    private void ClearWithdrawalImport()
    {
        retainerWithdrawalImport = null;
        retainerWithdrawalJson = "";
        editWithdrawalImport = false;
        retainerWithdrawalError = null;
    }

    private void ReleaseRetainerWithdrawalUi()
    {
        ClearWithdrawalImport();
        submittedWithdrawalItems = null;
        submittedWithdrawalBaseline = null;
        withdrawalListProjection.Release();
        withdrawalQuantityEdits.Clear();
        observedWithdrawalItems = null;
    }

    private void PreviewRetainerWithdrawalItems(IEnumerable<RetainerWithdrawalItem> items)
    {
        // 先同步作用域，避免首次进入雇员页时把刚生成的导入预览当旧角色草稿清掉。
        SynchronizeRetainerWithdrawalUi();
        retainerWithdrawalJson = JsonSerializer.Serialize(items, WithdrawalExportOptions);
        editWithdrawalImport = true;
        ParseRetainerWithdrawalImport();
        state.OpenRetainerWithdrawalList();
    }

    private void PrepareOrganizationWithdrawal()
    {
        IReadOnlyList<RetainerWithdrawalItem> items;
        try
        {
            items = RetainerWithdrawalList.FromChecklist(state.OrganizationChecklist.Entries);
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            state.NoticeKey = "rules.prepareInvalid";
            return;
        }
        if (items.Count == 0)
        {
            state.NoticeKey = "retainer.withdraw.list.noRetainerSource";
            return;
        }
        PreviewRetainerWithdrawalItems(items);
    }
}
