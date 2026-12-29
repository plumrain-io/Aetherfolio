using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

internal static class ItemDescriptionBoundaryTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Real workspace runs opted in descriptions in its existing background query and refreshes on toggle", () =>
        {
            var state = new Workspace();
            state.InitializeOptimizationHarness();
            try
            {
                var reads = 0;
                var uiThread = Environment.CurrentManagedThreadId;
                state.Game.NativeStructuresCompatible = false;
                state.Game.Description = id =>
                {
                    if (Environment.CurrentManagedThreadId == uiThread)
                        throw new InvalidOperationException("Description lookup ran on the calling thread.");
                    Interlocked.Increment(ref reads);
                    return id == 10 ? "湖中之王" : null;
                };
                state.Navigate(WorkspacePage.Catalog);
                state.Query = "之王";
                state.BrowseRegex = true;
                state.LoadItemCatalog();
                state.BrowseItems();
                state.Pump();
                Check(state.ItemResults.Total == 0 && reads == 0);
                state.SearchOptions = state.SearchOptions with
                {
                    IncludeDescription = true
                };
                state.BrowseItems();
                state.Pump();
                Check(state.Page == WorkspacePage.Catalog && state.ItemResults.Rows.Single().Item.Id == 10 && reads > 0);
                var completedReads = reads;
                for (var frame = 0; frame < 60; frame++)
                    state.Tick();
                Check(reads == completedReads);
                state.SearchOptions = state.SearchOptions with
                {
                    IncludeDescription = false
                };
                state.BrowseItems();
                state.Pump();
                Check(state.ItemResults.Total == 0 && reads == completedReads);
            }
            finally
            {
                state.DisposeOptimizationHarness();
            }
        });
    }

    private static void Check(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Description workspace assertion failed.");
    }
}
