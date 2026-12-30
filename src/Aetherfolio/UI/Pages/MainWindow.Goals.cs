using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private RecipeBrowserViewModel recipePage => state.RecipePage;
    private IReadOnlyList<StorageContainer>? recipeRetainerStorage;
    private Dictionary<uint, long> recipeRetainerCounts = [];
    private JobFilterSelection recipeJobFilter = JobFilterSelection.Create(JobFilterScope.Crafting, []);
    private IReadOnlyList<RecipeBrowserRow>? selectionSummaryRows;
    private long selectionSummaryRevision = -1;
    private int selectableRecipeCount, selectedSelectableRecipeCount, selectedFilteredRecipeCount;
    private readonly IntegerRangeDraft recipeLevels = new();
    private readonly RecipeNotebookPicker recipeNotebooks = new();
    private readonly LocalTableState recipeTable;
    private readonly ItemNameGesture recipeNameGesture = new();
    private bool recipeListNarrow;
    private bool recipeRestoreScroll = true;
    private long recipeNameMeasureRevision = -1;
    private float recipeNameMeasureFontSize = -1;
    private long recipeNameAutoRevision = -1;
    private float recipeNameAutoFontSize = -1;
    private float recipeNameMeasuredWidth;
    private float recipeNameAutoWidth = -1;
    private bool recipeNameWidthManual;
    private bool recipeNameSizingInitialized;

    private void DrawGoalsPage()
    {
        state.EnsureRecipeCatalog();
        var busy = state.IsLoadingCatalog || state.RecipeProgressInProgress || state.RecipeBrowseBusy;
        var progressText = state.RecipeProgressInProgress
            ? T("goals.progressReading", new
            {
                count = state.RecipeProgressProcessed,
                total = state.Game.Recipes.Count
            })
            : state.RecipeProgressFailed ? T("goals.progressUnavailable")
            : state.RecipeProgressPending ? T("goals.progressWaiting")
            : busy ? T("common.loading") : T(state.RecipeProgressReady ? "goals.progressReady" : "goals.progressUnknown");
        var progressHint = T("goals.scope") + "\n" + progressText;
        if (state.RecipeProgressFailed)
            progressHint += "\n" + T("goals.progressUnavailable");
        else if (!state.RecipeProgressReady)
            progressHint += "\n" + T("goals.progressPending");
        Theme.StatusLine(progressText, progressHint, state.RecipeProgressFailed ? Theme.Warning : Theme.Accent, busy);
        if (state.Game.Recipes.Count == 0)
        {
            ImGui.Spacing();
            Theme.Wrapped(T(state.RecipeCatalogFailed ? "goals.catalogFailed" : "goals.empty"), true);
            return;
        }
        if (!recipePage.Initialized || recipePage.CatalogRevision != state.Game.RecipeCatalogRevision)
        {
            recipePage.Initialized = true;
            recipePage.CatalogRevision = state.Game.RecipeCatalogRevision;
            recipeNotebooks.SetSections(state.Game.Recipes.Select(x => x.SpecialSection));
            recipeJobFilter = JobFilterSelection.Create(JobFilterScope.Crafting,
                state.Game.Recipes.GroupBy(x => x.CraftType).OrderBy(x => x.Key).Select(x => new JobFilterChoice(x.Key, x.Key + 8)));
            if (!recipePage.JobsInitialized)
            {
                recipeJobFilter.SelectAll(recipePage.CraftTypes);
                recipePage.JobsInitialized = true;
            }
            recipePage.Dirty = true;
            recipePage.Due = DateTimeOffset.MinValue;
        }
        if (recipePage.OutputFilterRevision != state.RecipeOutputFilterRevision)
        {
            recipePage.OutputFilterRevision = state.RecipeOutputFilterRevision;
            if (state.RecipeOutputFilterItemId is not null)
                ApplyRecipeOutputSearchRequest();
            recipePage.Dirty = true;
            recipePage.Due = DateTimeOffset.MinValue;
            recipePage.SelectedId = 0;
            recipePage.SuspendedId = null;
            state.SelectRecipeView(null);
        }
        // 完成状态由Workspace保留当前结果后异步重查；不将回读变化当成用户改筛选，避免清空列表和详情选择。
        if (recipeOutputTypes.DrawCompact("recipe.outputTypes", T("goals.outputType"), state.RecipeOutputCategories,
            ref recipePage.OutputType, key => T(key)))
        {
            recipePage.Dirty = true;
            recipePage.Due = DateTimeOffset.UtcNow.AddMilliseconds(180);
        }
        DrawRecipeFilters();
        if (recipePage.Dirty && DateTimeOffset.UtcNow >= recipePage.Due)
        {
            recipePage.Dirty = false;
            state.BrowseRecipes(BuildRecipeQuery());
            state.CaptureRecipeView(CurrentRecipeView());
            state.Trace.Event("ui.goals.filter.apply", $"jobFilters={recipePage.CraftTypes.Count};regex={recipePage.Regex};progress={(RecipeProgressFilter)recipePage.Progress};kind={recipePage.Kind};minLevel={recipePage.MinimumLevel};maxLevel={recipePage.MaximumLevel}");
        }
        ReconcileRecipeSelection();
        var message = RecipeWorkspaceMessage();
        var summary = state.RecipeQueryError;
        var summaryText = summary is not null ? T(summary) : message
            ?? T("ui.goals.visible", new
            {
                count = state.RecipeResults.Total
            });
        if (summary is null && message is null && state.RecipeBrowseBusy)
            summaryText = T("goals.filterUpdating");
        else if (summary is null && message is null && state.RecipeResults.Total > 0)
            summaryText += " · " + RecipeProgressResultSummary(state.RecipeQuery, state.RecipeResults.Rows);
        var isPhoneticQuery = ItemNameSearchName.IsPhoneticQuery(recipePage.Text);
        var phoneticIndexPending = isPhoneticQuery && !state.ItemNamesReady;
        if (summary is null && phoneticIndexPending)
            summaryText = T(state.ItemNamesFailed ? "goals.phoneticUnavailable" : "goals.phoneticPreparing");
        if (!string.IsNullOrWhiteSpace(recipePage.IngredientText) && summary is null)
            summaryText += " · " + T("goals.ingredientFilterCount", new
            {
                count = RecipeTableRows().Count,
                total = state.RecipeResults.Total
            });
        Theme.StatusLine(summaryText, summaryText, summary is null && !phoneticIndexPending ? Theme.Muted : Theme.Warning, showIndicator: false);
        DrawRecipeSelectionBar();
        DrawRecipeWorkspace(message);
    }

    private void DrawRecipeFilters()
    {
        var queryChanged = false;
        if (state.RecipeOutputFilterItemId is { } outputId)
        {
            var outputName = state.Game.FindItem(outputId)?.Name ?? T("common.unknown");
            ImGui.AlignTextToFramePadding();
            Theme.Pill(T("goals.outputTarget", new
            {
                item = outputName
            }), Theme.Accent);
            ActionFlow.Next(T("goals.outputTarget.clear"));
            if (Button("goals.outputTarget.clear", "goals.outputTarget.clear"))
            {
                state.ClearRecipeOutputFilter();
                recipePage.Dirty = true;
                recipePage.Due = DateTimeOffset.UtcNow.AddMilliseconds(180);
            }
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("goals.outputTarget.hint"));
        }
        if (ImGui.BeginTable("goals.queryFields", ImGui.GetContentRegionAvail().X >= Theme.Space(720) ? 2 : 1,
            ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(T("goals.search"));
                ImGui.SetNextItemWidth(-1);
                queryChanged |= TextInput.WithHint("###goals.query", T("goals.search"), ref recipePage.Text, UserInputLimits.SearchExpression);
                if (ImGui.IsItemHovered())
                    Theme.Tooltip(T("goals.regexHint"));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(T("goals.ingredientFilter"));
                ImGui.SetNextItemWidth(-1);
                var ingredientQuery = recipePage.IngredientText;
                if (TextInput.WithHint("###goals.ingredientFilter", T("goals.ingredientFilterPlaceholder"), ref ingredientQuery, UserInputLimits.ItemNameQuery))
                {
                    SetRecipeIngredientFilter(ingredientQuery);
                    recipeNameGesture.CancelSelection();
                }
                if (ImGui.IsItemHovered())
                    Theme.Tooltip(T("goals.ingredientFilterHint"));
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        queryChanged |= ImGui.Checkbox(Label("search.regex", "goals.regex"), ref recipePage.Regex);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("goals.regexHint"));
        queryChanged |= DrawCraftTypeFilter();
        if (ImGui.BeginTable("goals.filters.primary", ImGui.GetContentRegionAvail().X >= Theme.Space(840) ? 4 : 2,
            ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                ImGui.TableNextColumn();
                var progress = recipePage.Progress;
                queryChanged |= ChoiceFilter("goals.progress", "goals.progress.filter",
                    ["goals.progress.all", "goals.progress.uncrafted", "goals.progress.craftable", "goals.progress.complete", "goals.progress.locked", "goals.progress.unknown"], ref progress);
                recipePage.Progress = Math.Clamp(progress, 0, (int)RecipeProgressFilter.Unknown);
                if ((RecipeProgressFilter)recipePage.Progress == RecipeProgressFilter.Unknown)
                {
                    Theme.Wrapped(T("goals.unknownExplicitFilter"), true);
                    if (ImGui.IsItemHovered())
                        Theme.Tooltip(T("goals.unknownHint"));
                }
                else if ((RecipeProgressFilter)recipePage.Progress is RecipeProgressFilter.Complete or RecipeProgressFilter.Locked)
                {
                    ImGui.TextDisabled(T("goals.knownStatusOnly"));
                }
                else
                {
                    queryChanged |= ImGui.Checkbox(Label("goals.includeUnknown", "goals.unknown"), ref recipePage.IncludeUnknown);
                    if (ImGui.IsItemHovered())
                        Theme.Tooltip(T("goals.unknownHint"));
                }
                ImGui.TableNextColumn();
                queryChanged |= DrawRecipeLevelRange();
                ImGui.TableNextColumn();
                queryChanged |= recipeNotebooks.Draw(state.Text, ref recipePage.Notebook, ref recipePage.SpecialSection);
                ImGui.TableNextColumn();
                var sort = recipePage.Sort;
                queryChanged |= ChoiceFilter("goals.sort", "goals.sort.filter",
                    ["goals.sort.recipeLevel", "goals.sort.itemLevel", "goals.sort.name", "goals.sort.progress"], ref sort);
                recipePage.Sort = Math.Clamp(sort, 0, 3);
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        if (ImGui.CollapsingHeader(Label("goals.moreFilters", "goals.filters.more")))
        {
            var kind = recipePage.Kind;
            queryChanged |= ChoiceFilter("goals.traits", "goals.kind.filter",
                ["goals.kind.all", "recipe.kind.standard", "recipe.kind.collectable", "recipe.kind.master", "recipe.kind.expert", "recipe.kind.quest", "recipe.kind.secondary", "recipe.kind.other"], ref kind);
            recipePage.Kind = Math.Clamp(kind, 0, 7);
            var tags = state.Personal.TagDefinitions.Select(x => x.Name).ToArray();
            if (!tags.Contains(recipePage.Tag, StringComparer.OrdinalIgnoreCase))
                recipePage.Tag = "";
            queryChanged |= StringFilter("tags.filter", "goals.outputTag", tags, ref recipePage.Tag);
        }
        if (queryChanged)
        {
            recipeNameGesture.CancelSelection();
            recipePage.SelectedId = 0;
            recipePage.SuspendedId = null;
            state.SelectRecipeView(null);
            recipePage.Dirty = true;
            recipePage.Due = DateTimeOffset.UtcNow.AddMilliseconds(180);
        }
    }

    private bool DrawRecipeLevelRange()
        => IntegerRangeInput.Draw("goals.level.inputs", T("goals.levelRange"), T("filter.range.minimum"),
            T("filter.range.maximum"), recipeLevels, ref recipePage.MinimumLevel, ref recipePage.MaximumLevel, 1, 100);

    private bool DrawCraftTypeFilter()
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(T("goals.job"));
        return jobFilters.Draw("goals.jobs", recipeJobFilter, recipePage.CraftTypes, state.Text);
    }

    private void RefreshRecipeSelectionSummary()
    {
        if (ReferenceEquals(selectionSummaryRows, state.RecipeResults.Rows) && selectionSummaryRevision == state.RecipeSelectionRevision)
            return;
        selectionSummaryRows = state.RecipeResults.Rows;
        selectionSummaryRevision = state.RecipeSelectionRevision;
        selectableRecipeCount = selectedSelectableRecipeCount = selectedFilteredRecipeCount = 0;
        foreach (var row in selectionSummaryRows)
        {
            if (state.SelectedRecipes.Contains(row.RecipeId))
                selectedFilteredRecipeCount++;
            if (!RecipeTargetSelection.CanSelect(row))
                continue;
            selectableRecipeCount++;
            if (state.SelectedRecipes.Contains(row.RecipeId))
                selectedSelectableRecipeCount++;
        }
    }

    private void DrawRecipeSelectionBar()
    {
        var rows = state.RecipeResults.Rows;
        var selectedCount = state.SelectedCraftingRecipes.Count;
        DrawCraftingListSelector("goals.craftingList");
        ActionFlow.Next(T("craftingList.selectFiltered"));
        ImGui.BeginDisabled(rows.Count == 0);
        try
        {
            if (Button("craftingList.selectFiltered", "craftingList.selectFiltered"))
                state.SetCraftingRecipeSelection(rows.Select(x => x.RecipeId), true);
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ActionFlow.Next(T("craftingList.addSelected"));
        ImGui.BeginDisabled(selectedCount == 0 || state.ActiveCraftingList is null);
        try
        {
            if (Button("craftingList.addSelected", "goals.addCraftingList"))
            {
                if (state.AddCraftingRecipes(state.SelectedCraftingRecipes))
                {
                    state.ClearCraftingRecipeSelection();
                    state.Navigate(WorkspacePage.CraftingList);
                }
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ActionFlow.Next(T("craftingList.clearSelection"));
        ImGui.BeginDisabled(selectedCount == 0);
        try
        {
            if (Button("craftingList.clearSelection", "craftingList.clearSelection"))
                state.ClearCraftingRecipeSelection();
        }
        finally
        {
            ImGui.EndDisabled();
        }
        var selectedLabel = T("craftingList.selected", new
        {
            count = selectedCount
        });
        ActionFlow.Next(selectedLabel, Theme.Space(18));
        Theme.Pill(selectedLabel, Theme.Accent);
    }

    private RecipeBrowserQuery BuildRecipeQuery()
        => CurrentRecipeView().ToQuery(state.Personal);

    private string RecipeProgressResultSummary(RecipeBrowserQuery query, IReadOnlyList<RecipeBrowserRow> rows)
    {
        var filter = query.Progress;
        var unknownCount = rows.Count(x => x.Progress == GoalProgress.Unknown);
        if (filter == RecipeProgressFilter.Unknown)
            return T("goals.resultStatus.unknownOnly", new
            {
                count = unknownCount
            });
        if (filter == RecipeProgressFilter.Any)
            return query.IncludeUnknown
                ? T("goals.resultStatus.all", new
                {
                    count = unknownCount
                })
                : T("goals.resultStatus.allKnown");
        return RecipeBrowser.IncludesUnknown(query)
            ? T("goals.resultStatus.withUnknown", new
            {
                filter = T("goals.progress." + filter.ToString().ToLowerInvariant()),
                count = unknownCount
            })
            : T("goals.resultStatus.filter", new
            {
                filter = T("goals.progress." + filter.ToString().ToLowerInvariant())
            });
    }

    private void ApplyRecipeOutputSearchRequest()
    {
        // 关联检索是一个明确目标动作：清除会把结果变空的文本/标签/类型条件，显示全部进度状态。
        recipePage.Text = "";
        SetRecipeIngredientFilter("");
        recipePage.Tag = "";
        recipePage.Regex = true;
        recipePage.Progress = (int)RecipeProgressFilter.Any;
        recipePage.IncludeUnknown = true;
        recipePage.Notebook = (int)RecipeNotebookFilter.All;
        recipePage.SpecialSection = null;
        recipePage.Kind = 0;
        recipePage.Sort = 0;
        recipePage.MinimumLevel = 1;
        recipePage.MaximumLevel = 100;
        recipePage.OutputType = new();
        recipePage.CraftTypes.Clear();
        if (recipePage.JobsInitialized)
            recipeJobFilter.SelectAll(recipePage.CraftTypes);
    }

    private string? RecipeWorkspaceMessage()
    {
        if (state.RecipeQueryError is { } error)
            return T(error);
        if (recipePage.Dirty || state.RecipeBrowseBusy)
            return T("goals.filterUpdating");
        return state.RecipeResults.Total == 0 ? T("ui.goals.noCandidates") : null;
    }

    private void DrawRecipeWorkspace(string? message)
    {
        var width = ImGui.GetContentRegionAvail().X;
        recipeListNarrow = width < Theme.Space(1050);
        if (message is not null || ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            || ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            recipeNameGesture.CancelSelection();
        }
        var hasSelection = recipePage.SelectedId != 0;
        var height = Math.Max(1, ImGui.GetContentRegionAvail().Y);
        var sideBySide = recipeDetailSideBySide = message is null && hasSelection && width >= Theme.Space(1050);
        if (!ImGui.BeginTable("goals.recipe.workspace", sideBySide ? 2 : 1,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable))
            return;
        try
        {
            if (sideBySide)
            {
                ImGui.TableSetupColumn("###goals.list", ImGuiTableColumnFlags.WidthStretch, 1.25f);
                ImGui.TableSetupColumn("###goals.detail", ImGuiTableColumnFlags.WidthStretch, 1);
            }
            else
                ImGui.TableSetupColumn("###goals.detail", ImGuiTableColumnFlags.WidthStretch, 1);
            if (message is not null)
            {
                ImGui.TableNextColumn();
                Child("goals.recipe.pending", new(0, height), true, () => Theme.Wrapped(message, true));
                return;
            }
            if (!hasSelection || sideBySide)
            {
                ImGui.TableNextColumn();
                Child("goals.recipe.list", new(0, height), true, DrawRecipeList);
            }
            if (hasSelection)
            {
                ImGui.TableNextColumn();
                Child("goals.recipe.detail", new(0, height), true, DrawSelectedRecipeDetail);
            }
        }
        finally
        {
            ImGui.EndTable();
        }
        var pendingRecipe = recipeNameGesture.TakeSelection();
        if (pendingRecipe != 0 && RecipeTableRows().Any(x => x.RecipeId == pendingRecipe))
        {
            SelectRecipeDetail(pendingRecipe);
        }
    }

    private void DrawRecipeList()
    {
        var allRows = state.RecipeResults.Rows;
        var rows = RecipeTableRows();
        if (allRows.Count == 0)
        {
            Theme.Wrapped(T("browse.localFilterEmpty"), true);
            return;
        }
        var recipeTableFlags = (AdaptiveTable.Flags & ~ImGuiTableFlags.SizingFixedFit) | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("goals.recipes.table", 6,
            recipeTableFlags, new(0, -1), Math.Max(ImGui.GetContentRegionAvail().X, Theme.Space(690))))
            return;
        try
        {
            var restoringScroll = recipeRestoreScroll;
            if (restoringScroll)
                ImGui.SetScrollY(recipePage.ScrollY);
            recipeRestoreScroll = false;
            var columns = RecipeTableColumns(rows);
            var recipeColumnWidthBeforeSetup = AdaptiveTable.ColumnWidthRequest(1);
            if (recipeNameAutoWidth >= 0 && Math.Abs(recipeColumnWidthBeforeSetup - recipeNameAutoWidth) > 1f)
                recipeNameWidthManual = true;
            if (AdaptiveTable.WasUserResized(2))
                recipeNameWidthManual = true;
            foreach (var column in columns)
            {
                // 选择列使用自定义 checkbox 表头；不要让隐藏的“选择”文案参与最小宽度计算。
                var setupLabel = column.Key == "select" ? string.Empty : column.Header;
                AdaptiveTable.SetupColumn(setupLabel, column.UserId,
                    column.Width, column.Key == "recipe" ? Theme.Space(180) : column.Width,
                    flags: column.Flags | (column.Key is "recipe" or "select" ? ImGuiTableColumnFlags.NoReorder : ImGuiTableColumnFlags.None),
                    // 自动测量只决定默认宽度；用户拖宽不受自动测量上限影响。
                    stretchWeight: column.Key == "state" ? 1f : null);
            }
            var recipeColumnWidth = AdaptiveTable.ColumnWidthRequest(1);
            var recipeWidthChanged = recipeProjection.Revision != recipeNameAutoRevision
                || Math.Abs(ImGui.GetFontSize() - recipeNameAutoFontSize) > .01f;
            if (!recipeNameSizingInitialized)
            {
                // 旧版本把名称列固定为 220；把这个旧默认值迁移到当前结果的合理宽度，
                // 但保留用户明确拖拽过的其它宽度。
                var oldDefault = Theme.Space(220);
                if (Math.Abs(recipeColumnWidth - oldDefault) > 1f
                    && Math.Abs(recipeColumnWidth - columns[1].Width) > 1f)
                    recipeNameWidthManual = true;
                recipeNameSizingInitialized = true;
            }
            if (recipeWidthChanged && !recipeNameWidthManual
                && (recipeNameAutoWidth < 0 || Math.Abs(recipeColumnWidthBeforeSetup - recipeNameAutoWidth) <= 1f))
            {
                AdaptiveTable.SetColumnWidth(1, columns[1].Width);
                recipeColumnWidth = columns[1].Width;
            }
            recipeNameAutoWidth = recipeColumnWidth;
            recipeNameAutoRevision = recipeProjection.Revision;
            recipeNameAutoFontSize = ImGui.GetFontSize();
            // 只冻结表头和筛选行；横向滚动时复选框、配方名及其他数据列必须保持同一坐标系，
            // 否则列边界会落在冻结分隔线上，既影响拖拽缩放，也会让相邻职业列看起来被挤占。
            AdaptiveTable.FreezeIdentity(0, 2, ImGui.GetContentRegionAvail().X);
            var layout = new TableRowLayout(Theme.Space(24));
            var tableRevision = recipeTable.Revision;
            recipeTable.DrawHeaders(columns.ToDictionary(x => x.UserId, x => x.Key), () =>
            {
                ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
                ImGui.TableNextColumn();
                var allSelected = rows.Count > 0 && rows.All(x => state.SelectedCraftingRecipes.Contains(x.RecipeId));
                if (layout.FirstColumnCheckbox("###goals.selectFiltered", ref allSelected))
                    state.SetCraftingRecipeSelection(rows.Select(x => x.RecipeId), allSelected);
                if (ImGui.IsItemHovered())
                    Theme.Tooltip(T("craftingList.selectFilteredHint"));
                for (var column = 1; column < columns.Count; column++)
                {
                    if (!ImGui.TableNextColumn())
                        continue;
                    layout.AlignText();
                    ImGui.TableHeader(columns[column].Header);
                    if (columns[column].Key == "level" && ImGui.IsItemHovered())
                        Theme.Tooltip(T("goals.recipeLevelsHint"));
                }
            });
            LocalTableUi.DrawFilterRow(recipeTable,
                columns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable)).ToArray());
            if (recipeTable.Revision != tableRevision)
            {
                recipeNameGesture.CancelSelection();
            }
            rows = RecipeTableRows();
            ReconcileRecipeSelection();
            if (rows.Count == 0)
                LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(rows.Count, layout.Height);
                while (clipper.Step())
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                        DrawRecipeBrowserRow(rows[i], layout);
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
            if (!restoringScroll)
                recipePage.ScrollY = ImGui.GetScrollY();
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private IReadOnlyList<RecipeTableColumn> RecipeTableColumns(IReadOnlyList<RecipeBrowserRow> rows) =>
    [
        new("select", 1, string.Empty, ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort,
            Theme.Space(34), false),
        new("recipe", 2, T("ui.table.recipe"), ImGuiTableColumnFlags.WidthFixed,
            RecipeNameColumnWidth(rows), true),
        new("job", 3, T("goals.jobShort"), ImGuiTableColumnFlags.WidthFixed,
            Theme.Space(58), true),
        new("notebook", 4, T("goals.notebookColumn"), ImGuiTableColumnFlags.WidthFixed,
            Theme.Space(112), true),
        // 只在表头展示短标题，完整含义由悬停提示解释，避免长文案把数值列撑大。
        new("level", 5, T("goals.recipeLevelsShort"), ImGuiTableColumnFlags.WidthFixed,
            Theme.Space(90), true),
        new("state", 6, T("ui.table.state"), ImGuiTableColumnFlags.WidthFixed,
            Theme.Space(66), true),
    ];

    private float RecipeNameColumnWidth(IReadOnlyList<RecipeBrowserRow> rows)
    {
        var fontSize = ImGui.GetFontSize();
        if (recipeNameMeasureRevision == recipeProjection.Revision
            && Math.Abs(recipeNameMeasureFontSize - fontSize) <= .01f)
            return recipeNameMeasuredWidth;

        var widestName = 0f;
        foreach (var row in rows)
            widestName = Math.Max(widestName, ImGui.CalcTextSize(row.Name).X);

        // 名称列预算包括图标、图标与文字间距、单元格内边距和少量呼吸空间；
        // 只在可读范围内增长，超出的宽度统一交给最后的状态列。
        var contentBudget = Theme.Space(20 + 8 + 14 + 18);
        recipeNameMeasuredWidth = Math.Clamp(widestName + contentBudget,
            Theme.Space(180), Theme.Space(340));
        recipeNameMeasureRevision = recipeProjection.Revision;
        recipeNameMeasureFontSize = fontSize;
        return recipeNameMeasuredWidth;
    }

    private sealed record RecipeTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Width, bool Filterable);

    private void DrawRecipeBrowserRow(RecipeBrowserRow row, TableRowLayout layout)
    {
        ImGui.PushID((int)row.RecipeId);
        try
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.None, layout.Height);
            ImGui.TableSetColumnIndex(1);
            var recipe = state.Game.FindRecipe(row.RecipeId);
            var output = recipe?.Output ?? state.Game.FindItem(row.Output.ItemId);
            var nameTarget = DrawRecipeCellSelection(row, "name", layout.ContentHeight);
            // 菜单绑定实际命中控件，不能等覆盖文字替换 LastItem 后再绑定。
            if (output is not null)
                DrawItemContextMenu(output, new ItemKey(output.Id, false), includeInspect: true, recipeId: row.RecipeId);
            DrawTableItemIcon(output?.IconId ?? 0, layout);
            ImGui.TextUnformatted(row.Name);
            if (nameTarget.IsActive)
                ItemTooltip.Show(state, textures, output, row.Name, target: nameTarget);
            ImGui.TableNextColumn();
            var jobTarget = DrawRecipeCellSelection(row, "job", layout.ContentHeight);
            layout.AlignText();
            ImGui.TextUnformatted(JobFilterSelection.CraftLabel(state.Text, row.CraftType, row.CraftName));
            if (jobTarget.IsActive)
                Theme.Tooltip(JobFilterSelection.CraftLabel(state.Text, row.CraftType, row.CraftName, compact: false), target: jobTarget);
            ImGui.TableNextColumn();
            DrawRecipeCellSelection(row, "notebook", layout.ContentHeight);
            layout.AlignText();
            ImGui.TextUnformatted(RecipeNotebookLabel.Display(state.Text, row.NotebookCategory, row.NotebookName));
            ImGui.TableNextColumn();
            DrawRecipeCellSelection(row, "level", layout.ContentHeight);
            layout.AlignText();
            DrawAlignedNumber(row.RecipeLevel.ToString(state.Text.Culture) + " / "
                + (row.ItemLevel?.ToString(state.Text.Culture) ?? T("common.unknown")));
            ImGui.TableNextColumn();
            var stateTarget = DrawRecipeCellSelection(row, "state", layout.ContentHeight);
            layout.AlignText();
            ImGui.TextColored(row.Progress switch
            {
                GoalProgress.Incomplete => Theme.Accent,
                GoalProgress.Complete => Theme.Success,
                GoalProgress.Locked => Theme.Warning,
                _ => Theme.Muted
            },
                RecipeProgressLabel.Display(state.Text, row.Progress, row.NotebookCategory));
            if (RecipeProgressLabel.Hint(state.Text, row.Progress, row.NotebookCategory) is { } hint)
                Theme.Tooltip(hint, target: stateTarget);

            // 复选框会将 FramePadding.Y 传给后续单元格的 Selectable，撑高实际行距。
            // 最后提交控件，保持视觉列顺序不变、每行高度与 clipper 一致。
            if (ImGui.TableSetColumnIndex(0))
            {
                var selected = state.SelectedCraftingRecipes.Contains(row.RecipeId);
                if (layout.FirstColumnCheckbox("###goals.selected", ref selected))
                    state.SetCraftingRecipeSelection([row.RecipeId], selected);
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private Theme.TooltipTarget DrawRecipeCellSelection(RecipeBrowserRow row, string cell, float contentHeight)
    {
        var position = ImGui.GetCursorPos();
        var clicked = ImGui.Selectable("###recipe.row." + cell,
            recipePage.SelectedId == row.RecipeId || recipeNameGesture.PendingSelectionId == row.RecipeId,
            ImGuiSelectableFlags.AllowDoubleClick,
            new(0, contentHeight));
        var tooltipTarget = Theme.CaptureTooltipTarget();
        var labelStart = ImGui.GetItemRectMin().X + Theme.Space(20) + ImGui.GetStyle().ItemSpacing.X;
        var copied = cell == "name" && ItemNameInteraction.Draw(state, row.Name, row.Output.ItemId,
            labelStartScreenX: labelStart, labelEndScreenX: labelStart + ImGui.CalcTextSize(row.Name).X);
        ImGui.SetCursorPos(position);
        if (copied)
        {
            recipeNameGesture.CancelSelection();
            return tooltipTarget;
        }
        if (!clicked)
            return tooltipTarget;
        if (cell == "name" && recipeListNarrow && state.CopyItemNameOnDoubleClick.Value)
        {
            recipeNameGesture.SelectAfterDoubleClick(row.RecipeId);
            return tooltipTarget;
        }
        recipeNameGesture.CancelSelection();
        SelectRecipeDetail(row.RecipeId);
        return tooltipTarget;
    }

    private void SelectRecipeDetail(uint recipeId)
    {
        recipePage.SelectedId = recipeId;
        recipePage.SuspendedId = null;
        state.SelectRecipeView(recipeId);
        recipePage.SelectedHq = false;
        state.Trace.Event("ui.goals.detail", $"recipeId={recipeId}");
    }

    private void DrawSelectedRecipeDetail()
    {
        if (Button(recipeDetailSideBySide ? "goals.hideDetail" : "goals.backToRecipes", "goals.detail.close"))
        {
            recipeNameGesture.CancelSelection();
            CloseRecipeDetail();
            return;
        }
        ImGui.Spacing();
        var recipe = state.Game.FindRecipe(recipePage.SelectedId);
        if (recipe is null)
        {
            Theme.Wrapped(T("goals.detailEmpty"), true);
            return;
        }
        RefreshRecipeRetainerIndex();
        var key = new ItemKey(recipe.Output.Id, recipePage.SelectedHq && recipe.Output.CanHq);
        Theme.Wrapped(recipe.Output.Name, color: Theme.Accent);
        ItemNameInteraction.Draw(state, recipe.Output.Name, recipe.Output.Id);
        if (ImGui.IsItemHovered())
            ItemTooltip.Show(state, textures, state.Game.FindItem(recipe.Output.Id) ?? recipe.Output, recipe.Output.Name, key.IsHQ);
        DrawItemContextMenu(recipe.Output, key, includeInspect: true, recipeId: recipe.Id);
        NotebookActions.Button(state, NotebookKind.Crafting, recipe.Output.Id, recipe.Id, "goals.notebook");
        ImGui.TextDisabled(T("goals.recipeHeader", new
        {
            job = JobFilterSelection.CraftLabel(state.Text, recipe.CraftType, recipe.CraftName, compact: false),
            level = recipe.Level,
            yield = recipe.Definition.Yield,
            id = recipe.Id
        }));
        var hq = recipePage.SelectedHq;
        ImGui.BeginDisabled(!recipe.Output.CanHq);
        try
        {
            if (ImGui.Checkbox(Label("common.hq", "goals.recipe.hq"), ref hq))
                recipePage.SelectedHq = hq;
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ActionFlow.Next(T("info.itemLink"));
        DrawItemLinkButton(key, "goals.recipe.link");
        var progress = recipe.Completion switch
        {
            RecipeCompletion.Complete => GoalProgress.Complete,
            RecipeCompletion.Incomplete => GoalProgress.Incomplete,
            RecipeCompletion.Locked => GoalProgress.Locked,
            _ => GoalProgress.Unknown
        };
        var completionLabel = T("goals.recipeCompletion", new
        {
            state = RecipeProgressLabel.Display(state.Text, progress, recipe.NotebookCategory)
        });
        ActionFlow.Next(completionLabel);
        ImGui.TextDisabled(completionLabel);
        if (RecipeProgressLabel.Hint(state.Text, progress, recipe.NotebookCategory) is { } progressHint)
            Theme.Wrapped(progressHint, true);
        Theme.Wrapped(T("goals.materialTree"), true);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(T("recipeTree.batchLabel"));
        ActionFlow.Next("", NumberInput.Width(UserInputLimits.MaximumCrafts));
        NumberInput.DrawInt("###recipe.batches", ref recipePage.PreviewBatches, 1, UserInputLimits.MaximumCrafts);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("recipeTree.grossDemand"));
        var inventoryQuality = state.Game.Snapshot.Quality;
        Theme.Pill(T("goals.inventoryQuality", new
        {
            quality = T("ui.inventoryQuality." + inventoryQuality.ToString().ToLowerInvariant())
        }), inventoryQuality switch
        {
            DataQuality.Fresh => Theme.Success,
            DataQuality.Stale or DataQuality.Unavailable => Theme.Warning,
            _ => Theme.Muted
        });
        Theme.Wrapped(T("goals.retainerReadOnly"), true);
        DrawSharedRecipeTree("goals.recipe.materials", MaterialTree(recipe, recipePage.PreviewBatches), showOutput: false,
            columns: [
                new(T("goals.currentNq"), 65, node => state.FormatCount(state.Game.Snapshot.GetCount(new(node.ItemId)).Quantity)),
                new(T("goals.currentHq"), 65, node => state.Game.FindItem(node.ItemId)?.CanHq == true
                    ? state.FormatCount(state.Game.Snapshot.GetCount(new(node.ItemId, true)).Quantity) : "—"),
                new(T("goals.retainerCache"), 68, node => RetainerIngredientCount(node.ItemId))
            ], fillHeight: true);
    }

    private string RetainerIngredientCount(uint itemId)
    {
        return recipeRetainerCounts.TryGetValue(itemId, out var count)
            ? state.FormatCount(count) : T("common.unknown");
    }

    private void DrawTableItemIcon(uint iconId, TableRowLayout layout)
    {
        var top = ImGui.GetCursorPosY();
        layout.Align(Theme.Space(20));
        if (!DrawRecipeIcon(iconId))
            ImGui.Dummy(new(Theme.Space(20)));
        layout.SameLineText(top);
    }

    private bool DrawRecipeIcon(uint iconId)
    {
        if (iconId == 0 || failedRecipeIcons.Contains(iconId))
            return false;
        try
        {
            if (textures.TryGetFromGameIcon(new GameIconLookup(iconId), out var shared)
                && shared.TryGetWrap(out var wrap, out _))
            {
                ImGui.Image(wrap.Handle, new(Theme.Space(20), Theme.Space(20)));
                return true;
            }
        }
        catch (Exception ex)
        {
            failedRecipeIcons.Add(iconId);
            state.Trace.Fault("ui.recipe.icon", ex);
        }
        return false;
    }

    private void RefreshRecipeRetainerIndex()
    {
        if (ReferenceEquals(recipeRetainerStorage, state.Storage))
            return;
        recipeRetainerStorage = state.Storage;
        recipeRetainerCounts = state.Storage.Where(x => x.Source == "retainer").SelectMany(x => x.Locations)
            .GroupBy(x => x.Item.ItemId).ToDictionary(x => x.Key,
                x => x.Aggregate(0L, (total, location) => SaturatingAdd(total, location.Quantity)));
    }

    private static long SaturatingAdd(long left, long right)
        => right <= 0 ? left : left > long.MaxValue - right ? long.MaxValue : left + right;

    private void ResetGoalBrowserState()
    {
        ReleaseGoalPageCaches();
        recipePage.Reset();
        materialTree = null;
    }

    private void ReleaseGoalPageCaches()
    {
        recipeRestoreScroll = true;
        recipeNameGesture.CancelSelection();
        recipeProjection.Release();
        recipeLevels.Reset();
        recipeOutputTypes.Reset();
        selectionSummaryRows = null;
        selectionSummaryRevision = -1;
        recipeRetainerStorage = null;
        recipeRetainerCounts.Clear();
        planningTreeSources.Clear();
        materialTree = null;
        recipeTreeCatalogRevision = -1;
    }
}
