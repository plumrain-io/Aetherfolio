using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private ref bool itemBatchMode => ref state.ItemPage.BatchMode;
    private HashSet<ItemKey> batchItems => state.ItemPage.Checked;
    private HashSet<Guid> batchTags => state.ItemPage.BatchTags;
    private ref int batchTagAction => ref state.ItemPage.BatchTagAction;
    private ref int batchProtectionAction => ref state.ItemPage.BatchProtectionAction;

    private void ResetItemBatchUi()
    {
        itemBatchMode = false;
        batchItems.Clear();
        batchTags.Clear();
        batchTagAction = batchProtectionAction = 0;
        state.CancelItemBatch();
    }

    private void DrawItemBatchToolbar()
    {
        if (Button(itemBatchMode ? "batch.close" : "batch.open", "items.batch.toggle"))
        {
            if (itemBatchMode)
                ResetItemBatchUi();
            else
            {
                itemBatchMode = true;
                showSlotView = false;
            }
        }
        if (!itemBatchMode)
            return;
        var candidates = VisibleBatchCandidates();
        ActionFlow.Next(T("batch.selectPage"));
        ImGui.BeginDisabled(state.ItemsBusy || state.ItemBrowseFailed || state.ItemBatchPreview is not null);
        try
        {
            if (Button("batch.selectPage", "items.batch.selectPage"))
                candidates.SelectAll(batchItems);
            ActionFlow.Next(T("batch.clear"));
            if (Button("batch.clear", "items.batch.clear"))
                candidates.Clear(batchItems);
        }
        finally
        {
            ImGui.EndDisabled();
        }
        var count = candidates.Items.Count(x => batchItems.Contains(x.Key));
        var selectedLabel = T("batch.selected", new
        {
            count,
            hidden = batchItems.Count - count
        });
        ActionFlow.Next(selectedLabel);
        ImGui.TextUnformatted(selectedLabel);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("batch.scopeHint"));
        ActionFlow.Next(T("retainer.withdraw.list.addSelected"));
        ImGui.BeginDisabled(!state.CanEditRetainerWithdrawalList || count == 0 || state.ItemsBusy || state.ItemBrowseFailed);
        try
        {
            if (Button("retainer.withdraw.list.addSelected", "items.batch.withdrawal"))
                state.NoticeKey = state.SaveRetainerWithdrawalItems(candidates.GetSelected(batchItems).Select(x => new RetainerWithdrawalItem(x.ItemId, 1, x.IsHQ)), merge: true)
                    ? "retainer.withdraw.list.added" : state.RetainerWithdrawalListError ?? "retainer.withdraw.list.unavailable";
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }

    private DataPickerSelection<ItemKey, ItemBatchCandidate> VisibleBatchCandidates()
    {
        var catalog = state.BrowseScope == ItemBrowseScope.Catalog;
        var rows = state.ItemResults.Rows;
        ItemTableColumns(rows, catalog);
        var visible = ApplyItemTable(rows, catalog);
        var components = ItemComponents;
        if (!ReferenceEquals(components.CandidateRows, visible))
        {
            components.CandidateRows = visible;
            components.Candidates = new(PersonalItemBatch.Candidates(visible), x => x.Key);
        }
        return components.Candidates!;
    }

    private void DrawItemBatchCheck(ItemBrowseRow row)
    {
        ImGui.BeginDisabled(state.ItemBatchPreview is not null);
        try
        {
            var candidates = PersonalItemBatch.Candidates([row]);
            foreach (var candidate in candidates)
            {
                if (candidate != candidates[0])
                    ImGui.SameLine();
                var selected = batchItems.Contains(candidate.Key);
                if (ImGui.Checkbox((candidate.Key.IsHQ ? "HQ" : "NQ") + "###batch." + candidate.Key.IsHQ, ref selected))
                {
                    if (selected)
                        batchItems.Add(candidate.Key);
                    else
                        batchItems.Remove(candidate.Key);
                }
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }

    private void DrawItemBatchPanel(float height)
    {
        Child("items.batch.panel", new(0, height), false, () =>
        {
            if (state.ItemBatchPreview is { } preview)
            {
                Theme.Wrapped(T("batch.previewCount", new
                {
                    count = preview.Rows.Count,
                    changed = preview.ChangedCount
                }));
                if (!state.ItemBatchIsCurrent)
                    Theme.Wrapped(T("batch.expired"), color: Theme.Warning);
                ImGui.BeginDisabled(!state.CanEditItemBatch || !state.ItemBatchIsCurrent || preview.ChangedCount == 0);
                try
                {
                    if (Button("batch.save", "items.batch.save", true) && state.SaveItemBatch())
                        batchItems.ExceptWith(preview.Rows.Select(x => x.Item.Key));
                }
                finally
                {
                    ImGui.EndDisabled();
                }
                ActionFlow.Next(T("batch.edit"));
                if (Button("batch.edit", "items.batch.edit"))
                    state.CancelItemBatch();
                foreach (var row in preview.Rows)
                {
                    ImGui.Separator();
                    Theme.Wrapped(row.Item.Name + (row.Item.Key.IsHQ ? " · HQ" : " · NQ"));
                    Theme.Wrapped(T("batch.tagChange", new
                    {
                        before = BatchTagNames(row.BeforeTags),
                        after = BatchTagNames(row.AfterTags)
                    }), true);
                    Theme.Wrapped(T("batch.protectionChange", new
                    {
                        before = T(row.BeforeProtected ? "common.yes" : "common.no"),
                        after = T(row.AfterProtected ? "common.yes" : "common.no")
                    }), true);
                    if (!row.Changed)
                        ImGui.TextDisabled(T("batch.unchanged"));
                }
                return;
            }
            Theme.Wrapped(T("batch.title"));
            ChoiceFilter("batch.tags", "items.batch.tags", ["batch.keep", "batch.addTags", "batch.removeTags"], ref batchTagAction);
            if (batchTagAction != 0)
            {
                batchTags.IntersectWith(state.Personal.TagDefinitions.Select(x => x.Id));
                if (state.Personal.TagDefinitions.Count == 0)
                    Theme.Wrapped(T("tags.empty"), true);
                else
                    Child("items.batch.tags.list", new(0, Math.Min(Theme.Space(150), ImGui.GetTextLineHeightWithSpacing() * 5)), true, () =>
                {
                    foreach (var tag in state.Personal.TagDefinitions)
                    {
                        var selected = batchTags.Contains(tag.Id);
                        if (TextChoice.Checkbox("tag." + tag.Id.ToString("N"), tag.Name, ref selected))
                        {
                            if (selected)
                                batchTags.Add(tag.Id);
                            else
                                batchTags.Remove(tag.Id);
                        }
                    }
                });
            }
            ChoiceFilter("batch.protection", "items.batch.protection", ["batch.keep", "batch.protect", "batch.unprotect"], ref batchProtectionAction);
            if (!state.CanEditItemBatch)
                Theme.Wrapped(T("batch.unavailable"), color: Theme.Warning);
            var changes = batchProtectionAction != 0 || batchTagAction != 0 && batchTags.Count > 0;
            var candidates = VisibleBatchCandidates();
            ImGui.BeginDisabled(!state.CanEditItemBatch || state.ItemsBusy || !candidates.Items.Any(x => batchItems.Contains(x.Key)) || !changes);
            try
            {
                if (Button("batch.preview", "items.batch.preview", true))
                    state.PreviewItemBatch(candidates.GetSelected(batchItems), (BatchTagAction)batchTagAction, batchTags, (BatchProtectionAction)batchProtectionAction);
            }
            finally
            {
                ImGui.EndDisabled();
            }
            Theme.Wrapped(T("batch.scopeHint"), true);
        });
    }
    private string BatchTagNames(IReadOnlyList<string> tags) => tags.Count == 0 ? T("batch.none") : string.Join(" · ", tags);
}
