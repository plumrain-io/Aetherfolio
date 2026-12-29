using System.Collections.Frozen;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public void RecipeSelectionSnapshotForTests(IReadOnlyList<RecipeBrowserRow> rows, bool busy = false, string? error = null)
        {
            RecipeResults = new(rows, rows.Count);
            recipeBrowseActive = true;
            recipeBrowseRequested = busy;
            RecipeQueryError = error;
        }

        public void AchievementSelectionSnapshotForTests(IReadOnlyList<AchievementEntry> rows, bool busy = false, string? error = null)
        {
            AchievementResults = new(rows, rows.Count);
            achievementsActive = true;
            achievementCatalogRequested = busy;
            AchievementError = error;
        }

        public void PublishSelectionCounterForTests(uint id, uint current, uint maximum)
        {
            achievementIds = new HashSet<uint> { id }.ToFrozenSet();
            PublishAchievementCounters([new(id, new(current, maximum, DateTimeOffset.UtcNow))]);
        }
    }
}

internal static class NotebookSelectionTests
{
    private static void Check(bool condition)
    {
        if (!condition)
        {
            throw new Exception("Notebook selection assertion failed.");
        }
    }

    private static RecipeBrowserRow Recipe(uint id = 22, string name = "灵银块")
        => new(id, new(44), name, 0, "锻铁匠", 50, 100, GoalProgress.Complete, RecipeKind.Standard, false);

    private static AchievementEntry Achievement(uint id = 33, string name = "采集成就")
        => new(id, name, "description", new(1, "kind", 1), new(2, "category", 1),
            0, 5, 44, "灵银块", "称号", []);

