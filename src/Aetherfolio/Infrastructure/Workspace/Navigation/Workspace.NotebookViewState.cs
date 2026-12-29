using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private NotebookViewStateStore? notebookViewStore;
    private NotebookViewState? persistedNotebookViews;
    private long notebookViewScope;
    private ulong notebookViewOwner;
    public NotebookViewState NotebookViews { get; private set; } = new();
    public long NotebookViewRevision
    {
        get; private set;
    }
    public long RestoredRecipeOutputRevision
    {
        get; private set;
    }

    public void CaptureRecipeView(RecipeViewFilter filter) => CaptureNotebookViews(NotebookViews with { Recipes = filter });
    public void CaptureRecipeIngredientFilter(string text)
        => CaptureRecipeView(NotebookViews.Recipes with
        {
            IngredientText = text
        });
    public void CaptureGatheringView(GatheringNotebookQuery filter) => CaptureNotebookViews(NotebookViews with { Gathering = filter });
    private void CaptureAchievementView(AchievementQuery filter) => CaptureNotebookViews(NotebookViews with { Achievements = filter });
    public void CaptureRetainerVentureView(string text)
        => CaptureNotebookViews(NotebookViews with
        {
            RetainerVentureText = text
        });
    public void SelectRecipeView(uint? recipeId) => CaptureNotebookViews(NotebookViews with { SelectedRecipeId = recipeId });
    public void SelectAchievementView(uint? achievementId) => CaptureNotebookViews(NotebookViews with { SelectedAchievementId = achievementId });
    private void CaptureNotebookViews(NotebookViewState value)
    {
        if (disposed || notebookViewStore is null || notebookViewScope != PersonalScopeRevision
            || session.ConfirmedOwner != notebookViewOwner || !session.CanRead)
        {
            return;
        }
        try
        {
            NotebookViewStateStore.Validate(value);
            NotebookViews = value;
        }
        catch (InvalidDataException)
        {
            // 编辑中的非法范围不覆盖最后可用条件。
        }
    }
    public void FlushNotebookViewState()
    {
        if (notebookViewStore is null || NotebookViews == persistedNotebookViews)
        {
            return;
        }
        try
        {
            notebookViewStore.Save(NotebookViews);
            persistedNotebookViews = NotebookViews;
            Trace.Event("views.notebooks.saved");
        }
        catch (Exception ex)
        {
            Trace.Fault("views.notebooks.save", ex);
        }
    }
    private void ReleaseNotebookViewState()
    {
        notebookViewStore = null;
        persistedNotebookViews = null;
        notebookViewScope = 0;
        notebookViewOwner = 0;
        NotebookViews = new();
        NotebookViewRevision++;
        RecipeOutputFilterItemId = null;
        RecipeOutputFilterRevision++;
        RestoredRecipeOutputRevision = RecipeOutputFilterRevision;
        // 清除上一角色的条件和后台任务；不导航、不加载目录、不请求原生进度。
        BrowseAchievements(new());
        BrowseRecipes(new());
    }
    private void LoadNotebookViewState(ulong owner)
    {
        if (owner == 0 || !session.CanRead || session.ConfirmedOwner != owner)
        {
            return;
        }
        try
        {
            var store = partitions.OpenNotebookViews(owner);
            var loaded = store.Load();
            notebookViewStore = store;
            notebookViewScope = PersonalScopeRevision;
            notebookViewOwner = owner;
            NotebookViews = loaded.Filter ?? new();
            persistedNotebookViews = NotebookViews;
            var recipe = NotebookViews.Recipes;
            if (!Personal.TagDefinitions.Any(x => string.Equals(x.Name, recipe.Tag, StringComparison.OrdinalIgnoreCase)))
            {
                NotebookViews = NotebookViews with
                {
                    Recipes = recipe with
                    {
                        Tag = ""
                    }
                };
            }
            RecipeOutputFilterItemId = recipe.OutputItemId;
            RecipeOutputFilterRevision++;
            RestoredRecipeOutputRevision = RecipeOutputFilterRevision;
            BrowseRecipes(NotebookViews.Recipes.ToQuery(Personal));
            BrowseAchievements(NotebookViews.Achievements);
            NotebookViewRevision++;
            Trace.Event("views.notebooks.loaded", $"recovered={loaded.RecoveredFromBackup}");
        }
        catch (Exception ex)
        {
            ReleaseNotebookViewState();
            Trace.Fault("views.notebooks.load", ex);
        }
    }
}
