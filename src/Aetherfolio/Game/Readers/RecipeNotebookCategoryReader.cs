using Aetherfolio.Core;

namespace Aetherfolio.Game;

/// <summary>从原生笔记列表和秘籍关联读取分类，不使用首次制作资格或名称猜用途。</summary>
internal static class RecipeNotebookCategoryReader
{
    internal static RecipeNotebookCategory Read(uint recipeNotebookList, uint secretRecipeBook, bool hasNotebook)
    {
        if (!hasNotebook)
            return RecipeNotebookCategory.Unknown;
        if (secretRecipeBook != 0)
            return RecipeNotebookCategory.Master;
        // 原生分级列表在1000以下；1000以上为特殊列表，秘籍须先按明确的书关联分开。
        // 不能把列表ID除以八当作NotebookDivision：宇宙探索列表会误落在秘籍分区。
        return recipeNotebookList < 1000 ? RecipeNotebookCategory.LevelBased : RecipeNotebookCategory.Special;
    }
}
