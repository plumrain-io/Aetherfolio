using Aetherfolio.Core;

namespace Aetherfolio.UI;

public static class RecipeNotebookLabel
{
    public static string Display(TextLocalizer text, RecipeNotebookCategory category, string name) => category switch
    {
        RecipeNotebookCategory.LevelBased => text.T("goals.notebook.levelBased"),
        RecipeNotebookCategory.Special => text.T("goals.notebook.special"),
        RecipeNotebookCategory.Master => string.IsNullOrWhiteSpace(name) ? text.T("goals.notebook.master") : name,
        _ => text.T("common.unknown")
    };
}
