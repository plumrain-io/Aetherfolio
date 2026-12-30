using Aetherfolio.Core;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

namespace Aetherfolio.UI
{
    // 不初始化ImGui；只提供主窗字段，直接链接产品的恢复/捕获投影。
    public sealed partial class MainWindow(Workspace workspace)
    {
        private readonly Workspace state = workspace;
        private RecipeBrowserViewModel recipePage => state.RecipePage;
        public string gatheringNotebookQuery = "", gatheringNotebookMapLabel = "";
        public string retainerVentureQuery = "";
        public RetainerVentureQuery? retainerVenturePageQuery;
        public bool achievementUiInitialized;
        public uint? suspendedAchievementId;
        public AchievementEntry? selectedAchievement;
        public bool achievementUiDirty;
        public readonly LocalTableStateModel recipeTable = new(), achievementTable = new();
        private readonly LocalTableProjection<GatheringNotebookFact> gatheringNotebookProjection = new();
        public int gatheringNotebookMinLevel, gatheringNotebookMaxLevel, gatheringNotebookStateFilter;
        public bool gatheringNotebookIncludeSpecialSources;
        public readonly HashSet<uint> gatheringNotebookJobs = [];
        internal JobFilterSelection recipeJobFilter = JobFilterSelection.Create(JobFilterScope.Crafting,
            Enumerable.Range(0, 8).Select(x => new JobFilterChoice((uint)x, (uint)x + 8)));
        internal readonly IntegerRangeDraft recipeLevels = new(), gatheringNotebookLevelDraft = new();
        public string goalsQuery
        {
            get => recipePage.Text; set => recipePage.Text = value;
        }
        public string goalsTag
        {
            get => recipePage.Tag; set => recipePage.Tag = value;
        }
        public bool goalsRegex
        {
            get => recipePage.Regex; set => recipePage.Regex = value;
        }
        public bool goalsIncludeUnknown
        {
            get => recipePage.IncludeUnknown; set => recipePage.IncludeUnknown = value;
        }
        public bool recipeJobsInitialized => recipePage.JobsInitialized;
        public bool goalsBrowserInitialized => recipePage.Initialized;
        public bool goalsQueryDirty
        {
            get => recipePage.Dirty; set => recipePage.Dirty = value;
        }
        public int goalsProgressFilter => recipePage.Progress;
        public int goalsKindFilter => recipePage.Kind;
        public int goalsNotebookFilter => recipePage.Notebook;
        public int goalsMinLevel => recipePage.MinimumLevel;
        public int goalsMaxLevel => recipePage.MaximumLevel;
        public int goalsSort => recipePage.Sort;
        public uint selectedRecipeId
        {
            get => recipePage.SelectedId; set => recipePage.SelectedId = value;
        }
        public bool selectedRecipeHq
        {
            get => recipePage.SelectedHq; set => recipePage.SelectedHq = value;
        }
        public uint? suspendedRecipeId
        {
            get => recipePage.SuspendedId; set => recipePage.SuspendedId = value;
        }
        public HashSet<uint> goalsCraftTypes => recipePage.CraftTypes;
        public ItemTypeFilter goalsOutputType
        {
            get => recipePage.OutputType; set => recipePage.OutputType = value;
        }
        public DateTimeOffset goalsQueryDue => recipePage.Due;
        public long observedRecipeOutputFilterRevision => recipePage.OutputFilterRevision;
        public (uint Selected, uint? Pending) RecipeSelectionForTests() => (selectedRecipeId, suspendedRecipeId);
        public uint? AchievementSelectionForTests() => suspendedAchievementId;
        public GatheringMapKey? gatheringNotebookMap;
        public GatheringJobMask? gatheringNotebookAvailableJobs;
        public bool gatheringNotebookSelectionRestored;
        public GatheringNotebookQuery? gatheringNotebookFilter;
        internal JobFilterSelection gatheringNotebookJobOptions = JobFilterSelection.Create(JobFilterScope.Gathering, []);
        public void RestoreForTests() => RestoreNotebookViews();
        public void BindGatheringJobsForTests(GatheringJobMask jobs) => ApplyGatheringJobOptions(jobs);
        public RecipeViewFilter CapturedForTests() => CurrentRecipeView();
        public void ReconcileRecipeForTests() => ReconcileRecipeSelection();
        public void CloseRecipeDetailForTests() => CloseRecipeDetail();
        public void ReconcileAchievementForTests() => ReconcileAchievementSelection();
        public IReadOnlyList<RecipeBrowserRow> RecipeRowsForTests() => RecipeTableRows();
        public void FilterIngredientsForTests(string text) => SetRecipeIngredientFilter(text);
        public IReadOnlyList<AchievementEntry> AchievementRowsForTests() => AchievementTableRows();
        private string T(string key, object? arguments = null) => state.Text.T(key, arguments);
        private static string AchievementStatusKey(AchievementCompletion status) => status switch
        {
            AchievementCompletion.Complete => "achievement.complete",
            AchievementCompletion.Incomplete => "achievement.incomplete",
            _ => "achievement.unknown"
        };
        public string AchievementScopeForTests() => AchievementResultScopeText();
        public bool GatheringTimeFilterMatchesForTests(GatheringNotebookFact row, string filter)
            => LocalTableQuery.MatchesFilter(Infrastructure.GatheringScheduleText.FilterText(row.Sources, state.Text), filter);
    }
}

