using Aetherfolio.Core;

namespace Aetherfolio.UI;

/// <summary>未知事实保留原值，为游戏未提供的秘籍首制记录补充可读原因。</summary>
public static class RecipeProgressLabel
{
    public static string Display(TextLocalizer text, GoalProgress progress, RecipeNotebookCategory category)
        => progress == GoalProgress.Unknown && category == RecipeNotebookCategory.Master
            ? text.T("goals.masterRecordUnavailable")
            : text.T("goals." + progress.ToString().ToLowerInvariant());

    public static string? Hint(TextLocalizer text, GoalProgress progress, RecipeNotebookCategory category)
        => progress == GoalProgress.Unknown && category == RecipeNotebookCategory.Master
            ? text.T("goals.masterRecordUnavailableHint") : null;
}
