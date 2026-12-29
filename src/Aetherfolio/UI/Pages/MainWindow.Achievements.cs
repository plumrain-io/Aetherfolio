using System.Numerics;

using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private AchievementEntry? selectedAchievement;
    private uint? suspendedAchievementId;
    private string achievementSearch = "";
    private uint? achievementKind, achievementCategory;
    private uint? achievementRewardItemId;
    private AchievementCompletion? achievementStatus;
    private bool achievementRegex = true, achievementUiInitialized, achievementUiDirty;
    private DateTimeOffset achievementUiDue;
    private readonly LocalTableState achievementTable;

    private void ResetAchievementUi()
    {
        achievementProjection.Release();
        selectedAchievement = null;
        suspendedAchievementId = null;
        achievementRewardItemId = null;
        achievementUiInitialized = achievementUiDirty = false;
    }

    private void SuspendAchievementUi()
    {
        achievementProjection.Release();
        // 关窗只保留选择键，不能让详情引用继续持有已释放目录的行。
        suspendedAchievementId = selectedAchievement?.Id ?? suspendedAchievementId;
        selectedAchievement = null;
    }

    private void DrawAchievements()
    {
        if (!achievementUiInitialized)
        {
            achievementUiInitialized = true;
            var query = state.AchievementQuery;
            achievementSearch = query.Text;
            achievementKind = query.Kind;
            achievementCategory = query.Category;
            achievementStatus = query.Completion;
            achievementRegex = query.UseRegex;
            achievementRewardItemId = query.RewardItemId;
            suspendedAchievementId = state.NotebookViews.SelectedAchievementId;
        }
        var changed = false;
        ImGui.SetNextItemWidth(-1);
        var searchChanged = TextInput.WithHint("###achievement.search", T("achievement.searchHint"), ref achievementSearch, UserInputLimits.SearchExpression);
        changed |= searchChanged;
        if (searchChanged)
            achievementRewardItemId = null;
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("achievement.searchHint"));
        if (achievementRewardItemId is { } rewardItemId)
        {
            var rewardName = state.Game.FindItem(rewardItemId)?.Name ?? "#" + rewardItemId;
            Theme.Pill(T("achievement.rewardItemFilter", new
            {
                item = rewardName
            }), Theme.Accent);
            ActionFlow.Next(T("achievement.clearRewardItemFilter"));
            if (Button("achievement.clearRewardItemFilter", "achievement.clearRewardItemFilter"))
            {
                achievementRewardItemId = null;
                achievementSearch = "";
                changed = true;
            }
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("achievement.rewardItemFilterHint"));
        }
        if (ImGui.BeginTable("achievement.filters", 2, ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                ImGui.TableNextColumn();
                var previousKind = achievementKind;
                changed |= DrawAchievementGroupPicker("achievement.kind", state.AchievementKinds, ref achievementKind);
                if (previousKind != achievementKind)
                    achievementCategory = null;
                ImGui.TableNextColumn();
                changed |= DrawAchievementGroupPicker("achievement.category", state.AchievementCategories, ref achievementCategory);
                ImGui.TableNextColumn();
                ImGui.TextDisabled(T("achievement.completion"));
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("###achievement.completion",
                    T(achievementStatus is { } status ? AchievementStatusKey(status) : "common.all")))
                {
                    try
                    {
                        if (ImGui.Selectable(Label("common.all", "achievement.status.all"), achievementStatus is null))
                        {
                            achievementStatus = null;
                            changed = true;
                        }
                        foreach (var value in Enum.GetValues<AchievementCompletion>())
                            if (ImGui.Selectable(Label(AchievementStatusKey(value), "achievement.status." + value), achievementStatus == value))
                            {
                                achievementStatus = value;
                                changed = true;
                            }
                    }
                    finally
                    {
                        ImGui.EndCombo();
                    }
                }
                ImGui.TableNextColumn();
                changed |= ImGui.Checkbox(Label("achievement.regex", "achievement.regex"), ref achievementRegex);
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        if (changed)
        {
            suspendedAchievementId = null;
            state.SelectAchievementView(null);
            state.CancelAchievementCounterBatch();
            selectedAchievement = null;
            achievementUiDirty = true;
            achievementUiDue = DateTimeOffset.UtcNow.AddMilliseconds(180);
        }
        if (achievementUiDirty && DateTimeOffset.UtcNow >= achievementUiDue)
        {
            achievementUiDirty = false;
            state.BrowseAchievements(new(achievementSearch, achievementKind, achievementCategory, achievementStatus, achievementRegex,
                achievementRewardItemId));
        }
        ImGui.BeginDisabled(achievementUiDirty || state.AchievementBusy || state.AchievementError is not null);
        try
        {
            if (Button("achievement.copyCsv", "achievement.copy.csv"))
                CopyAchievementExport(true);
            ImGui.SameLine();
            if (Button("achievement.copyJson", "achievement.copy.json"))
                CopyAchievementExport(false);
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ImGui.SameLine();
        if (state.AchievementCounterBatchInProgress)
        {
            ImGui.TextColored(Theme.Accent, T("achievement.counterBatch.progress", new
            {
                count = state.AchievementCounterBatchProcessed,
                total = state.AchievementCounterBatchTotal,
                remaining = state.AchievementCounterBatchRemaining
            }));
            ImGui.SameLine();
            if (Button("achievement.counterBatch.cancel", "achievement.counterBatch.cancel"))
                state.CancelAchievementCounterBatch();
        }
        else
        {
            var blocked = achievementUiDirty ? "common.loading" : state.AchievementCounterBatchRequestBlock;
            ImGui.BeginDisabled(blocked is not null);
            try
            {
                if (Button("achievement.counterBatch.fetch", "achievement.counterBatch.fetch"))
                    state.RequestAchievementCounters(state.AchievementResults.Rows.Select(x => x.Id));
            }
            finally
            {
                ImGui.EndDisabled();
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                Theme.Tooltip(T(blocked ?? "achievement.counterBatch.hint"));
        }
        var requestFailed = !state.AchievementCounterBatchInProgress && state.AchievementRequestStatus is
            "achievement.progress.unavailable"
            or "achievement.progress.sharedBusy" or "achievement.progress.interrupted"
            or "achievement.progress.timeout" or "achievement.progress.failed";
        var message = state.AchievementError is { } error ? T(error)
            : state.AchievementCounterBatchPaused ? T("achievement.progress.pausedTransition")
            : requestFailed ? T(state.AchievementRequestStatus)
            : state.AchievementCompletionNotice is { } completionNotice ? T(completionNotice)
            : state.AchievementBusy || achievementUiDirty ? T("common.loading")
            : AchievementResultScopeText();
        Theme.StatusLine(message, T(state.AchievementCompletionReady ? "achievement.counterHint" : "achievement.waitingHint"),
            state.AchievementError is null && !requestFailed && !state.AchievementCounterBatchPaused ? Theme.Accent : Theme.Warning,
            state.AchievementBusy || achievementUiDirty);
        DrawAchievementWorkspace();
    }

    private bool DrawAchievementGroupPicker(string key, IReadOnlyList<AchievementGroup> groups, ref uint? selected)
    {
        var changed = false;
        // 标签在列内占据固定宽度，控件宽度不把同排相邻内容挤走。
        ImGui.TextDisabled(T(key));
        ImGui.SetNextItemWidth(-1);
        var preview = selected is { } id ? groups.FirstOrDefault(x => x.Id == id)?.Name ?? T("common.all") : T("common.all");
        if (!TextChoice.BeginCombo(key, preview))
            return false;
        try
        {
            if (ImGui.Selectable(Label("common.all", key + ".all"), selected is null))
            {
                selected = null;
                changed = true;
            }
            foreach (var group in groups)
            {
                if (key == "achievement.category" && achievementKind is { } kind
                    && !state.AchievementCategoryInKind(group.Id, kind))
                    continue;
                if (TextChoice.Draw(key + "." + group.Id, group.Name, selected == group.Id))
                {
                    selected = group.Id;
                    changed = true;
                }
            }
        }
        finally
        {
            ImGui.EndCombo();
        }
        return changed;
    }

    private void CopyAchievementExport(bool csv)
    {
        if (state.ExportAchievements(csv) is not { } text)
            return;
        ImGui.SetClipboardText(text);
        state.NoticeKey = "common.exported";
    }

    private void DrawAchievementWorkspace()
    {
        ReconcileAchievementSelection();
        var sideBySide = selectedAchievement is not null && ImGui.GetContentRegionAvail().X >= Theme.Space(880);
        if (!ImGui.BeginTable("achievement.workspace", sideBySide ? 2 : 1,
            ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
            return;
        try
        {
            if (sideBySide)
            {
                ImGui.TableSetupColumn("###achievement.list", ImGuiTableColumnFlags.WidthStretch, 1.6f);
                ImGui.TableSetupColumn("###achievement.detail", ImGuiTableColumnFlags.WidthStretch, 1);
            }
            ImGui.TableNextColumn();
            if (selectedAchievement is null || sideBySide)
                DrawAchievementList();
            if (selectedAchievement is not null)
            {
                if (sideBySide)
                    ImGui.TableNextColumn();
                Child("achievement.detail", new(0, Math.Max(1, ImGui.GetContentRegionAvail().Y)), true, DrawAchievementDetail);
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private void DrawAchievementList()
    {
        if (!ImGui.BeginTable("achievement.rows", 5,
            AdaptiveTable.Flags, new(0, Math.Max(1, ImGui.GetContentRegionAvail().Y)), Math.Max(ImGui.GetContentRegionAvail().X, Theme.Space(760))))
            return;
        try
        {
            AdaptiveTable.SetupColumn(T("achievement.name"), 1, Theme.Space(220), Theme.Space(180), flags: ImGuiTableColumnFlags.NoReorder);
            AdaptiveTable.SetupColumn(T("achievement.category"), 2, Theme.Space(150), Theme.Space(120));
            AdaptiveTable.SetupColumn(T("achievement.reward"), 3, Theme.Space(190), Theme.Space(140));
            AdaptiveTable.SetupColumn(T("achievement.completion"), 4, Theme.Space(85), Theme.Space(76));
            AdaptiveTable.SetupColumn(T("achievement.counter"), 5, Theme.Space(105), Theme.Space(95));
            AdaptiveTable.FreezeIdentity(1, 2, ImGui.GetContentRegionAvail().X);
            achievementTable.DrawHeaders(new Dictionary<uint, string>
            {
                [1] = "name",
                [2] = "category",
                [3] = "reward",
                [4] = "completion",
                [5] = "counter"
            });
            LocalTableUi.DrawFilterRow(achievementTable,
                [new("name"), new("category"), new("reward"), new("completion"), new("counter")]);
            var rows = AchievementTableRows();
            ReconcileAchievementSelection();
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(rows.Count);
                while (clipper.Step())
                    for (var index = clipper.DisplayStart; index < clipper.DisplayEnd; index++)
                    {
                        var row = rows[index];
                        ImGui.PushID((int)row.Id);
                        try
                        {
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();
                            var position = ImGui.GetCursorPos();
                            if (ImGui.Selectable("###achievement.row", selectedAchievement?.Id == row.Id,
                                ImGuiSelectableFlags.SpanAllColumns, new(0, ImGui.GetTextLineHeight())))
                            {
                                selectedAchievement = row;
                                suspendedAchievementId = null;
                                state.SelectAchievementView(row.Id);
                            }
                            if (ImGui.IsItemHovered())
                                Theme.Tooltip(row.Name + "\n" + row.Description);
                            ImGui.SetCursorPos(position);
                            ImGui.TextUnformatted(row.Name);
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(row.Category.Name);
                            ImGui.TableNextColumn();
                            var reward = AchievementRewardText(row);
                            if (reward.Length == 0)
                                ImGui.TextDisabled("—");
                            else
                            {
                                ImGui.TextColored(Theme.Accent, reward);
                                if (ImGui.IsItemHovered())
                                    Theme.Tooltip(reward);
                                if (row.RewardItemName.Length > 0 && state.Game.FindItem(row.RewardItemId) is { } rewardItem)
                                    DrawItemContextMenu(rewardItem, new(rewardItem.Id), includeInspect: true);
                            }
                            ImGui.TableNextColumn();
                            ImGui.TextColored(state.CompletionFor(row.Id) switch
                            {
                                AchievementCompletion.Complete => Theme.Success,
                                AchievementCompletion.Incomplete => Theme.Warning,
                                _ => Theme.Muted
                            },
                                T(AchievementStatusKey(state.CompletionFor(row.Id))));
                            ImGui.TableNextColumn();
                            DrawAlignedNumber(AchievementCountText(row.Id));
                        }
                        finally
                        {
                            ImGui.PopID();
                        }
                    }
            }
            finally
            {
                clipper.Destroy();
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private void DrawAchievementDetail()
    {
        if (selectedAchievement is not { } row)
            return;
        if (Button("achievement.closeDetail", "achievement.detail.close"))
        {
            selectedAchievement = null;
            state.SelectAchievementView(null);
            return;
        }
        ImGui.SameLine();
        if (Button("achievement.copyLocator", "achievement.locator.copy"))
        {
            ImGui.SetClipboardText(row.Kind.Name + " / " + row.Category.Name + " / " + row.Name);
            state.NoticeKey = "common.exported";
        }
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, row.Name);
        Theme.Wrapped(row.Kind.Name + " / " + row.Category.Name, true);
        Theme.Wrapped(row.Description);
        ImGui.Separator();
        Theme.Wrapped(T("achievement.detailStatus", new
        {
            state = T(AchievementStatusKey(state.CompletionFor(row.Id))),
            points = row.Points,
            count = AchievementCountText(row.Id)
        }));
        var counter = state.CounterFor(row.Id);
        ImGui.ProgressBar(counter is null ? 0 : (float)counter.Current / counter.Maximum,
            new(-1, ImGui.GetFrameHeight()), AchievementCountText(row.Id));
        var blocked = state.AchievementRequestBlock(row.Id);
        ImGui.BeginDisabled(state.AchievementCounterBatchInProgress || state.AchievementRequestBlock(row.Id) is not null);
        try
        {
            if (Button("achievement.progress.query", "achievement.queryProgress"))
                state.RequestAchievementCounter(row.Id);
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T(blocked ?? "achievement.counterHint"));
        ImGui.SameLine();
        var requestStatus = state.AchievementRequestStatusFor(row.Id);
        ImGui.TextColored(requestStatus == "achievement.progress.received" ? Theme.Success : Theme.Muted, T(requestStatus));
        Theme.Wrapped(counter is null ? T("achievement.progress.unknown")
            : T("achievement.observedAt", new
            {
                time = counter.ObservedAt.ToLocalTime().ToString("g", state.Text.Culture)
            }), true);
        if (row.RewardItemName.Length > 0)
        {
            ImGui.Separator();
            ImGui.TextDisabled(T("achievement.rewardItem"));
            ImGui.TextUnformatted(row.RewardItemName);
            if (state.Game.FindItem(row.RewardItemId) is { } item)
                DrawItemContextMenu(item, new(item.Id), includeInspect: true);
        }
        if (row.RewardTitle.Length > 0)
        {
            ImGui.TextDisabled(T("achievement.rewardTitle"));
            Theme.Wrapped(row.RewardTitle);
        }
        if (row.RelatedAchievements.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextColored(Theme.Accent, T("achievement.related"));
            if (ImGui.BeginTable("achievement.related.rows", 2,
                ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
            {
                try
                {
                    ImGui.TableSetupColumn(T("achievement.name"), ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn(T("achievement.completion"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(88));
                    foreach (var related in row.RelatedAchievements)
                    {
                        ImGui.PushID((int)related.Id);
                        try
                        {
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(related.Name);
                            ImGui.TableNextColumn();
                            var completion = state.CompletionFor(related.Id);
                            ImGui.TextColored(completion switch
                            {
                                AchievementCompletion.Complete => Theme.Success,
                                AchievementCompletion.Incomplete => Theme.Warning,
                                _ => Theme.Muted
                            },
                                T(AchievementStatusKey(completion)));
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
        }
    }

    private static string AchievementStatusKey(AchievementCompletion status) => status switch
    {
        AchievementCompletion.Complete => "achievement.complete",
        AchievementCompletion.Incomplete => "achievement.incomplete",
        _ => "achievement.unknown"
    };
}