static class NotebookViewUiTests
{
    private static void Check(bool value, string? reason = null)
    {
        if (!value)
            throw new Exception(reason ?? "Notebook UI projection assertion failed.");
    }
    private static void WithState(Action<Workspace, CharacterDataPartition, string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-notebook-ui-" + Guid.NewGuid().ToString("N"));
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
        test("Achievement and gathering filters also match localized visible status and ET labels", () => WithState((state, _, _) =>
        {
            var ui = new MainWindow(state);
            var achievements = new[]
            {
                new AchievementEntry(1, "Alpha", "", new(1, "kind", 1), new(2, "category", 1), 0, 1, 0, "", "", []),
                new AchievementEntry(2, "Beta", "", new(1, "kind", 1), new(2, "category", 1), 0, 1, 0, "", "", []),
                new AchievementEntry(3, "Gamma", "", new(1, "kind", 1), new(2, "category", 1), 0, 1, 0, "", "", [])
            };
            state.AchievementSelectionSnapshotForTests(achievements);
            state.PublishSelectionCounterForTests(1, 1, 1);
            var timed = new ItemGatheringSource(3, 4, 5, 6, "test", "test", 1, null, null, 0,
                false, false, null, default, GatheringSchedule.Create(GatheringScheduleKind.Timed, [new(480, 120)]));
            var fact = new GatheringNotebookFact(3, "Sample", [timed], default);
            foreach (var locale in new[] { "zh-CN", "en-US" })
            {
                state.Text.SetLocale(locale);
                ui.achievementTable.ClearFilters();
                ui.achievementTable.SetFilter("completion", state.Text.T("achievement.complete"));
                Check(ui.AchievementRowsForTests().Select(x => x.Id).SequenceEqual(new uint[] { 1 }),
                    $"{locale}: visible achievement completion text did not match.");
                ui.achievementTable.SetFilter("completion", "Complete");
                Check(ui.AchievementRowsForTests().Select(x => x.Id).SequenceEqual(new uint[] { 1 }),
                    $"{locale}: the prior completion filter key stopped matching.");
                foreach (var filter in new[] { "08–10", "08-10", "08 - 10", "08 – 10", "08 10" })
                    Check(ui.GatheringTimeFilterMatchesForTests(fact, filter),
                        $"{locale}: ET period did not match {filter}.");
                Check(ui.GatheringTimeFilterMatchesForTests(fact, "Timed:0480/120"),
                    $"{locale}: the prior gathering schedule key stopped matching.");
            }
        }));

        test("Achievement range text distinguishes page-query results from header projection", () => WithState((state, _, _) =>
        {
            var ui = new MainWindow(state);
            state.AchievementSelectionSnapshotForTests(
            [
                new(1, "Alpha", "", new(1, "kind", 1), new(2, "category", 1), 0, 1, 0, "", "", []),
                new(2, "Beta", "", new(1, "kind", 1), new(2, "category", 1), 0, 1, 0, "", "", []),
                new(3, "Gamma", "", new(1, "kind", 1), new(2, "category", 1), 0, 1, 0, "", "", [])
            ]);
            ui.achievementTable.SetFilter("name", "Beta");
            var scope = ui.AchievementScopeForTests();
            Check(scope.Contains("页面查询 3 项", StringComparison.Ordinal)
                && scope.Contains("投影显示 1 项", StringComparison.Ordinal),
                "The status line must distinguish query and displayed projection counts.");
            Check(state.AchievementResults.Rows.Count == 3,
                "Describing header projection must not change the page-query operation set.");
        }));

        test("Notebook UI restores complete recipe conditions and gathering map jobs state and ranges", () => WithState((state, parts, root) =>
        {
            parts.OpenCurrent(1).Save(new()
            {
                TagDefinitions = [new(Guid.NewGuid(), "材料")]
            });
            var filter = new RecipeViewFilter("灵银", 0b10000001, 30, 70, RecipeProgressFilter.Craftable, RecipeKind.Expert,
                false, false, RecipeSort.ItemLevel, "材料", new(4, "装备", true), 10,
                Notebook: RecipeNotebookFilter.Special, IngredientText: "灵银矿", SpecialSection: new(2, 1045));
            parts.OpenNotebookViews(1).Save(new()
            {
                Recipes = filter,
                Gathering = new("矿", new(200, 300), GatheringCompletion.Unknown, 20, 80, GatheringJobMask.Miner)
                {
                    IncludeSpecialSources = true
                },
                RetainerVentureText = "lyinkuai",
                SelectedRecipeId = 456,
                SelectedAchievementId = 789
            });
            state.SwitchNotebookViewsForTests(root, 1);
            var ui = new MainWindow(state);
            ui.retainerVentureQuery = "stale";
            ui.retainerVenturePageQuery = new("stale");
            ui.RestoreForTests();
            Check(ui.CapturedForTests() == filter && ui.goalsCraftTypes.SetEquals(new uint[] { 0, 7 })
                && ui.recipeJobsInitialized && ui.goalsQueryDirty && !ui.goalsBrowserInitialized
                && ui.goalsQueryDue == DateTimeOffset.MinValue
                && ui.RecipeSelectionForTests() == (0u, (uint?)456) && ui.AchievementSelectionForTests() == 789);
            Check(ui.retainerVentureQuery == "lyinkuai" && ui.retainerVenturePageQuery is null);
            Check(ui.gatheringNotebookMap == new GatheringMapKey(200, 300) && ui.gatheringNotebookMapLabel.Length == 0
                && ui.gatheringNotebookJobs.SetEquals(new uint[] { 0 }) && ui.gatheringNotebookStateFilter == 3
                && ui.gatheringNotebookMinLevel == 20 && ui.gatheringNotebookMaxLevel == 80
                && ui.gatheringNotebookIncludeSpecialSources
                && ui.gatheringNotebookSelectionRestored && ui.gatheringNotebookFilter is null && !ui.achievementUiInitialized);
            ui.BindGatheringJobsForTests(GatheringJobMask.All);
            Check(ui.gatheringNotebookJobs.SetEquals(new uint[] { 0 }));
        }));
        test("Recipe direct material edits persist locally without resubmitting business search or leaking across roles", () => WithState((state, parts, root) =>
        {
            state.SwitchNotebookViewsForTests(root, 1);
            var ui = new MainWindow(state);
            ui.RestoreForTests();
            var before = state.RecipeQuery;
            ui.FilterIngredientsForTests("灵银矿");
            Check(ReferenceEquals(state.RecipeQuery, before) && state.NotebookViews.Recipes.IngredientText == "灵银矿");
            state.FlushNotebookViewState();
            Check(parts.OpenNotebookViews(1).Load().Filter!.Recipes.IngredientText == "灵银矿");
            state.SwitchNotebookViewsForTests(root, 2);
            ui.RestoreForTests();
            Check(ui.CapturedForTests().IngredientText == "");
            state.SwitchNotebookViewsForTests(root, 1);
            ui.RestoreForTests();
            Check(ui.CapturedForTests().IngredientText == "灵银矿");
            Check(state.SearchRecipesForItem(10) && state.NotebookViews.Recipes.IngredientText == "");
        }));
        test("Notebook UI restores the new non-tracked filter separately from previous incomplete and unknown choices", () => WithState((state, parts, root) =>
        {
            parts.OpenNotebookViews(1).Save(new()
            {
                Gathering = new(Completion: GatheringCompletion.NotTracked)
            });
            parts.OpenNotebookViews(2).Save(new()
            {
                Gathering = new(Completion: GatheringCompletion.Incomplete)
            });
            var ui = new MainWindow(state);
            state.SwitchNotebookViewsForTests(root, 1);
            ui.RestoreForTests();
            Check(ui.gatheringNotebookStateFilter == 4);
            state.SwitchNotebookViewsForTests(root, 2);
            ui.RestoreForTests();
            Check(ui.gatheringNotebookStateFilter == 1);
        }));
        test("Notebook UI preserves deliberate clear job selections instead of restoring defaults", () => WithState((state, parts, root) =>
        {
            parts.OpenNotebookViews(1).Save(new()
            {
                Recipes = new(CraftJobs: 0),
                Gathering = new(Jobs: GatheringJobMask.None, Completion: GatheringCompletion.Complete)
            });
            state.SwitchNotebookViewsForTests(root, 1);
            var ui = new MainWindow(state);
            ui.RestoreForTests();
            Check(ui.CapturedForTests().CraftJobs == 0 && ui.recipeJobsInitialized && ui.gatheringNotebookJobs.Count == 0
                && ui.gatheringNotebookSelectionRestored && ui.gatheringNotebookStateFilter == 2
                && !ui.gatheringNotebookIncludeSpecialSources);
            ui.BindGatheringJobsForTests(GatheringJobMask.All);
            ui.BindGatheringJobsForTests(GatheringJobMask.Miner | GatheringJobMask.Botanist);
            Check(ui.gatheringNotebookJobs.Count == 0);
        }));
        test("Notebook UI restores once per scope so live editing survives frames and role changes reset it", () => WithState((state, parts, root) =>
        {
            parts.OpenNotebookViews(1).Save(new()
            {
                Recipes = new("old")
            });
            parts.OpenNotebookViews(2).Save(new()
            {
                Recipes = new("new")
            });
            state.SwitchNotebookViewsForTests(root, 1);
            var ui = new MainWindow(state);
            ui.RestoreForTests();
            ui.goalsQuery = "editing";
            ui.RestoreForTests();
            Check(ui.goalsQuery == "editing");
            state.SwitchNotebookViewsForTests(root, 2);
            ui.RestoreForTests();
            Check(ui.goalsQuery == "new");
            state.SwitchNotebookViewsForTests(root, 0);
            ui.RestoreForTests();
            Check(ui.goalsQuery.Length == 0 && ui.CapturedForTests().CraftJobs == 255);
        }));
        test("Notebook UI does not consume a fresh related recipe action as an already restored target", () => WithState((state, parts, root) =>
        {
            parts.OpenNotebookViews(1).Save(new()
            {
                Recipes = new("old", OutputItemId: 20)
            });
            state.SwitchNotebookViewsForTests(root, 1);
            Check(state.SearchRecipesForItem(10));
            var ui = new MainWindow(state);
            ui.RestoreForTests();
            Check(ui.observedRecipeOutputFilterRevision == state.RestoredRecipeOutputRevision
                && ui.observedRecipeOutputFilterRevision != state.RecipeOutputFilterRevision
                && ui.CapturedForTests().OutputItemId == 10 && ui.goalsQuery.Length == 0);
        }));
    }
}
