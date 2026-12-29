using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public HashSet<uint> SelectedRecipes { get; } = [];
        public HashSet<ItemKey> DirectPurchase { get; } = [];
        public long RecipeSelectionRevision
        {
            get; private set;
        }
        public void SetProgressForPlanning(bool ready, bool running = false)
        {
            RecipeProgressReady = ready;
            RecipeProgressInProgress = running;
        }
        public IReadOnlyList<RecipeBrowserRow> PlanningRows { get; set; } = [];
        public IReadOnlyList<RecipeBrowserRow>? BrowserRowsOverride
        {
            get; set;
        }
        public IReadOnlyList<RecipeBrowserRow> RecipeBrowserRows() => BrowserRowsOverride ?? PlanningRows;
        public int PlanInvalidations
        {
            get; private set;
        }
        public int PlanBuilds
        {
            get; private set;
        }
        public void InvalidatePlan()
        {
            Plan = null;
            PlanInvalidations++;
        }
        public void BuildPlan() => PlanBuilds++;
        private IEnumerable<RecipeGoal> CurrentRecipeGoals() => PlanningRows.Select(x => new RecipeGoal(x.RecipeId, x.Output, 1, x.Progress));
        public void ReconcilePlanning() => PruneCompletedTargets();
        public PersonalDataStore OpenPlanningCharacter(string root, ulong owner)
        {
            SetProgressForPlanning(true);
            session.Observe(owner != 0, owner != 0, owner);
            partitions = new(root);
            store = partitions.OpenCurrent(owner);
            Personal = store.Load().Data;
            CanSave = true;
            RestorePlanningSelection();
            return store;
        }
    }
}

static class PlanningSelectionBoundaryTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Planning selection boundary assertion failed.");
    }
    private static RecipeBrowserRow Row(uint id, GoalProgress progress = GoalProgress.Incomplete)
        => new(id, new(id + 1000), "材料", 0, "木工", 1, 1, progress, RecipeKind.Standard, true);
    private static void WithState(Action<Workspace, PersonalDataStore, string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-planning-boundary-" + Guid.NewGuid().ToString("N"));
        var state = new Workspace { PlanningRows = [Row(100), Row(200), Row(300)] };
        try
        {
            var store = state.OpenPlanningCharacter(root, 1);
            run(state, store, root);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
    public static void Register(Action<string, Action> test)
    {
        test("Planning selection saves and restores per character without losing policies", () => WithState((state, store, root) =>
        {
            state.Personal.GetOrCreate(new(10)).Note = "保留";
            state.SetRecipeTargets([100, 200], true);
            state.SetDirectPurchase(new(10, true), true);
            Check(state.PlanBuilds == 1 && state.PlanInvalidations >= 3);
            Check(store.Load().Data.RecipeTargets.SequenceEqual([100u, 200u]));
            state.OpenPlanningCharacter(root, 2);
            Check(state.SelectedRecipes.Count == 0 && state.DirectPurchase.Count == 0);
            state.SetRecipeTargets([300], true);
            state.OpenPlanningCharacter(root, 1);
            Check(state.SelectedRecipes.SetEquals([100, 200]) && state.DirectPurchase.SetEquals([new ItemKey(10, true)]));
            state.ClearRecipeTargets();
            var saved = store.Load().Data;
            Check(saved.RecipeTargets.Count == 0 && saved.DirectPurchaseItems.Count == 0 && saved.Items.Single().Note == "保留");
        }));
        test("Unknown locked and missing recipes survive restoration and reconciliation", () => WithState((state, store, root) =>
        {
            state.SetRecipeTargets([100, 200, 300], true);
            state.PlanningRows = [Row(100, GoalProgress.Unknown), Row(200, GoalProgress.Locked)];
            state.OpenPlanningCharacter(root, 1);
            state.ReconcilePlanning();
            Check(state.SelectedRecipes.SetEquals([100, 200, 300]));
            state.PlanningRows = [Row(100, GoalProgress.Complete), Row(200, GoalProgress.Unknown)];
            state.ReconcilePlanning();
            Check(state.SelectedRecipes.SetEquals([200, 300]) && store.Load().Data.RecipeTargets.SequenceEqual([200u, 300u]));
        }));
        test("Future planning file refuses write while preserving in-memory selection and revision", () => WithState((state, store, _) =>
        {
            state.SetRecipeTargets([100], true);
            var original = state.Personal;
            var revision = state.RecipeSelectionRevision;
            const string future = """{"schemaVersion":999}""";
            File.WriteAllText(store.FilePath, future);
            state.SetRecipeTargets([200], true);
            state.SetDirectPurchase(new(10), true);
            state.ClearRecipeTargets();
            Check(ReferenceEquals(original, state.Personal) && state.SelectedRecipes.SetEquals([100]) && state.DirectPurchase.Count == 0);
            Check(state.RecipeSelectionRevision == revision && state.FailureCount == 3 && File.ReadAllText(store.FilePath) == future);
        }));
        test("Planning write gates preserve persisted choices and progress gates reject unsafe selection", () => WithState((state, store, _) =>
        {
            state.SetRecipeTargets([100], true);
            var before = File.ReadAllText(store.FilePath);
            state.PolicyDirty = true;
            state.SetRecipeTargets([200], true);
            state.SetDirectPurchase(new(10), true);
            state.ClearRecipeTargets();
            Check(state.NoticeKey == "goals.saveUnavailable");
            state.PolicyDirty = false;
            state.CanSave = false;
            state.ClearRecipeTargets();
            state.CanSave = true;
            state.PauseForQuick();
            state.ClearRecipeTargets();
            state.ResumeForQuick();
            state.SetProgressForPlanning(false);
            state.SetRecipeTargets([200], true);
            state.SetProgressForPlanning(true);
            state.SetProgressForPlanning(true, true);
            state.SetRecipeTargets([200], true);
            state.SetProgressForPlanning(true);
            state.PlanningRows = [Row(200, GoalProgress.Unknown), Row(300, GoalProgress.Complete)];
            state.SetRecipeTargets([200, 300], true);
            state.LogoutForLinks();
            state.ClearRecipeTargets();
            state.SetDirectPurchase(new(10), true);
            Check(state.SelectedRecipes.SetEquals([100]) && state.DirectPurchase.Count == 0 && File.ReadAllText(store.FilePath) == before);
            Check(state.FailureCount == 0);
        }));
    }
}
