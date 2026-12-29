using System.Collections.Frozen;

using Aetherfolio.Core;
using Aetherfolio.Game;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    public RecipeBrowserViewModel RecipePage { get; } = new();
    private IReadOnlyList<RecipeBrowserRow> recipeRows = [];
    public IReadOnlyList<GameItemCategory> RecipeOutputCategories { get; private set; } = [];
    private Task<RecipeBrowserResult>? recipeBrowseTask;
    private BackgroundOperationCancellation? recipeBrowseCancellation;
    private long recipeBrowseRevision, runningRecipeBrowseRevision;
    private bool recipeBrowseRequested, recipeBrowseActive;
    private int observedRecipeProgressRevision = -1, observedRecipeCatalogRevision = -1, observedRecipeItemNamesRevision = -1;
    private IReadOnlyDictionary<uint, ItemNameSearchName> recipeOutputSearchNames = new Dictionary<uint, ItemNameSearchName>();
    private int recipeSearchNamesForItemRevision = -1, recipeSearchNamesForCatalogRevision = -1;
    private PersonalData? observedRecipePersonal;
    public RecipeBrowserQuery RecipeQuery
    {
        get => RecipePage.Query; private set => RecipePage.Query = value;
    }
    public RecipeBrowserResult RecipeResults
    {
        get => RecipePage.Results; private set => RecipePage.Results = value;
    }
    public bool RecipeBrowseBusy => recipeBrowseActive && !updatesPaused && (recipeBrowseRequested || recipeBrowseTask is not null);
    public string? RecipeQueryError
    {
        get => RecipePage.Error; private set => RecipePage.Error = value;
    }

    public void SetRecipeBrowserActive(bool active)
    {
        active &= !disposed && Page == WorkspacePage.Goals;
        if (active == recipeBrowseActive)
            return;
        recipeBrowseActive = active;
        if (!active)
            RecipePage.Leave();
        CancelRecipeBrowseTask(active ? "reopened" : "closed");
        recipeBrowseRevision++;
        recipeBrowseRequested = active && !updatesPaused;
        RecipeQueryError = updatesPaused ? "quick.paused" : null;
        ReleaseRecipeBrowserInputs();
    }

    public void BrowseRecipes(RecipeBrowserQuery query, bool reset = true)
    {
        if (disposed)
            return;
        CancelRecipeBrowseTask("queryReplaced");
        // 页面选择集会继续变化；后台只能持有本次查询的只读副本。
        RecipeQuery = query with
        {
            CraftTypes = query.CraftTypes?.ToFrozenSet(),
            OutputItems = query.OutputItems?.ToFrozenSet()
        };
        recipeBrowseRequested = recipeBrowseActive && !updatesPaused;
        recipeBrowseRevision++;
        RecipeQueryError = updatesPaused ? "quick.paused" : null;
        if (reset)
            RecipeResults = new([], 0);
    }

    private void UpdateRecipeBrowser()
    {
        if (disposed)
            return;
        if (Page != WorkspacePage.Goals)
            SetRecipeBrowserActive(false);
        // 进度扫描先将游戏状态失效为 Unknown，再分批读取；期间不能把这个中间态
        // 发布成最终筛选行，否则“已制作/未制作”等过滤会短暂显示错误结果。
        // 保留上次完整快照，直到整批进度原子提交后再重建浏览行。
        if (recipeBrowseActive && !updatesPaused && !RecipeProgressInProgress
            && (observedRecipeProgressRevision != RecipeProgressRevision
            || observedRecipeCatalogRevision != Game.RecipeCatalogRevision || observedRecipeItemNamesRevision != ItemNamesRevision
            || !ReferenceEquals(observedRecipePersonal, Personal)))
        {
            observedRecipeProgressRevision = RecipeProgressRevision;
            observedRecipeCatalogRevision = Game.RecipeCatalogRevision;
            observedRecipeItemNamesRevision = ItemNamesRevision;
            observedRecipePersonal = Personal;
            recipeRows = RecipeBrowserRows();
            RecipeOutputCategories = Array.AsReadOnly(recipeRows.Select(x => x.OutputType?.Category)
                .OfType<GameItemCategory>().DistinctBy(x => x.Id).ToArray());
            BrowseRecipes(RecipeQuery, false);
        }
        if (recipeBrowseTask?.IsCompleted == true)
        {
            var task = recipeBrowseTask;
            recipeBrowseTask = null;
            recipeBrowseCancellation = null;
            try
            {
                var result = task.GetAwaiter().GetResult();
                if (recipeBrowseActive && !updatesPaused && runningRecipeBrowseRevision == recipeBrowseRevision)
                {
                    RecipeResults = result;
                    RecipeQueryError = null;
                    Trace.Event("goals.browse.accept", $"rows={result.Total}");
                }
                else
                    Trace.Event("goals.browse.discard", "reason=inputsChanged");
            }
            catch (OperationCanceledException)
            {
                Trace.Event("goals.browse.cancelled", "reason=operationStopped");
            }
            catch (Exception ex)
            {
                if (recipeBrowseActive && !updatesPaused && runningRecipeBrowseRevision == recipeBrowseRevision)
                {
                    RecipeQueryError = ex is RecipeQueryException queryError ? queryError.Code : "common.failed";
                    Trace.Fault("goals.browse.accept", ex);
                }
                else
                    Trace.Fault("goals.browse.discardedFailure", ex);
            }
        }
        if (updatesPaused || !recipeBrowseActive || !recipeBrowseRequested || recipeBrowseTask is not null || Game.Recipes.Count == 0)
            return;
        recipeBrowseRequested = false;
        runningRecipeBrowseRevision = recipeBrowseRevision;
        var capturedRows = recipeRows;
        var capturedQuery = RecipeQuery;
        try
        {
            recipeBrowseTask = background.RunCancelable(out recipeBrowseCancellation, token =>
        {
            using var operation = Trace.Start("goals.browse", $"queryLength={capturedQuery.Text.Length}");
            try
            {
                var result = RecipeBrowser.Query(capturedRows, capturedQuery, token);
                operation.Success($"rows={result.Total}");
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                operation.Fail(ex);
                throw;
            }
        });
        }
        catch
        {
            recipeBrowseCancellation = null;
            throw;
        }

    }

    private void CancelRecipeBrowseTask(string reason)
    {
        if (recipeBrowseCancellation?.Cancel() == true)
            Trace.Event("goals.browse.cancelRequested", $"reason={reason}");
    }
    private void ReleaseRecipeBrowserInputs()
    {
        recipeRows = [];
        observedRecipePersonal = null;
        RecipeOutputCategories = [];
        observedRecipeCatalogRevision = observedRecipeProgressRevision = observedRecipeItemNamesRevision = -1;
        recipeOutputSearchNames = new Dictionary<uint, ItemNameSearchName>();
        recipeSearchNamesForItemRevision = recipeSearchNamesForCatalogRevision = -1;
        RecipeResults = new([], 0);
    }
    private void PauseRecipeBrowser()
    {
        CancelRecipeBrowseTask("paused");
        recipeBrowseRevision++;
        recipeBrowseRequested = false;
        ReleaseRecipeBrowserInputs();
        RecipeQueryError = "quick.paused";
    }
    private void DisposeRecipeBrowser()
    {
        SetRecipeBrowserActive(false);
        CancelRecipeBrowseTask("disposed");
        recipeBrowseTask = null;
        recipeBrowseCancellation = null;
        ReleaseRecipeBrowserInputs();
    }
}