    private static void WithSelection(Action<Workspace, MainWindow, CharacterDataPartition, string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-notebook-selection-" + Guid.NewGuid().ToString("N"));
        var state = new Workspace();
        try
        {
            var partitions = new CharacterDataPartition(root);
            partitions.OpenNotebookViews(1).Save(new()
            {
                SelectedRecipeId = 22,
                SelectedAchievementId = 33
            });
            state.SwitchNotebookViewsForTests(root, 1);
            var ui = new MainWindow(state);
            ui.RestoreForTests();
            ui.goalsQueryDirty = false;
            run(state, ui, partitions, root);
        }
        finally
        {
            state.StopNotebookViewsForTests();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    public static void Register(Action<string, Action> test)
    {
        test("Closing recipe details clears live pending and persisted selection without changing the result snapshot", () => WithSelection((state, ui, parts, _) =>
        {
            state.RecipeSelectionSnapshotForTests([Recipe()]);
            ui.ReconcileRecipeForTests();
            var rows = ui.RecipeRowsForTests();
            ui.selectedRecipeHq = true;
            ui.suspendedRecipeId = 23;
            ui.CloseRecipeDetailForTests();
            Check(ui.selectedRecipeId == 0 && ui.suspendedRecipeId is null && !ui.selectedRecipeHq);
            Check(state.NotebookViews.SelectedRecipeId is null && ReferenceEquals(rows, ui.RecipeRowsForTests()));
            ui.ReconcileRecipeForTests();
            state.FlushNotebookViewState();
            Check(ui.selectedRecipeId == 0 && parts.OpenNotebookViews(1).Load().Filter!.SelectedRecipeId is null);
            state.RecipeSelectionSnapshotForTests([Recipe(), Recipe(23)]);
            ui.ReconcileRecipeForTests();
            Check(ui.selectedRecipeId == 0 && !ui.goalsQueryDirty);
        }));
        test("Master recipe record explanations preserve unknown facts and match local state column filtering", () => WithSelection((state, ui, _, _) =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            foreach (var locale in new[] { "zh-CN", "en-US" })
            {
                text.SetLocale(locale);
                var unknown = RecipeProgressLabel.Display(text, GoalProgress.Unknown, RecipeNotebookCategory.Master);
                Check(unknown == text.T("goals.masterRecordUnavailable") && unknown != "goals.masterRecordUnavailable");
                Check(RecipeProgressLabel.Hint(text, GoalProgress.Unknown, RecipeNotebookCategory.Master)
                    == text.T("goals.masterRecordUnavailableHint"));
                Check(RecipeProgressLabel.Display(text, GoalProgress.Complete, RecipeNotebookCategory.Master) == text.T("goals.complete"));
                Check(RecipeProgressLabel.Display(text, GoalProgress.Unknown, RecipeNotebookCategory.LevelBased) == text.T("goals.unknown"));
                Check(RecipeProgressLabel.Hint(text, GoalProgress.Complete, RecipeNotebookCategory.Master) is null);
                Check(text.T("goals.hideDetail") != "goals.hideDetail" && text.T("goals.knownStatusOnly") != "goals.knownStatusOnly");
            }
            var master = Recipe() with
            {
                Progress = GoalProgress.Unknown,
                NotebookCategory = RecipeNotebookCategory.Master
            };
            state.RecipeSelectionSnapshotForTests([master, Recipe(23)]);
            ui.recipeTable.SetFilter("state", state.Text.T("goals.masterRecordUnavailable"));
            Check(ui.RecipeRowsForTests().Single() == master && master.Progress == GoalProgress.Unknown);
            ui.recipeTable.SetFilter("state", state.Text.T("goals.complete"));
            Check(ui.RecipeRowsForTests().Single().RecipeId == 23);
        }));
        test("Direct ingredient filter narrows only existing recipe results with literal case insensitive substrings", () => WithSelection((state, ui, _, _) =>
        {
            RecipeBrowserRow[] rows =
            [
                Recipe() with { IngredientNames = ["灵银锭", "Maple Lumber"] },
                Recipe(23) with { IngredientNames = ["秘银锭"] },
                Recipe(24) with { IngredientNames = [] }
            ];
            state.RecipeSelectionSnapshotForTests(rows);
            ui.FilterIngredientsForTests(" 银锭 ");
            Check(ui.RecipeRowsForTests().Select(x => x.RecipeId).SequenceEqual([22u, 23u]));
            ui.FilterIngredientsForTests("PLE LUM");
            var first = ui.RecipeRowsForTests();
            Check(first.Select(x => x.RecipeId).SequenceEqual([22u]));
            Check(ReferenceEquals(first, ui.RecipeRowsForTests()) && ReferenceEquals(state.RecipeResults.Rows, rows)
                && !ui.goalsQueryDirty);
            ui.FilterIngredientsForTests(".*");
            Check(ui.RecipeRowsForTests().Count == 0);
            ui.FilterIngredientsForTests("");
            ui.recipeTable.SetFilter("recipe", "-灵银");
            Check(ui.RecipeRowsForTests().Count == 0);
            ui.recipeTable.SetFilter("recipe", "");
            Check(ui.RecipeRowsForTests().Count == 3);
            state.RecipeSelectionSnapshotForTests([Recipe(25) with { IngredientNames = ["Maple Lumber"] }]);
            ui.FilterIngredientsForTests("maple");
            Check(ui.RecipeRowsForTests().Single().RecipeId == 25);
        }));
        test("Recipe detail restoration waits for pending queries dirty filters and errors", () => WithSelection((state, ui, _, _) =>
        {
            state.RecipeSelectionSnapshotForTests([], busy: true);
            ui.ReconcileRecipeForTests();
            Check(ui.suspendedRecipeId == 22 && state.NotebookViews.SelectedRecipeId == 22);
            state.RecipeSelectionSnapshotForTests([], error: "search.invalidRegex");
            ui.ReconcileRecipeForTests();
            Check(ui.suspendedRecipeId == 22);
            state.RecipeSelectionSnapshotForTests([]);
            ui.goalsQueryDirty = true;
            ui.ReconcileRecipeForTests();
            Check(ui.suspendedRecipeId == 22);
            ui.goalsQueryDirty = false;
            state.RecipeSelectionSnapshotForTests([Recipe()]);
            ui.ReconcileRecipeForTests();
            Check(ui.selectedRecipeId == 22 && ui.suspendedRecipeId is null);
        }));

        test("Missing restored recipe is removed from the persisted view", () => WithSelection((state, ui, parts, _) =>
        {
            state.RecipeSelectionSnapshotForTests([Recipe(23)]);
            ui.ReconcileRecipeForTests();
            state.FlushNotebookViewState();
            Check(ui.selectedRecipeId == 0 && ui.suspendedRecipeId is null
                && parts.OpenNotebookViews(1).Load().Filter!.SelectedRecipeId is null);
        }));

        test("Recipe detail uses actual header filters even when no list is rendered", () => WithSelection((state, ui, _, _) =>
        {
            state.RecipeSelectionSnapshotForTests([Recipe()]);
            ui.recipeTable.SetFilter("job", "锻铁");
            ui.ReconcileRecipeForTests();
            Check(ui.selectedRecipeId == 22);
            ui.recipeTable.AcceptSortSpecs([new("level", 0, true)], dirty: true);
            ui.ReconcileRecipeForTests();
            Check(ui.selectedRecipeId == 22);
            ui.recipeTable.SetFilter("recipe", "-灵银");
            ui.ReconcileRecipeForTests();
            Check(ui.selectedRecipeId == 0 && state.NotebookViews.SelectedRecipeId is null);
        }));

        test("Achievement detail restoration waits for pending queries dirty filters and errors", () => WithSelection((state, ui, _, _) =>
        {
            state.AchievementSelectionSnapshotForTests([], busy: true);
            ui.ReconcileAchievementForTests();
            Check(ui.suspendedAchievementId == 33 && state.NotebookViews.SelectedAchievementId == 33);
            state.AchievementSelectionSnapshotForTests([], error: "search.invalidRegex");
            ui.ReconcileAchievementForTests();
            Check(ui.suspendedAchievementId == 33);
            state.AchievementSelectionSnapshotForTests([]);
            ui.achievementUiDirty = true;
            ui.ReconcileAchievementForTests();
            Check(ui.suspendedAchievementId == 33);
            ui.achievementUiDirty = false;
            var row = Achievement();
            state.AchievementSelectionSnapshotForTests([row]);
            ui.ReconcileAchievementForTests();
            Check(ReferenceEquals(ui.selectedAchievement, row) && ui.suspendedAchievementId is null);
        }));

        test("Missing restored achievement is removed from the persisted view", () => WithSelection((state, ui, parts, _) =>
        {
            state.AchievementSelectionSnapshotForTests([]);
            ui.ReconcileAchievementForTests();
            state.FlushNotebookViewState();
            Check(ui.selectedAchievement is null && ui.suspendedAchievementId is null
                && parts.OpenNotebookViews(1).Load().Filter!.SelectedAchievementId is null);
        }));

        test("Achievement refresh keeps selection through temporary empty rows then rebinds the latest row", () => WithSelection((state, ui, _, _) =>
        {
            var old = Achievement();
            state.AchievementSelectionSnapshotForTests([old]);
            ui.ReconcileAchievementForTests();
            state.AchievementSelectionSnapshotForTests([], busy: true);
            ui.ReconcileAchievementForTests();
            Check(ReferenceEquals(ui.selectedAchievement, old) && state.NotebookViews.SelectedAchievementId == 33);
            var updated = Achievement(name: "更新后的成就名");
            state.AchievementSelectionSnapshotForTests([updated]);
            ui.ReconcileAchievementForTests();
            Check(ReferenceEquals(ui.selectedAchievement, updated));
            state.AchievementSelectionSnapshotForTests([]);
            ui.ReconcileAchievementForTests();
            Check(ui.selectedAchievement is null && state.NotebookViews.SelectedAchievementId is null);
        }));

        test("Achievement detail uses actual reward header filtering without rendering the list", () => WithSelection((state, ui, _, _) =>
        {
            state.AchievementSelectionSnapshotForTests([Achievement()]);
            ui.achievementTable.SetFilter("reward", "灵银");
            ui.ReconcileAchievementForTests();
            Check(ui.selectedAchievement?.Id == 33);
            ui.achievementTable.SetFilter("reward", "-灵银");
            ui.ReconcileAchievementForTests();
            Check(ui.selectedAchievement is null && state.NotebookViews.SelectedAchievementId is null);
        }));

        test("Achievement completion table filters accept localized display text and preserve enum-name filters", () => WithSelection((state, ui, _, _) =>
        {
            state.AchievementSelectionSnapshotForTests([Achievement()]);
            state.PublishSelectionCounterForTests(33, 10, 10);
            foreach (var locale in new[] { "zh-CN", "en-US" })
            {
                state.Text.SetLocale(locale);
                ui.achievementTable.SetFilter("completion", state.Text.T("achievement.complete"));
                Check(ui.AchievementRowsForTests().Single().Id == 33);
                ui.achievementTable.SetFilter("completion", "Complete");
                Check(ui.AchievementRowsForTests().Single().Id == 33);
            }
        }));

        test("Stable notebook frames reuse both local projections and keep restored details", () => WithSelection((state, ui, _, _) =>
        {
            state.RecipeSelectionSnapshotForTests([Recipe()]);
            state.AchievementSelectionSnapshotForTests([Achievement()]);
            ui.ReconcileRecipeForTests();
            ui.ReconcileAchievementForTests();
            var recipes = ui.RecipeRowsForTests();
            var achievements = ui.AchievementRowsForTests();
            for (var frame = 0; frame < 120; frame++)
            {
                ui.ReconcileRecipeForTests();
                ui.ReconcileAchievementForTests();
                Check(ReferenceEquals(recipes, ui.RecipeRowsForTests())
                    && ReferenceEquals(achievements, ui.AchievementRowsForTests()));
            }
            Check(ui.selectedRecipeId == 22 && ui.selectedAchievement?.Id == 33);
        }));

        test("Published achievement counters invalidate local filters without replacing business rows", () => WithSelection((state, ui, _, _) =>
        {
            state.AchievementSelectionSnapshotForTests([Achievement()]);
            state.PublishSelectionCounterForTests(33, 1, 10);
            ui.achievementTable.SetFilter("counter", "-2");
            ui.ReconcileAchievementForTests();
            Check(ui.selectedAchievement?.Id == 33);
            var before = ui.AchievementRowsForTests();
            state.PublishSelectionCounterForTests(33, 2, 10);
            ui.ReconcileAchievementForTests();
            Check(ui.selectedAchievement is null && state.NotebookViews.SelectedAchievementId is null
                && ui.AchievementRowsForTests().Count == 0
                && !ReferenceEquals(before, ui.AchievementRowsForTests()));
            state.PublishSelectionCounterForTests(33, 10, 10);
            Check(state.CompletionFor(33) == AchievementCompletion.Complete
                && ui.AchievementRowsForTests().Count == 1);
        }));

        test("Related recipe navigation clears old detail before rendering or persisting the new target", () => WithSelection((state, _, parts, _) =>
        {
            Check(!state.SearchRecipesForItem(0) && state.NotebookViews.SelectedRecipeId == 22);
            Check(state.SearchRecipesForItem(44));
            state.FlushNotebookViewState();
            var saved = parts.OpenNotebookViews(1).Load().Filter!;
            Check(saved.SelectedRecipeId is null && saved.Recipes.OutputItemId == 44
                && state.Page == WorkspacePage.Goals);
        }));

        test("Role change releases the previous achievement row and pending detail IDs", () => WithSelection((state, ui, _, root) =>
        {
            state.AchievementSelectionSnapshotForTests([Achievement()]);
            ui.ReconcileAchievementForTests();
            state.SwitchNotebookViewsForTests(root, 2);
            ui.RestoreForTests();
            Check(ui.selectedAchievement is null && ui.suspendedAchievementId is null
                && ui.selectedRecipeId == 0 && ui.suspendedRecipeId is null);
        }));
    }
}
