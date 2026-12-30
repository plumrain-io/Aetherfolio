using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public void TickRecipeBrowser() => UpdateRecipeBrowser();
        public void ResetRelatedForSession() => ResetRelatedRecipes();
        public void SetRecipeProgressState(bool running, int revision)
        {
            RecipeProgressInProgress = running;
            recipeProgressRevision = revision;
        }
        public void InjectRecipeBrowse(Task<RecipeBrowserResult> old)
        {
            recipeBrowseTask = old;
            runningRecipeBrowseRevision = recipeBrowseRevision;
        }
        public void StopRecipeTesting()
        {
            DisposeRecipeBrowser();
            background.Stop(TimeSpan.FromSeconds(2));
        }
    }
}

static class RelatedRecipeBoundaryTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Related recipe boundary assertion failed.");
    }
    private static RecipeBrowserRow Row(uint id, uint item, GoalProgress progress = GoalProgress.Complete)
        => new(id, new(item), "same name", 0, "木工", 50, 100, progress, RecipeKind.Standard, false);
    private static void Pump(Workspace state)
    {
        Check(SpinWait.SpinUntil(() =>
{
    state.TickRecipeBrowser();
    return !state.RecipeBrowseBusy;
}, 3000));
    }

    public static void Register(Action<string, Action> test)
    {
        test("Related recipe navigation replaces all old filters and includes complete and unknown recipes", () =>
        {
            var state = new Workspace
            {
                BrowserRowsOverride = [Row(1, 20), Row(2, 20, GoalProgress.Unknown) with
                {
                    NotebookCategory = RecipeNotebookCategory.Special
                }, Row(3, 21)]
            };
            try
            {
                state.Navigate(WorkspacePage.Inventory);
                state.BrowseRecipes(new(Text: "[", CraftTypes: new HashSet<uint>(), MinLevel: 90,
                    MaxLevel: 99, Progress: RecipeProgressFilter.Locked, Kind: RecipeKind.Expert,
                    OutputItems: new HashSet<uint> { 999 }, IncludeUnknown: false, Tag: "old",
                    Notebook: RecipeNotebookFilter.Special, SpecialSection: new(2, 1045)));
                Check(state.SearchRecipesForItem(20));
                Check(state.Page == WorkspacePage.Goals && state.RecipeOutputFilterItemId == 20);
                Check(state.RecipeQuery.Notebook == RecipeNotebookFilter.All && state.RecipeQuery.SpecialSection is null);
                Check(state.RecipeQuery.Text == "" && state.RecipeQuery.Tag == "" && state.RecipeQuery.CraftTypes is null
                    && state.RecipeQuery.MinLevel is null && state.RecipeQuery.Kind is null && state.RecipeQuery.OutputType is null);
                state.SetRecipeBrowserActive(true);
                Pump(state);
                Check(state.RecipeResults.Rows.Select(x => x.RecipeId).SequenceEqual([1U, 2U]));
                state.ClearRecipeOutputFilter();
                Pump(state);
                Check(state.RecipeResults.Total == 3 && state.RecipeQuery.OutputItems is null);
            }
            finally
            {
                state.StopRecipeTesting();
            }
        });
        test("Recipe browse never publishes the all-unknown intermediate state during progress refresh", () =>
        {
            var complete = Row(1, 20, GoalProgress.Complete);
            var unknown = Row(2, 21, GoalProgress.Unknown);
            var state = new Workspace { BrowserRowsOverride = [complete, unknown] };
            state.Game.Recipes = [new(true, Aetherfolio.Game.RecipeCompletion.Unknown)];
            state.Game.RecipeCatalogRevision = 1;
            try
            {
                state.Navigate(WorkspacePage.Goals);
                state.BrowseRecipes(new(Progress: RecipeProgressFilter.Complete, IncludeUnknown: false));
                state.SetRecipeBrowserActive(true);
                Pump(state);
                Check(state.RecipeResults.Rows.Single().RecipeId == 1);

                // Native readback temporarily invalidates every row before committing
                // its completed batch; the browser must preserve the previous snapshot.
                state.SetRecipeProgressState(running: true, revision: 1);
                state.SetRecipeProgressState(running: false, revision: 2);
                state.BrowserRowsOverride = [complete with { Progress = GoalProgress.Unknown }, unknown];
                state.SetRecipeProgressState(running: true, revision: 3);
                state.TickRecipeBrowser();
                Check(state.RecipeResults.Rows.Single().RecipeId == 1);

                state.SetRecipeProgressState(running: false, revision: 4);
                state.TickRecipeBrowser();
                Pump(state);
                Check(state.RecipeResults.Total == 0);
            }
            finally
            {
                state.StopRecipeTesting();
            }
        });
        test("Related search loads an absent recipe catalog and preserves the exact target until it arrives", () =>
        {
            var state = new Workspace();
            state.Game.Recipes = [];
            try
            {
                Check(state.SearchRecipesForItem(20) && state.RecipeLoadRequests == 1);
                Check(state.RecipeQuery.OutputItems!.SetEquals([20U]));
                state.Game.Recipes = [new(true, Aetherfolio.Game.RecipeCompletion.Unknown)];
                state.Game.RecipeCatalogRevision++;
                state.BrowserRowsOverride = [Row(2, 20), Row(3, 21)];
                state.SetRecipeBrowserActive(true);
                Pump(state);
                Check(state.RecipeResults.Rows.Single().RecipeId == 2);
            }
            finally
            {
                state.StopRecipeTesting();
            }
        });
        test("An old recipe result cannot replace a newer target or pull navigation back after leaving", () =>
        {
            var state = new Workspace { BrowserRowsOverride = [Row(1, 20), Row(2, 21)] };
            var old = new TaskCompletionSource<RecipeBrowserResult>();
            try
            {
                state.SearchRecipesForItem(20);
                state.SetRecipeBrowserActive(true);
                state.InjectRecipeBrowse(old.Task);
                state.SearchRecipesForItem(21);
                old.SetResult(new([Row(1, 20)], 1));
                Pump(state);
                Check(state.RecipeResults.Rows.Single().Output.ItemId == 21);
                state.Navigate(WorkspacePage.Inventory);
                state.TickRecipeBrowser();
                Check(state.Page == WorkspacePage.Inventory && state.RecipeResults.Total == 0);
                state.ResetRelatedForSession();
                Check(state.RecipeOutputFilterItemId is null && state.RecipeQuery.OutputItems is null);
            }
            finally
            {
                state.StopRecipeTesting();
            }
        });
        test("Invalid paused and disposed related recipe actions leave navigation untouched", () =>
        {
            foreach (var disposed in new[] { false, true })
            {
                var state = new Workspace();
                state.Navigate(WorkspacePage.Settings);
                Check(!state.SearchRecipesForItem(0));
                state.StopForLinks(disposed);
                Check(!state.SearchRecipesForItem(20) && state.Page == WorkspacePage.Settings);
            }
        });
    }
}
