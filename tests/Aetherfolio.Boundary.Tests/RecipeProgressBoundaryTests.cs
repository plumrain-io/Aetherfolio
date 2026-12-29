using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Game
{
    public enum RecipeCompletion
    {
        Unknown, Incomplete, Complete, Locked
    }
    public enum RecipeProgressChunkStatus
    {
        Unavailable, InProgress, Complete
    }
    public sealed record ProgressRecipe(bool IsFirstCraftCandidate, RecipeCompletion Completion)
    {
        public Aetherfolio.Core.Recipe Definition { get; init; } = null!;
        public uint Id
        {
            get; init;
        }
    }
    public partial class LocalGameData
    {
        public IReadOnlyList<ProgressRecipe> Recipes { get; set; } = [new(true, RecipeCompletion.Unknown)];
        public int RecipeCatalogRevision
        {
            get; set;
        }
        public bool IsRuntimeReady { get; set; } = true;
        public int RecipeProgressReadCount
        {
            get; private set;
        }
        public string? LastError => null;
        public Queue<RecipeProgressChunkStatus> ProgressChunks { get; } = new();
        public void InvalidateRecipeProgress() => RecipeProgressReadCount = 0;
        public RecipeProgressChunkStatus RefreshRecipeProgress()
        {
            RecipeProgressReadCount++;
            return ProgressChunks.TryDequeue(out var result) ? result : RecipeProgressChunkStatus.Complete;
        }
    }
}

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        private bool progressRequested;
        public int RecipeLoadRequests
        {
            get; private set;
        }
        public void LoadRecipes()
        {
            recipeCatalogRequested = true;
            progressRequested = true;
            RecipeLoadRequests++;
        }
        public void TickProgress() => UpdateRecipeProgress();
        public void QueueAutomaticProgress() => progressRequested = true;
        public void DeferAutomaticProgress() => inventoryRefresh.SetActivity(DateTimeOffset.UtcNow, true);
        public void ResetProgressForSession() => ResetRecipeProgressState(false);
    }
}

static class RecipeProgressBoundaryTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Recipe progress boundary assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Manual progress refresh crosses production suppression for every batch and then restores it", () =>
        {
            var state = new Workspace();
            state.DeferAutomaticProgress();
            state.QueueAutomaticProgress();
            state.TickProgress();
            Check(state.Game.RecipeProgressReadCount == 0 && state.RecipeProgressPending);
            state.Game.ProgressChunks.Enqueue(RecipeProgressChunkStatus.InProgress);
            state.Game.ProgressChunks.Enqueue(RecipeProgressChunkStatus.Complete);
            state.RefreshRecipeProgress();
            state.TickProgress();
            Check(state.RecipeProgressInProgress && state.Game.RecipeProgressReadCount == 1);
            state.TickProgress();
            Check(state.RecipeProgressReady && !state.RecipeProgressInProgress);
            state.QueueAutomaticProgress();
            state.TickProgress();
            Check(state.Game.RecipeProgressReadCount == 2 && state.RecipeProgressPending);
        });
        test("Manual progress waits for runtime readiness and cannot cross a session reset", () =>
        {
            var state = new Workspace();
            state.DeferAutomaticProgress();
            state.Game.IsRuntimeReady = false;
            state.RefreshRecipeProgress();
            state.TickProgress();
            Check(state.Game.RecipeProgressReadCount == 0 && state.RecipeProgressPending);
            state.Game.IsRuntimeReady = true;
            state.TickProgress();
            Check(state.RecipeProgressReady);
            state.RefreshRecipeProgress();
            state.ResetProgressForSession();
            state.QueueAutomaticProgress();
            state.TickProgress();
            Check(state.Game.RecipeProgressReadCount == 1 && !state.RecipeProgressReady);
        });
        test("Unavailable manual progress clears its bypass and reports failure rather than unrequested state", () =>
        {
            var state = new Workspace();
            state.DeferAutomaticProgress();
            state.Game.ProgressChunks.Enqueue(RecipeProgressChunkStatus.Unavailable);
            state.RefreshRecipeProgress();
            state.TickProgress();
            Check(state.RecipeProgressFailed && !state.RecipeProgressPending && !state.RecipeProgressInProgress);
            state.QueueAutomaticProgress();
            state.TickProgress();
            Check(state.Game.RecipeProgressReadCount == 1);
        });
        test("Paused and disposed workspaces do not accept manual progress requests", () =>
        {
            foreach (var dispose in new[] { false, true })
            {
                var state = new Workspace();
                state.StopForLinks(dispose);
                state.RefreshRecipeProgress();
                Check(!state.RecipeProgressPending);
            }
        });
        test("A pending manual progress batch cannot run while paused or after disposal", () =>
        {
            foreach (var dispose in new[] { false, true })
            {
                var state = new Workspace();
                state.RefreshRecipeProgress();
                state.StopForLinks(dispose);
                state.TickProgress();
                Check(state.Game.RecipeProgressReadCount == 0);
            }
        });
    }
}
