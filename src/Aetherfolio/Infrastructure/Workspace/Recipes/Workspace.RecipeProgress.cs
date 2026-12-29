using Aetherfolio.Core;
using Aetherfolio.Game;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private const int RecipeProgressBatchSize = 128;
    private int recipeProgressRevision;
    public int RecipeProgressRevision => recipeProgressRevision;
    public bool RecipeProgressInProgress
    {
        get; private set;
    }
    public bool RecipeProgressReady
    {
        get; private set;
    }
    public bool RecipeProgressFailed
    {
        get; private set;
    }
    public bool RecipeProgressPending => progressRequested;
    private void UpdateRecipeProgress()
    {
        if (disposed || updatesPaused || !Game.IsRuntimeReady
            || inventoryRefresh.Deferred && !explicitRecipeProgressRequested)
            return;
        if (progressRequested && !RecipeProgressInProgress)
            StartRecipeProgress();
        if (RecipeProgressInProgress)
            ReadRecipeProgressBatch();
    }
    private bool explicitRecipeProgressRequested;
    public void RefreshRecipeProgress()
    {
        if (disposed || updatesPaused)
            return;
        explicitRecipeProgressRequested = true;
        LoadRecipes();
        Trace.Event("goals.readback.request", "trigger=manual");
    }
    public int RecipeProgressProcessed => Game.RecipeProgressReadCount;

    private bool recipeCatalogRequested;
    public bool RecipeCatalogFailed
    {
        get; private set;
    }

    // 页面可逐帧调用；失败等待显式重试，不能产生后台读取风暴或再次读取角色状态。
    public void EnsureRecipeCatalog()
    {
        if (disposed || updatesPaused || recipeCatalogRequested || Game.Recipes.Count > 0)
            return;
        LoadRecipes();
    }

    private void StartRecipeProgress()
    {
        progressRequested = false;
        if (Game.Recipes.Count == 0)
            return;
        Game.InvalidateRecipeProgress();
        RecipeProgressReady = false;
        RecipeProgressFailed = false;
        RecipeProgressInProgress = true;
        recipeProgressRevision++;
        CancelRecipeBrowseTask("progressChanged");
        recipeBrowseRevision++;
        recipeBrowseRequested = recipeBrowseActive;
        Plan = null;
        Trace.Event("goals.readback.begin", $"rows={Game.Recipes.Count};batch={RecipeProgressBatchSize}");
    }

    private void ReadRecipeProgressBatch()
    {
        var result = Game.RefreshRecipeProgress();
        if (result == RecipeProgressChunkStatus.InProgress)
            return;

        RecipeProgressInProgress = false;
        explicitRecipeProgressRequested = false;
        RecipeProgressReady = result == RecipeProgressChunkStatus.Complete;
        RecipeProgressFailed = result == RecipeProgressChunkStatus.Unavailable && Game.IsRuntimeReady;
        recipeProgressRevision++;
        if (RecipeProgressReady)
        {
            PruneCompletedTargets();
            Plan = null;
            var recipes = Game.Recipes;
            Trace.Event("goals.readback.complete", $"rows={recipes.Count};candidates={recipes.Count(x => x.IsFirstCraftCandidate)};complete={recipes.Count(x => x.Completion == RecipeCompletion.Complete)};incomplete={recipes.Count(x => x.Completion == RecipeCompletion.Incomplete)};locked={recipes.Count(x => x.Completion == RecipeCompletion.Locked)};unknown={recipes.Count(x => x.Completion == RecipeCompletion.Unknown)}");
        }
        else
            Trace.Event("goals.readback.unavailable", $"rows={Game.Recipes.Count};code={Game.LastError ?? "unknown"}");
    }

    private void ResetRecipeProgressState(bool requestAgain)
    {
        explicitRecipeProgressRequested = false;
        CancelRecipeBrowseTask("progressReset");
        RecipeProgressInProgress = false;
        RecipeProgressReady = false;
        RecipeProgressFailed = false;
        progressRequested = requestAgain && Game.Recipes.Count > 0;
        recipeProgressRevision++;
        ReleaseRecipeBrowserInputs();
        recipeBrowseRevision++;
        recipeBrowseRequested = false;
    }


}
