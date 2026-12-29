using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

internal static class PageNavigationHistoryTests
{
    private static void Check(bool value, string reason)
    {
        if (!value)
            throw new Exception("Page navigation history: " + reason);
    }

    public static void Register(Action<string, Action> test)
    {
        test("Page history preserves back and forward positions and does not duplicate repeated visits", () =>
        {
            var history = PageNavigationHistory.Start(WorkspacePage.Overview)
                .Visit(WorkspacePage.Catalog).Visit(WorkspacePage.Goals);
            Check(history.Position == 2 && history.Previous == WorkspacePage.Catalog && history.Next is null,
                "new visits append stable page identities");
            Check(ReferenceEquals(history, history.Visit(WorkspacePage.Goals)), "same-page visits do not append");
            var back = history.Move(false)!;
            Check(back.Current == WorkspacePage.Catalog && back.Next == WorkspacePage.Goals
                && history.Current == WorkspacePage.Goals, "moving returns an independent immutable snapshot");
            Check(back.Move(true)!.Matches(history) && back.Move(false)!.Move(false) is null,
                "forward restores the original position and endpoints refuse movement");
        });

        test("New navigation after going back truncates the forward branch and history stays bounded", () =>
        {
            var history = PageNavigationHistory.Start(WorkspacePage.Overview)
                .Visit(WorkspacePage.Inventory).Visit(WorkspacePage.Goals).Move(false)!.Visit(WorkspacePage.Settings);
            Check(history.Pages.SequenceEqual(new[] { WorkspacePage.Overview, WorkspacePage.Inventory, WorkspacePage.Settings })
                && history.Next is null, "a new destination discards the old forward branch");
            var pages = Enum.GetValues<WorkspacePage>();
            for (var i = 0; i < 500; i++)
                history = history.Visit(pages[i % pages.Length]);
            Check(history.Pages.Count == PageNavigationHistory.Capacity && history.Position == PageNavigationHistory.Capacity - 1
                && history.Current == pages[499 % pages.Length], "only the last bounded page trail is retained");
            Check(ReferenceEquals(history, history.Visit((WorkspacePage)999)), "invalid targets do not mutate history");
        });

        test("History restore accepts stable page names and protects against malformed cursor and removed names", () =>
        {
            var names = new[] { "Overview", "Inventory", "Goals" };
            var restored = PageNavigationHistory.Restore(WorkspacePage.Inventory, names, 1);
            names[0] = "Settings";
            Check(restored.Previous == WorkspacePage.Overview && restored.Next == WorkspacePage.Goals,
                "the caller cannot mutate a restored snapshot");
            foreach (var input in new IReadOnlyList<string>?[] { null, [], ["1"], ["inventory"], ["Removed"],
                ["Overview", "Overview"], Enumerable.Repeat("Overview", PageNavigationHistory.Capacity + 1).ToArray(),
                ["Overview", null!] })
            {
                var bad = PageNavigationHistory.Restore(WorkspacePage.Inventory, input, 0);
                Check(bad.Current == WorkspacePage.Inventory && bad.Pages.Count == 1, "bad input falls back to the saved current page");
            }
            foreach (var cursor in new[] { -1, 99, 2 })
                Check(PageNavigationHistory.Restore(WorkspacePage.Inventory, ["Overview", "Inventory"], cursor).Pages.Count == 1,
                    "an invalid cursor cannot select another page");
            Check(PageNavigationHistory.Restore(WorkspacePage.Inventory, ["Overview", "Goals"], 1).Pages.Count == 1,
                "the history cursor must agree with the separately saved page");
        });

        test("History persistence preserves the forward branch and merges other global preferences", () =>
        {
            PluginPreferences? disk = null;
            var prefs = new PluginPreferencesState(() => disk, value => disk = value, (_, _) => { });
            var history = PageNavigationHistory.Start(WorkspacePage.Overview)
                .Visit(WorkspacePage.Catalog).Visit(WorkspacePage.Goals).Move(false)!;
            prefs.Navigation.Set(history.Current, true, 310, history);
            prefs.Privacy.SetMaskNames(true);
            prefs.ShowFloatingLauncher.Set(false);
            prefs.SavePrefix("bags");
            var restored = new PluginPreferencesState(() => disk, value => disk = value, (_, _) => { });
            Check(restored.Navigation.History.Matches(history) && restored.Navigation.History.Next == WorkspacePage.Goals,
                "reload resumes the cursor without discarding its forward branch");
            Check(restored.Navigation.Value.Collapsed && restored.Navigation.Value.Width == 310
                && restored.Privacy.MaskNames && !restored.ShowFloatingLauncher.Value && restored.ReadPrefix() == "bags",
                "history saves do not replace other user preferences");
            Check(disk!.NavigationPages.SequenceEqual(new[] { "Overview", "Catalog", "Goals" })
                && disk.NavigationPosition == 1, "only stable names and a bounded cursor go to disk");
        });

        test("History-only changes save once even when page and sidebar state are unchanged", () =>
        {
            var writes = 0;
            var prefs = new PluginPreferencesState(() => null, _ => writes++, (_, _) => { });
            var history = PageNavigationHistory.Start(WorkspacePage.Overview)
                .Visit(WorkspacePage.Goals).Visit(WorkspacePage.Overview);
            prefs.Navigation.Set(WorkspacePage.Overview, false, 260, history);
            prefs.Navigation.Set(WorkspacePage.Overview, false, 260, history);
            Check(writes == 1, "unchanged history is not written on later frames");
            var first = history.Move(false)!.Move(false)!;
            prefs.Navigation.Set(WorkspacePage.Overview, false, 260, first);
            Check(writes == 2 && prefs.Navigation.History.Next == WorkspacePage.Goals,
                "a new cursor saves even if the visible page is identical");
        });

        test("Bad history does not make ordinary configuration read-only or expose invalid routes", () =>
        {
            var saved = new PluginPreferences
            {
                MainWindowPage = "Goals",
                NavigationPages = ["1", "Goals"],
                NavigationPosition = 1,
                CatalogOwnedOnly = false,
                CopyItemNameOnDoubleClick = false
            };
            var prefs = new PluginPreferencesState(() => saved, value => saved = value, (_, _) => { });
            Check(prefs.Navigation.History.Pages.Count == 1 && prefs.Navigation.History.Current == WorkspacePage.Goals,
                "a damaged optional history falls back locally");
            prefs.Navigation.Set(WorkspacePage.Inventory, false, 280);
            Check(saved.MainWindowPage == "Inventory" && !saved.CatalogOwnedOnly && !saved.CopyItemNameOnDoubleClick,
                "other preferences remain writable and preserved");
        });

        test("History save failures keep the session trail and retry explicitly without breaking reporting boundaries", () =>
        {
            var fail = true;
            var writes = 0;
            var prefs = new PluginPreferencesState(() => null,
                _ =>
{
    writes++;
    if (fail)
        throw new IOException("test");
},
                (_, _) => throw new IOException("logger"));
            var history = PageNavigationHistory.Start(WorkspacePage.Overview).Visit(WorkspacePage.Inventory);
            prefs.Navigation.Set(history.Current, false, 260, history);
            Check(prefs.Navigation.History.Matches(history) && prefs.Navigation.ErrorKey == "preferences.saveFailed",
                "a persistence failure cannot undo current navigation");
            fail = false;
            prefs.Navigation.Set(history.Current, false, 260, history);
            prefs.Navigation.Set(history.Current, false, 260, history);
            Check(writes == 2 && prefs.Navigation.ErrorKey is null, "explicit retry succeeds and then deduplicates");
        });

        test("Future configuration versions keep navigation history read-only", () =>
        {
            var writes = 0;
            var prefs = new PluginPreferencesState(() => new() { Version = 99, NavigationPages = ["Catalog"] },
                _ => writes++, (_, _) => { });
            prefs.Navigation.Set(WorkspacePage.Goals, false, 260);
            Check(writes == 0 && prefs.Navigation.History.Current == WorkspacePage.Goals
                && prefs.Navigation.ErrorKey == "preferences.readOnly", "session navigation never overwrites a future configuration");
        });

        test("Workspace history uses the same typed item routing as sidebar and contextual links", () =>
        {
            var state = new Workspace();
            state.Navigate(WorkspacePage.Inventory);
            state.Navigate(WorkspacePage.Catalog);
            state.Navigate(WorkspacePage.Goals);
            Check(state.MoveNavigationHistory(false) && state.Page == WorkspacePage.Catalog
                && state.BrowseScope == ItemBrowseScope.Catalog, "back enters the exact catalog route");
            Check(state.MoveNavigationHistory(false) && state.Page == WorkspacePage.Inventory
                && state.BrowseScope == ItemBrowseScope.Inventory, "another back enters the inventory scope");
            Check(state.MoveNavigationHistory(true) && state.Page == WorkspacePage.Catalog
                && state.BrowseScope == ItemBrowseScope.Catalog, "forward keeps page and scope together");
            state.Navigate(WorkspacePage.Achievements);
            Check(!state.MoveNavigationHistory(true) && state.NavigationHistory.Next is null,
                "a contextual new route clears only the forward branch");
            Check(state.Game.ProgressRequests == 0, "history does not request native achievement progress");
        });

        test("Workspace restores history without adding a synthetic startup page or replaying native actions", () =>
        {
            var state = new Workspace();
            var history = PageNavigationHistory.Restore(WorkspacePage.Catalog, ["Goals", "Catalog", "Inventory"], 1);
            state.RestoreNavigationHistory(history);
            Check(state.Page == WorkspacePage.Catalog && state.BrowseScope == ItemBrowseScope.Catalog
                && state.NavigationHistory.Matches(history), "startup restores the exact stored cursor");
            Check(state.MoveNavigationHistory(true) && state.Page == WorkspacePage.Inventory
                && state.MoveNavigationHistory(false) && state.Page == WorkspacePage.Catalog,
                "the restored forward branch remains usable");
            Check(state.Game.ProgressRequests == 0, "restoring static page IDs has no native command side effects");
        });
    }
}
