using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public void SwitchNotebookViewsForTests(string root, ulong owner)
        {
            FlushNotebookViewState();
            ReleaseNotebookViewState();
            session.Observe(owner != 0, owner != 0, owner);
            PersonalScopeRevision++;
            partitions = new(root);
            Personal = owner == 0 ? new() : partitions.OpenCurrent(owner).Load().Data;
            LoadNotebookViewState(owner);
        }
        public bool NotebookViewRetainsStore => notebookViewStore is not null || persistedNotebookViews is not null;
        public void StopNotebookViewsForTests()
        {
            FlushNotebookViewState();
            ReleaseNotebookViewState();
            SetItemBrowserActive(false);
            background.Stop(TimeSpan.FromSeconds(2));
        }
        public void ChangeNotebookOwnerWithoutLoading(ulong owner) => session.Observe(owner != 0, owner != 0, owner);
    }
}

static class NotebookViewStateBoundaryTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Notebook view boundary assertion failed.");
    }
    private static void WithState(Action<Workspace, CharacterDataPartition, string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-notebook-view-boundary-" + Guid.NewGuid().ToString("N"));
        var state = new Workspace();
        try
        {
            run(state, new(root), root);
        }
        finally
        {
            state.StopNotebookViewsForTests();
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
    public static void Register(Action<string, Action> test)
    {
        test("Notebook restoration changes lightweight queries without changing page or loading native progress", () => WithState((state, parts, root) =>
        {
            var saved = new NotebookViewState
            {
                Recipes = new("recipe", 1, 20, 70, OutputItemId: 10),
                Gathering = new("gather", new(20, 30), GatheringCompletion.Complete, Jobs: GatheringJobMask.Botanist)
                {
                    IncludeSpecialSources = true
                },
                Achievements = new("achievement", Completion: AchievementCompletion.Incomplete),
                RetainerVentureText = "lyinkuai",
                SelectedRecipeId = 456,
                SelectedAchievementId = 789
            };
            parts.OpenNotebookViews(1).Save(saved);
            state.Navigate(WorkspacePage.Catalog);
            state.SwitchNotebookViewsForTests(root, 1);
            Check(state.Page == WorkspacePage.Catalog && state.NotebookViews == saved && state.AchievementQuery == saved.Achievements
                && state.RecipeQuery.Text == "recipe" && state.RecipeQuery.OutputItems!.Contains(10)
                && state.RecipeOutputFilterItemId == 10 && state.NotebookViewRevision > 0
                && state.Game.RecipeProgressReadCount == 0
                && state.NotebookViews.SelectedRecipeId == 456
                && state.NotebookViews.SelectedAchievementId == 789);
        }));
        test("Notebook conditions merge across pages only flush on event and avoid duplicate disk writes", () => WithState((state, parts, root) =>
        {
            state.SwitchNotebookViewsForTests(root, 1);
            var store = parts.OpenNotebookViews(1);
            state.CaptureRecipeView(new("recipe", 5));
            state.CaptureGatheringView(new("gather")
            {
                IncludeSpecialSources = true
            });
            state.CaptureRetainerVentureView("retainer");
            state.SelectRecipeView(22);
            state.SelectAchievementView(33);
            state.BrowseAchievements(new("achievement"));
            Check(!File.Exists(store.FilePath));
            state.FlushNotebookViewState();
            var loaded = store.Load().Filter!;
            Check(loaded.Recipes.Text == "recipe" && loaded.Recipes.CraftJobs == 5 && loaded.Gathering.Text == "gather"
                && loaded.Gathering.IncludeSpecialSources
                && loaded.Achievements.Text == "achievement" && loaded.RetainerVentureText == "retainer" && loaded.SelectedRecipeId == 22
                && loaded.SelectedAchievementId == 33);
            var timestamp = DateTime.UtcNow.AddHours(-1);
            File.SetLastWriteTimeUtc(store.FilePath, timestamp);
            state.FlushNotebookViewState();
            Check(File.GetLastWriteTimeUtc(store.FilePath) == timestamp && !File.Exists(store.BackupPath));
            state.SelectRecipeView(null);
            state.SelectAchievementView(null);
            state.FlushNotebookViewState();
            Check(store.Load().Filter is { SelectedRecipeId: null, SelectedAchievementId: null });
        }));
        test("Achievement reward-item navigation clears the previous selected detail before saving new conditions", () => WithState((state, parts, root) =>
        {
            state.SwitchNotebookViewsForTests(root, 1);
            state.SelectAchievementView(33);
            state.FlushNotebookViewState();
            Check(!state.SearchAchievementsForItem(0));
            Check(state.SearchAchievementsForItem(44));
            Check(state.Page == WorkspacePage.Achievements
                && state.AchievementQuery.RewardItemId == 44
                && state.NotebookViews.SelectedAchievementId is null);
            state.FlushNotebookViewState();
            Check(parts.OpenNotebookViews(1).Load().Filter is
            { SelectedAchievementId: null, Achievements.RewardItemId: 44 });
        }));
        test("New related recipe action supersedes restored target without being consumed as restoration", () => WithState((state, parts, root) =>
        {
            parts.OpenNotebookViews(1).Save(new()
            {
                Recipes = new("old", CraftJobs: 1, OutputItemId: 20)
            });
            state.SwitchNotebookViewsForTests(root, 1);
            var restored = state.RestoredRecipeOutputRevision;
            Check(state.SearchRecipesForItem(10) && state.RecipeOutputFilterRevision != restored
                && state.NotebookViews.Recipes is { Text: "", CraftJobs: 255, Progress: RecipeProgressFilter.Any, OutputItemId: 10 });
            state.FlushNotebookViewState();
            Check(parts.OpenNotebookViews(1).Load().Filter!.Recipes.OutputItemId == 10);
            state.ClearRecipeOutputFilter();
            state.FlushNotebookViewState();
            Check(parts.OpenNotebookViews(1).Load().Filter!.Recipes.OutputItemId is null);
        }));
        test("Notebook role switch flushes old partition and replaces all three old queries", () => WithState((state, parts, root) =>
        {
            state.SwitchNotebookViewsForTests(root, 1);
            state.CaptureRecipeView(new("old", CraftJobs: 0, OutputItemId: 10));
            state.CaptureGatheringView(new("old"));
            state.CaptureRetainerVentureView("old-retainer");
            state.BrowseAchievements(new("old"));
            state.SwitchNotebookViewsForTests(root, 2);
            Check(state.NotebookViews == new NotebookViewState() && state.AchievementQuery.Text.Length == 0
                && state.RecipeQuery.Text.Length == 0 && state.RecipeOutputFilterItemId is null);
            Check(parts.OpenNotebookViews(1).Load().Filter is { Gathering.Text: "old", RetainerVentureText: "old-retainer" }
                && parts.OpenNotebookViews(2).Load().Filter is null);
            state.CaptureRecipeView(new("new"));
            state.SwitchNotebookViewsForTests(root, 1);
            Check(state.NotebookViews.Recipes.Text == "old" && state.NotebookViews.Recipes.CraftJobs == 0
                && state.NotebookViews.RetainerVentureText == "old-retainer"
                && parts.OpenNotebookViews(2).Load().Filter!.Recipes.Text == "new");
        }));
        test("Notebook captures reject old scope or changed owner before role loader runs", () => WithState((state, parts, root) =>
        {
            state.SwitchNotebookViewsForTests(root, 1);
            state.CaptureRecipeView(new("valid"));
            state.PersonalScopeRevision++;
            state.CaptureRecipeView(new("wrong scope"));
            state.PersonalScopeRevision--;
            state.ChangeNotebookOwnerWithoutLoading(2);
            state.CaptureGatheringView(new("wrong owner"));
            state.FlushNotebookViewState();
            var loaded = parts.OpenNotebookViews(1).Load().Filter!;
            Check(loaded.Recipes.Text == "valid" && loaded.Gathering.Text.Length == 0 && parts.OpenNotebookViews(2).Load().Filter is null);
        }));
        test("Notebook logout resets all page conditions and releases store references", () => WithState((state, parts, root) =>
        {
            state.SwitchNotebookViewsForTests(root, 1);
            state.CaptureRecipeView(new("old"));
            state.SwitchNotebookViewsForTests(root, 0);
            state.CaptureRecipeView(new("anonymous"));
            state.FlushNotebookViewState();
            Check(!state.NotebookViewRetainsStore && state.NotebookViews == new NotebookViewState()
                && parts.OpenNotebookViews(1).Load().Filter!.Recipes.Text == "old");
        }));
        test("Notebook invalid conditions preserve last valid values and deleted recipe tags are cleared", () => WithState((state, parts, root) =>
        {
            parts.OpenNotebookViews(1).Save(new()
            {
                Recipes = new(Tag: "deleted")
            });
            state.SwitchNotebookViewsForTests(root, 1);
            Check(state.NotebookViews.Recipes.Tag.Length == 0);
            state.CaptureRecipeView(new("valid"));
            state.CaptureRecipeView(new("invalid", MinLevel: 70, MaxLevel: 20));
            state.CaptureGatheringView(new("invalid", Jobs: (GatheringJobMask)8));
            state.FlushNotebookViewState();
            Check(parts.OpenNotebookViews(1).Load().Filter!.Recipes.Text == "valid"
                && state.NotebookViews.Gathering.Text.Length == 0);
        }));
        test("Notebook corrupt or future state does not block personal data and is not overwritten", () =>
        {
            foreach (var future in new[] { false, true })
                WithState((state, parts, root) =>
                {
                    parts.OpenCurrent(1).Save(new()
                    {
                        TagDefinitions = [new(Guid.NewGuid(), "保留")]
                    });
                    var store = parts.OpenNotebookViews(1);
                    store.Save(new());
                    var invalid = future ? File.ReadAllText(store.FilePath).Replace("\"schemaVersion\":1", "\"schemaVersion\":2") : "{";
                    File.WriteAllText(store.FilePath, invalid);
                    state.SwitchNotebookViewsForTests(root, 1);
                    state.CaptureRecipeView(new("new"));
                    state.FlushNotebookViewState();
                    Check(!state.NotebookViewRetainsStore && state.Personal.TagDefinitions.Single().Name == "保留"
                        && File.ReadAllText(store.FilePath) == invalid && state.NotebookViews == new NotebookViewState());
                });
        });
    }
}
