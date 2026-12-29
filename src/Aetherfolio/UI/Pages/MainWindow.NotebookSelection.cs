using Aetherfolio.Core;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private readonly LocalTableProjection<RecipeBrowserRow> recipeProjection = new();
    private readonly LocalTableProjection<AchievementEntry> achievementProjection = new();
    private long reconciledRecipeProjection = -1, reconciledAchievementProjection = -1;
    private uint reconciledRecipeId;
    private uint? reconciledAchievementId;

    private void CloseRecipeDetail()
    {
        recipePage.SelectedId = 0;
        recipePage.SuspendedId = null;
        recipePage.SelectedHq = false;
        reconciledRecipeId = 0;
        state.SelectRecipeView(null);
    }

    private void SetRecipeIngredientFilter(string text, bool capture = true)
    {
        if (string.Equals(recipePage.IngredientText, text, StringComparison.Ordinal))
            return;
        recipePage.IngredientText = text;
        recipePage.IngredientRevision++;
        if (capture)
        {
            state.CaptureRecipeIngredientFilter(text);
        }
    }

    private void ReconcileRecipeSelection()
    {
        if (recipePage.Dirty || state.RecipeBrowseBusy || state.RecipeQueryError is not null)
        {
            return;
        }

        var recipeId = recipePage.SuspendedId ?? recipePage.SelectedId;
        if (recipeId == 0)
        {
            return;
        }

        var rows = RecipeTableRows();
        if (reconciledRecipeProjection == recipeProjection.Revision && reconciledRecipeId == recipeId)
        {
            return;
        }
        var row = rows.FirstOrDefault(x => x.RecipeId == recipeId);
        recipePage.SelectedId = row is not null ? recipeId : 0;
        recipePage.SuspendedId = null;
        reconciledRecipeProjection = recipeProjection.Revision;
        reconciledRecipeId = recipePage.SelectedId;
        if (recipePage.SelectedId == 0)
        {
            state.SelectRecipeView(null);
        }
    }

    private void ReconcileAchievementSelection()
    {
        if (achievementUiDirty || state.AchievementBusy || state.AchievementError is not null)
        {
            return;
        }

        var achievementId = suspendedAchievementId ?? selectedAchievement?.Id;
        if (achievementId is null)
        {
            return;
        }

        var rows = AchievementTableRows();
        if (reconciledAchievementProjection == achievementProjection.Revision && reconciledAchievementId == achievementId)
        {
            return;
        }
        selectedAchievement = rows.FirstOrDefault(x => x.Id == achievementId);
        suspendedAchievementId = null;
        reconciledAchievementProjection = achievementProjection.Revision;
        reconciledAchievementId = selectedAchievement?.Id;
        if (selectedAchievement is null)
        {
            state.SelectAchievementView(null);
        }
    }

    private IReadOnlyList<RecipeBrowserRow> RecipeTableRows()
    {
        var ingredient = recipePage.IngredientText.Trim();
        return recipeProjection.Get(state.RecipeResults.Rows, recipeTable, RecipeProjectionColumns,
            factsVersion: recipePage.IngredientRevision, context: state.Text.Locale,
            predicate: row => ingredient.Length == 0
                || row.IngredientNames.Any(name => name.Contains(ingredient, StringComparison.OrdinalIgnoreCase)));
    }

    private IReadOnlyList<LocalTableColumn<RecipeBrowserRow>> RecipeProjectionColumns()
        =>
        [
            new("recipe", x => x.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name)),
            new("job", x => JobFilterSelection.CraftFilter(state.Text, x.CraftType, x.CraftName),
                (a, b) => StringComparer.OrdinalIgnoreCase.Compare(
                    JobFilterSelection.CraftLabel(state.Text, a.CraftType, a.CraftName),
                    JobFilterSelection.CraftLabel(state.Text, b.CraftType, b.CraftName))),
            new("notebook", x => RecipeNotebookLabel.Display(state.Text, x.NotebookCategory, x.NotebookName),
                (a, b) => StringComparer.OrdinalIgnoreCase.Compare(
                    RecipeNotebookLabel.Display(state.Text, a.NotebookCategory, a.NotebookName),
                    RecipeNotebookLabel.Display(state.Text, b.NotebookCategory, b.NotebookName))),
            new("level", x => x.RecipeLevel.ToString(state.Text.Culture), (a, b) => a.RecipeLevel.CompareTo(b.RecipeLevel)),
            new("state", x => RecipeProgressLabel.Display(state.Text, x.Progress, x.NotebookCategory),
                (a, b) => a.Progress.CompareTo(b.Progress)),
        ];

    private IReadOnlyList<AchievementEntry> AchievementTableRows()
        => achievementProjection.Get(state.AchievementResults.Rows, achievementTable, AchievementProjectionColumns,
            state.AchievementFactsRevision, state.Text.Locale);

    private string AchievementResultScopeText()
        => T("achievement.resultCount", new
        {
            count = state.AchievementResults.Total,
            visible = AchievementTableRows().Count
        });

    private IReadOnlyList<LocalTableColumn<AchievementEntry>> AchievementProjectionColumns()
        =>
        [
            new("name", x => x.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name)),
            new("category", x => x.Category.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Category.Name, b.Category.Name)),
            new("reward", AchievementRewardText, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(AchievementRewardText(a), AchievementRewardText(b))),
            new("completion", AchievementCompletionFilterText,
                (a, b) => state.CompletionFor(a.Id).CompareTo(state.CompletionFor(b.Id))),
            new("counter", x => AchievementCountText(x.Id), (a, b) => StringComparer.Ordinal.Compare(AchievementCountText(a.Id), AchievementCountText(b.Id))),
        ];

    private string AchievementCompletionFilterText(AchievementEntry entry)
    {
        var completion = state.CompletionFor(entry.Id);
        // 保留枚举名以兼容旧列筛选，同时支持直接输入界面显示的本地化状态。
        return state.Text.T("achievement." + completion.ToString().ToLowerInvariant()) + " " + completion;
    }

    private static string AchievementRewardText(AchievementEntry row)
    {
        if (row.RewardItemName.Length == 0)
        {
            return row.RewardTitle;
        }

        if (row.RewardTitle.Length == 0)
        {
            return row.RewardItemName;
        }

        return row.RewardItemName + " / " + row.RewardTitle;
    }

    private string AchievementCountText(uint id) => state.CounterFor(id) is { } counter
        ? counter.Current.ToString("N0", state.Text.Culture) + " / " + counter.Maximum.ToString("N0", state.Text.Culture)
        : "-";
}
