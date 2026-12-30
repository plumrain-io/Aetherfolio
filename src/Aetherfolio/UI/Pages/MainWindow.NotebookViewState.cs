using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private long observedNotebookViewRevision = -1;

    private void RestoreNotebookViews()
    {
        if (observedNotebookViewRevision == state.NotebookViewRevision)
        {
            return;
        }
        observedNotebookViewRevision = state.NotebookViewRevision;
        recipeProjection.Release();
        achievementProjection.Release();
        gatheringNotebookProjection.Release();
        var saved = state.NotebookViews;
        var recipe = saved.Recipes;
        SetRecipeIngredientFilter(recipe.IngredientText, capture: false);
        recipePage.Text = recipe.Text;
        recipePage.Tag = recipe.Tag;
        recipePage.Regex = recipe.UseRegex;
        recipePage.Progress = (int)recipe.Progress;
        recipePage.Kind = recipe.Kind is { } kind ? (int)kind + 1 : 0;
        recipePage.MinimumLevel = recipe.MinLevel;
        recipePage.MaximumLevel = recipe.MaxLevel;
        recipePage.IncludeUnknown = recipe.IncludeUnknown;
        recipePage.Notebook = (int)recipe.Notebook;
        recipePage.SpecialSection = recipe.SpecialSection;
        recipePage.Sort = (int)recipe.Sort;
        recipePage.OutputType = recipe.OutputType ?? new();
        recipePage.CraftTypes.Clear();
        for (var job = 0; job < 8; job++)
        {
            if ((recipe.CraftJobs & (1 << job)) != 0)
            {
                recipePage.CraftTypes.Add((uint)job);
            }
        }
        recipePage.JobsInitialized = true;
        recipePage.Initialized = false;
        recipeLevels.Reset();
        recipePage.Dirty = true;
        recipePage.Due = DateTimeOffset.MinValue;
        recipePage.SelectedId = 0;
        recipePage.SuspendedId = saved.SelectedRecipeId;
        retainerVentureQuery = saved.RetainerVentureText;
        retainerVenturePageQuery = null;
        // 恢复是已有完整条件，不将产物目标当成新的导航动作再清掉其他条件。
        recipePage.OutputFilterRevision = state.RestoredRecipeOutputRevision;
        var gathering = saved.Gathering;
        gatheringNotebookQuery = gathering.Text;
        gatheringNotebookIncludeSpecialSources = gathering.IncludeSpecialSources;
        gatheringNotebookMap = gathering.Map;
        gatheringNotebookMapLabel = "";
        gatheringNotebookMinLevel = gathering.MinLevel;
        gatheringNotebookMaxLevel = gathering.MaxLevel;
        gatheringNotebookStateFilter = gathering.Completion switch
        {
            GatheringCompletion.Incomplete => 1,
            GatheringCompletion.Complete => 2,
            GatheringCompletion.Unknown => 3,
            GatheringCompletion.NotTracked => 4,
            _ => 0
        };
        gatheringNotebookJobs.Clear();
        for (var job = 0; job < 3; job++)
        {
            if ((gathering.Jobs & GatheringNotebookBrowser.Profession((uint)job + 16)) != 0)
            {
                gatheringNotebookJobs.Add((uint)job);
            }
        }
        gatheringNotebookAvailableJobs = null;
        gatheringNotebookSelectionRestored = true;
        gatheringNotebookLevelDraft.Reset();
        gatheringNotebookFilter = null;
        achievementUiInitialized = false;
        selectedAchievement = null;
        suspendedAchievementId = saved.SelectedAchievementId;
    }

    private RecipeViewFilter CurrentRecipeView()
    {
        byte jobs = 0;
        foreach (var job in recipeJobFilter.GetSelected(recipePage.CraftTypes))
        {
            if (job < 8)
            {
                jobs |= (byte)(1 << (int)job);
            }
        }
        return new(recipePage.Text, jobs, recipePage.MinimumLevel, recipePage.MaximumLevel,
            (RecipeProgressFilter)recipePage.Progress, recipePage.Kind == 0 ? null : (RecipeKind)(recipePage.Kind - 1),
            recipePage.IncludeUnknown, recipePage.Regex, (RecipeSort)recipePage.Sort, recipePage.Tag, recipePage.OutputType, state.RecipeOutputFilterItemId,
            (RecipeNotebookFilter)recipePage.Notebook, recipePage.IngredientText, recipePage.SpecialSection);
    }

    private void ApplyGatheringJobOptions(GatheringJobMask jobs)
    {
        if (gatheringNotebookAvailableJobs == jobs)
        {
            return;
        }
        var wasAll = gatheringNotebookAvailableJobs is null && !gatheringNotebookSelectionRestored
            || gatheringNotebookJobs.Aggregate(GatheringJobMask.None, (mask, id) => mask | GatheringNotebookBrowser.Profession(id + 16))
                == gatheringNotebookAvailableJobs;
        gatheringNotebookAvailableJobs = jobs;
        gatheringNotebookSelectionRestored = false;
        gatheringNotebookFilter = null;
        var choices = Enumerable.Range(0, 3).Select(x => (uint)x)
            .Where(x => (GatheringNotebookBrowser.Profession(x + 16) & jobs) != 0)
            .Select(x => new JobFilterChoice(x, x + 16));
        gatheringNotebookJobOptions = JobFilterSelection.Create(JobFilterScope.Gathering, choices);
        if (wasAll)
        {
            gatheringNotebookJobOptions.SelectAll(gatheringNotebookJobs);
        }
        else
        {
            gatheringNotebookJobs.RemoveWhere(id => (GatheringNotebookBrowser.Profession(id + 16) & jobs) == 0);
        }
    }
}
