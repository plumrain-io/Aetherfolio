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
    private bool achievementRegex = true, achievementHideUnavailableAndLegacy = true, achievementUiInitialized, achievementUiDirty;
    private DateTimeOffset achievementUiDue;
    private readonly LocalTableState achievementTable;
    private (uint Id, string Name, string Reason)[] achievementFailureRows = [];
    private (string Key, string? FilePath)? achievementFeedback;

    private void ResetAchievementUi()
    {
        achievementFeedback = null;
        achievementFailureRows = [];
        achievementProjection.Release();
        selectedAchievement = null;
        suspendedAchievementId = null;
        achievementRewardItemId = null;
        achievementUiInitialized = achievementUiDirty = false;
    }

    private void SuspendAchievementUi()
    {
        achievementFeedback = null;
        achievementFailureRows = [];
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
            achievementHideUnavailableAndLegacy = query.HideUnavailableAndLegacy;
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
        if (ImGui.Checkbox(Label("achievement.hideUnavailableAndLegacy", "achievement.hideUnavailableAndLegacy"),
            ref achievementHideUnavailableAndLegacy))
        {
            changed = true;
            if (achievementHideUnavailableAndLegacy)
            {
                if (achievementKind is { } kind && state.IsAchievementKindExcluded(kind))
                {
                    achievementKind = null;
                    achievementCategory = null;
                }
                else if (achievementCategory is { } category && state.IsAchievementCategoryExcluded(category))
                    achievementCategory = null;
            }
        }
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("achievement.hideUnavailableAndLegacyHint"));
        if (changed)
        {
            achievementFeedback = null;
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
                achievementRewardItemId, achievementHideUnavailableAndLegacy));
        }
        DrawAchievementActions();
        DrawAchievementStatus();
        if (state.AchievementCacheUnavailable)
            Theme.Wrapped(T("achievement.counterBatch.cacheUnavailable"), color: Theme.Error);
        DrawAchievementWorkspace();
    }

    private void DrawAchievementActions()
    {
        if (state.AchievementCounterBatchInProgress)
        {
            using var style = Theme.Button(false);
            var width = ImGui.CalcTextSize(T("achievement.counterBatch.fetch")).X + ImGui.GetStyle().FramePadding.X * 2;
            if (ImGui.Button(Label("achievement.counterBatch.cancel", "achievement.counterBatch.cancel"), new Vector2(width, 0)))
                state.CancelAchievementCounterBatch();
        }
        else
        {
            var blocked = achievementUiDirty ? "common.loading" : state.AchievementCounterBatchRequestBlock;
            if (AchievementAction("achievement.counterBatch.fetch", blocked is null, blocked ?? "achievement.counterBatch.hint"))
                state.RequestAchievementCounters(state.AchievementResults.Rows.Select(x => x.Id));
        }
        DrawAchievementExportButtons();

        const string detailsKey = "achievement.counterBatch.viewFailures";
        const string retryKey = "achievement.counterBatch.retryFailed";
        var detailsWidth = ImGui.CalcTextSize(T(detailsKey)).X + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X;
        ActionFlow.Next(T(retryKey), detailsWidth);
        if (AchievementAction(retryKey, !achievementUiDirty && state.CanRetryFailedAchievementCounters,
            state.HasDeferredAchievementCounters ? "achievement.progress.resumeLater" : "achievement.counterBatch.retryFailedHint"))
            state.RetryFailedAchievementCounters();

        ActionFlow.Next(T(detailsKey));
        var canView = !achievementUiDirty && !state.AchievementCounterBatchInProgress && state.AchievementCounterBatchFailed > 0;
        if (AchievementAction(detailsKey, canView))
        {
            achievementFailureRows = state.GetAchievementFailureDetails();
            ImGui.OpenPopup("achievement.failures");
        }
        if (canView)
            DrawAchievementFailures();
        else
            achievementFailureRows = [];

        if (state.HasDeferredAchievementCounters)
        {
            const string resumeKey = "achievement.counterBatch.resume";
            ActionFlow.Next(T(resumeKey));
            if (AchievementAction(resumeKey, !achievementUiDirty && state.CanContinueAchievementCounters, "achievement.counterBatch.resumeHint"))
                state.ContinueAchievementCounters();
        }
    }

    private bool AchievementAction(string key, bool enabled, string? hint = null)
    {
        ImGui.BeginDisabled(!enabled);
        bool clicked;
        try
        {
            clicked = Button(key, key);
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (hint is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T(hint));
        return clicked;
    }

    private void DrawAchievementStatus()
    {
        var running = state.AchievementCounterBatchInProgress;
        if (state.TryTakeAchievementFile(out var path))
            achievementFeedback = path is null ? ("achievement.export.failed", null) : ("achievement.export.saved", path);
        if (running)
            achievementFeedback = null;
        var finished = !running && state.AchievementCounterBatchTotal > 0;
        var warning = finished && state.AchievementRequestStatus != "achievement.progress.received";
        var waitingForGame = state.AchievementRequestStatus is "achievement.progress.waitingSlot" or "achievement.progress.checkingSlot";
        var message = state.AchievementError is { } error ? T(error)
            : state.AchievementCounterBatchPaused ? T("achievement.progress.pausedTransition")
            : waitingForGame ? T(state.AchievementRequestStatus)
            : state.HasDeferredAchievementCounters ? T("achievement.progress.resumeLater")
            : warning ? T(state.AchievementRequestStatus)
            : running ? T("achievement.counterBatch.progress", new
            {
                count = state.AchievementCounterBatchProcessed,
                total = state.AchievementCounterBatchTotal,
                remaining = state.AchievementCounterBatchRemaining
            })
            : state.AchievementCompletionNotice is { } completionNotice ? T(completionNotice)
            : state.AchievementBusy || achievementUiDirty ? T("common.loading")
            : AchievementResultScopeText();
        var hint = state.HasDeferredAchievementCounters || waitingForGame ? message + "\n" + T("achievement.progress.busyHint")
            : warning ? message : running ? T("achievement.progress.reading")
            : T(state.AchievementCompletionReady ? "achievement.counterHint" : "achievement.waitingHint");
        var failed = state.AchievementError is not null || finished && (state.AchievementCounterBatchFailed > 0
            || state.AchievementRequestStatus is "achievement.progress.failed" or "achievement.progress.unavailable");
        if (state.AchievementFileBusy)
            Theme.StatusLine(T("achievement.export.running"), T("achievement.export.running"), Theme.Accent, true);
        else if (achievementFeedback is { } notice && !state.AchievementBusy && state.AchievementError is null)
        {
            var text = notice.FilePath is { } saved ? T(notice.Key, new
            {
                path = saved
            }) : T(notice.Key);
            var color = notice.Key is "achievement.copy.failed" or "achievement.export.failed" ? Theme.Error : Theme.Success;
            // 结果直接显示在原状态区。完整路径按可用宽度换行，不使用单行裁切或悬停提示。
            ImGui.AlignTextToFramePadding();
            Theme.Wrapped("•  " + text, color: color);
        }
        else
            Theme.StatusLine(message, hint,
                failed ? Theme.Error : warning || state.AchievementCounterBatchPaused ? Theme.Warning : Theme.Accent,
                state.AchievementBusy || achievementUiDirty);
        if (!finished)
            return;

        ImGui.TextColored(Theme.Muted, T("achievement.counterBatch.succeeded", new
        {
            count = state.AchievementCounterBatchSucceeded
        }));
        DrawCount("achievement.counterBatch.failed", state.AchievementCounterBatchFailed,
            state.AchievementCounterBatchFailed > 0 ? Theme.Error : Theme.Muted);
        DrawCount("achievement.counterBatch.skipped", state.AchievementCounterBatchSkipped, Theme.Muted);
        DrawCount("achievement.counterBatch.notExecuted", state.AchievementCounterBatchNotExecuted, Theme.Muted);

        void DrawCount(string key, int count, Vector4 color)
        {
            var text = "· " + T(key, new
            {
                count
            });
            ActionFlow.Next(text);
            ImGui.TextColored(color, text);
        }
    }

    private void DrawAchievementFailures()
    {
        if (!ImGui.IsPopupOpen("achievement.failures"))
        {
            achievementFailureRows = [];
            return;
        }
        var viewport = ImGui.GetMainViewport().WorkSize;
        var width = Math.Max(1, Math.Min(Theme.Space(680), viewport.X - Theme.Space(32)));
        var height = Math.Max(1, Math.Min(Theme.Space(420), viewport.Y - Theme.Space(32)));
        ImGui.SetNextWindowSizeConstraints(new(width, 0), new(width, height));
        if (!ImGui.BeginPopup("achievement.failures"))
            return;
        try
        {
            if (!ImGui.BeginTable("achievement.failures.rows", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                return;
            try
            {
                ImGui.TableSetupColumn(T("browse.id"), ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("00000").X);
                ImGui.TableSetupColumn(T("achievement.name"), ImGuiTableColumnFlags.WidthStretch, 2);
                ImGui.TableSetupColumn(T("achievement.counterBatch.failureReason"), ImGuiTableColumnFlags.WidthStretch, 3);
                ImGui.TableHeadersRow();
                foreach (var row in achievementFailureRows)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.Id.ToString(state.Text.Culture));
                    ImGui.TableNextColumn();
                    Theme.Wrapped(row.Name);
                    ImGui.TableNextColumn();
                    Theme.Wrapped(T(row.Reason), color: Theme.Error);
                }
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        finally
        {
            ImGui.EndPopup();
        }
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
                if (achievementHideUnavailableAndLegacy
                    && (key == "achievement.kind" && state.IsAchievementKindExcluded(group.Id)
                        || key == "achievement.category" && state.IsAchievementCategoryExcluded(group.Id)))
                    continue;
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

    private void DrawAchievementExportButtons()
    {
        ImGui.BeginDisabled(achievementUiDirty || !state.CanExportAchievements);
        try
        {
            DrawPair("achievement.copyCsv", "achievement.copyJson", false);
            DrawPair("achievement.exportCsv", "achievement.exportJson", true);
        }
        finally
        {
            ImGui.EndDisabled();
        }

        void DrawPair(string csvKey, string jsonKey, bool saveFile)
        {
            var json = T(jsonKey);
            ActionFlow.Next(T(csvKey), ImGui.CalcTextSize(json).X + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X);
            if (Button(csvKey, csvKey))
                ExportAchievementResults(true, saveFile);
            ActionFlow.Next(json);
            if (Button(jsonKey, jsonKey))
                ExportAchievementResults(false, saveFile);
        }
    }

    private void ExportAchievementResults(bool csv, bool saveFile)
    {
        achievementFeedback = null;
        if (saveFile)
        {
            state.RequestAchievementFile(csv);
            return;
        }
        try
        {
            if (state.ExportAchievements(csv) is not { } text)
                return;
            ImGui.SetClipboardText(text);
            achievementFeedback = (csv ? "achievement.copy.csvDone" : "achievement.copy.jsonDone", null);
        }
        catch (Exception error)
        {
            Report("achievements.copy", error);
            achievementFeedback = ("achievement.copy.failed", null);
        }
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
        ActionFlow.Next(T("achievement.copyLocator"));
        if (Button("achievement.copyLocator", "achievement.locator.copy"))
        {
            ImGui.SetClipboardText(row.Kind.Name + " / " + row.Category.Name + " / " + row.Name);
            achievementFeedback = ("achievement.copy.locatorDone", null);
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
        var requestStatus = state.AchievementRequestStatusFor(row.Id);
        var statusText = T(requestStatus);
        ActionFlow.Next(statusText);
        Theme.Wrapped(statusText, color: state.AchievementCounterBatchFailures.ContainsKey(row.Id) ? Theme.Error
            : requestStatus == "achievement.progress.received" ? Theme.Success : Theme.Muted);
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
