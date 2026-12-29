using System.Collections.Frozen;

using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private RecipeOutputLookup? relatedRecipeLookup;
    public uint? RecipeOutputFilterItemId
    {
        get; private set;
    }
    public long RecipeOutputFilterRevision
    {
        get; private set;
    }

    public bool CanSearchRecipesForItem(uint itemId)
    {
        if (disposed || updatesPaused || itemId == 0)
            return false;
        // 未知时保留精确检索入口，由真实目录给出结果；绝不在绘制中查库或扫描配方表。
        return relatedRecipeLookup?.CountFor(itemId, DateTimeOffset.UtcNow) is not 0;
    }

    public bool SearchRecipesForItem(uint itemId)
    {
        if (!CanSearchRecipesForItem(itemId))
            return false;
        SelectRecipeView(null);
        RecipeOutputFilterItemId = itemId;
        RecipeOutputFilterRevision++;
        CaptureRecipeView(new(Progress: RecipeProgressFilter.Any, OutputItemId: itemId, Notebook: RecipeNotebookFilter.All));
        // 业务层先替换旧条件，不能依赖某次UI绘制才能解除旧职业/文本/标签限制。
        BrowseRecipes(new(Progress: RecipeProgressFilter.Any, UseRegex: true,
            OutputItems: new[] { itemId }.ToFrozenSet(), Notebook: RecipeNotebookFilter.All));
        if (Game.Recipes.Count == 0)
            LoadRecipes();
        Navigate(WorkspacePage.Goals);
        Trace.Event("goals.outputTarget", $"itemId={itemId}");
        return true;
    }

    public void ClearRecipeOutputFilter()
    {
        if (RecipeOutputFilterItemId is null)
            return;
        SelectRecipeView(null);
        RecipeOutputFilterItemId = null;
        RecipeOutputFilterRevision++;
        CaptureRecipeView(NotebookViews.Recipes with
        {
            OutputItemId = null
        });
        BrowseRecipes(RecipeQuery with
        {
            OutputItems = null
        });
        Trace.Event("goals.outputTarget.clear", "reason=user");
    }

    private void ResetRelatedRecipes()
    {
        relatedRecipeLookup?.Reset();
        ClearRecipeOutputFilter();
    }
}
