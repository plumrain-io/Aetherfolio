using System.Text.Json;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

internal static class AchievementRefreshTests
{
    private static void Check(bool value, string reason)
    {
        if (!value)
            throw new Exception("Achievement refresh: " + reason);
    }

    private static Workspace Open(int count = 1, bool completionAvailable = true)
    {
        var state = new Workspace();
        state.Game.AchievementCatalog = _ => Enumerable.Range(1, count)
            .Select(x => AchievementBoundaryTests.Row((uint)x)).ToArray();
        state.Game.Completion = _ => AchievementCompletion.Incomplete;
        state.Game.CompletionAvailable = completionAvailable;
        state.Navigate(WorkspacePage.Achievements);
        state.SetAchievementsActive(true);
        state.PumpAchievements();
        return state;
    }

    private static DateTimeOffset Now() => DateTimeOffset.UtcNow.AddSeconds(1);

    private static void Query(Workspace state, uint id, uint current, uint maximum, DateTimeOffset now)
    {
        state.RequestAchievementCounter(id);
        state.TickAchievements(now);
        if (state.Game.UseProgressHook)
            state.Game.EnqueueAchievementProgress(id, current, maximum);
        else
            state.Game.ProgressSample = new(AchievementProgressState.Loaded, id, current, maximum);
        state.TickAchievements(now.AddMilliseconds(50));
    }

    public static void Register(Action<string, Action> test)
    {
        test("Cached incomplete counters remain eligible for explicit batch refresh", () =>
        {
            var state = Open();
            var now = Now();
            try
            {
                Query(state, 1, 7, 10, now);
                Check(state.CounterFor(1)?.Current == 7 && state.AchievementCounterBatchRequestBlock is null,
                    "cached progress must not disable the batch button");
                Check(state.RequestAchievementCounters([1, 1, 999]), "a cached incomplete row can be queued again");
                Check(state.AchievementCounterBatchTotal == 1, "invalid and duplicate IDs are excluded");
                state.TickAchievements(now.AddSeconds(1));
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 8, 10);
                state.TickAchievements(now.AddSeconds(1).AddMilliseconds(50));
                Check(state.Game.ProgressRequests == 2 && state.CounterFor(1)?.Current == 8
                    && state.AchievementCounterBatchRequestBlock is null, "the new reply replaces the cached count");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Matching full counters update completion and exports through both reply paths", () =>
        {
            foreach (var hook in new[] { false, true })
            {
                var state = Open();
                var now = Now();
                try
                {
                    state.Game.UseProgressHook = hook;
                    Query(state, 1, 100, 100, now);
                    Check(state.CompletionFor(1) == AchievementCompletion.Complete
                        && state.CounterFor(1)?.Current == 100, "the detail and table share the same completed state");
                    Check(state.Game.Completion(1) == AchievementCompletion.Incomplete,
                        "the stale bitmap does not defeat the newer full counter");
                    using var export = JsonDocument.Parse(state.ExportAchievements(false)!);
                    var row = export.RootElement.GetProperty("rows")[0];
                    Check(row.GetProperty("completion").GetString() == "complete"
                        && row.GetProperty("current").GetUInt32() == 100, "export uses the same published state");
                    Check(state.AchievementCounterBatchRequestBlock == "achievement.counterBatch.noIncomplete"
                        && !state.RequestAchievementCounters([1]), "an all-complete result explains its disabled batch action");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Counter completion automatically refilters incomplete and complete result sets", () =>
        {
            var state = Open(2);
            var now = Now();
            try
            {
                state.BrowseAchievements(new(Completion: AchievementCompletion.Incomplete));
                state.PumpAchievements();
                Query(state, 1, 10, 10, now);
                state.PumpAchievements(now.AddSeconds(1));
                Check(state.AchievementResults.Rows.Select(x => x.Id).SequenceEqual(new uint[] { 2 }),
                    "a newly completed row leaves the incomplete filter without manual refresh");
                using var incompleteExport = JsonDocument.Parse(state.ExportAchievements(false)!);
                Check(incompleteExport.RootElement.GetProperty("rows").GetArrayLength() == 1
                    && incompleteExport.RootElement.GetProperty("rows")[0].GetProperty("id").GetUInt32() == 2,
                    "the filtered export excludes the completed row");
                state.BrowseAchievements(new(Completion: AchievementCompletion.Complete));
                state.PumpAchievements(now.AddSeconds(2));
                Check(state.AchievementResults.Rows.Select(x => x.Id).SequenceEqual(new uint[] { 1 }),
                    "the complete filter includes the same row");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Partial counters neither invent unknown completion nor downgrade a completed achievement", () =>
        {
            var state = Open(3);
            var now = Now();
            try
            {
                state.Game.Completion = id => id == 1 ? AchievementCompletion.Unknown
                    : id == 2 ? AchievementCompletion.Complete : AchievementCompletion.Incomplete;
                state.RefreshAchievements();
                state.PumpAchievements();
                Query(state, 1, 0, 10, now);
                Query(state, 2, 3, 10, now.AddSeconds(1));
                Query(state, 3, 9, 10, now.AddSeconds(2));
                Check(state.CompletionFor(1) == AchievementCompletion.Unknown
                    && state.CompletionFor(2) == AchievementCompletion.Complete
                    && state.CompletionFor(3) == AchievementCompletion.Incomplete,
                    "a valid partial count supplies no negative completion evidence");
                Check(state.RequestAchievementCounters([1, 2, 3]) && state.AchievementCounterBatchTotal == 1,
                    "batch refresh includes only known incomplete rows");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Malformed and foreign full replies never update counters or completion", () =>
        {
            foreach (var hook in new[] { false, true })
                foreach (var reply in new[] { (Id: 1u, Current: 0u, Maximum: 0u),
                (Id: 1u, Current: 11u, Maximum: 10u), (Id: 99u, Current: 10u, Maximum: 10u) })
                {
                    var state = Open();
                    var now = Now();
                    try
                    {
                        state.Game.UseProgressHook = hook;
                        state.RequestAchievementCounter(1);
                        state.TickAchievements(now);
                        if (hook)
                            state.Game.EnqueueAchievementProgress(reply.Id, reply.Current, reply.Maximum);
                        else
                            state.Game.ProgressSample = new(AchievementProgressState.Loaded, reply.Id, reply.Current, reply.Maximum);
                        state.TickAchievements(now.AddMilliseconds(50));
                        Check(state.CounterFor(1) is null && state.CompletionFor(1) == AchievementCompletion.Incomplete
                            && state.AchievementRequestStatus == "achievement.progress.interrupted",
                            "bad maximum, excess count and another achievement are rejected");
                    }
                    finally
                    {
                        state.StopAchievementTests();
                    }
                }
        });

        test("Batch completion evidence publishes atomically and obeys owner and scope guards", () =>
        {
            foreach (var ending in new[] { "cancel", "scope", "owner", "logout" })
            {
                var state = Open(2);
                var now = Now();
                try
                {
                    Check(state.RequestAchievementCounters([1, 2]), "batch queues");
                    state.TickAchievements(now);
                    state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 10, 10);
                    state.TickAchievements(now.AddMilliseconds(50));
                    // Leave enough time for the passive observer: it must not leak a staged prefix.
                    state.TickAchievements(now.AddMilliseconds(900));
                    Check(state.CounterFor(1) is null && state.CompletionFor(1) == AchievementCompletion.Incomplete,
                        "neither the count nor completion leaks before the batch publishes");
                    if (ending == "scope")
                        state.PersonalScopeRevision++;
                    if (ending == "owner")
                        state.ObserveAchievementSession(true, 2);
                    if (ending == "logout")
                        state.Game.IsLoggedIn = false;
                    state.CancelAchievementCounterBatch();
                    Check((state.CounterFor(1)?.Current == 10) == (ending == "cancel")
                        && (state.CompletionFor(1) == AchievementCompletion.Complete) == (ending == "cancel"),
                        "only a same-session accepted prefix may publish");
                    Check(state.CounterFor(2) is null, "the unconfirmed suffix stays unknown");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Older completion chunks cannot overwrite a full single-item reply", () =>
        {
            var state = Open(300, completionAvailable: false);
            var now = Now().AddSeconds(3);
            try
            {
                state.Game.CompletionAvailable = true;
                state.TickAchievements(now);
                Check(!state.AchievementCompletionReady && state.Game.CompletionBatchSizes[^1] == 128,
                    "the first bitmap chunk is staged");
                state.RequestAchievementCounter(1);
                state.TickAchievements(now.AddMilliseconds(10));
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 10, 10);
                state.TickAchievements(now.AddMilliseconds(60));
                state.PumpAchievements(now.AddSeconds(1));
                Check(state.AchievementCompletionReady && state.CompletionFor(1) == AchievementCompletion.Complete
                    && state.CounterFor(1)?.Current == 10 && state.CompletionFor(2) == AchievementCompletion.Incomplete,
                    "the old first chunk cannot overwrite the newer positive evidence");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Changed passive counter samples synchronize completion but the initial full slot is only a baseline", () =>
        {
            var state = Open();
            var now = Now();
            try
            {
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 10, 10);
                state.TickAchievements(now);
                Check(state.CounterFor(1) is null && state.CompletionFor(1) == AchievementCompletion.Incomplete,
                    "an old full slot is not completion evidence");
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 9, 10);
                state.TickAchievements(now.AddSeconds(1));
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 10, 10);
                state.TickAchievements(now.AddSeconds(2));
                Check(state.CounterFor(1)?.Current == 10 && state.CompletionFor(1) == AchievementCompletion.Complete,
                    "a changed accepted sample uses the same completion publication");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Page refresh retains same-session full counters without replay and leaving the page releases them", () =>
        {
            var state = Open();
            var now = Now();
            try
            {
                Query(state, 1, 10, 10, now);
                state.RefreshAchievements();
                state.PumpAchievements(now.AddSeconds(1));
                Check(state.Game.ProgressRequests == 1 && state.CompletionFor(1) == AchievementCompletion.Complete
                    && state.CounterFor(1)?.Current == 10, "refresh retains evidence without reissuing a count request");
                state.Navigate(WorkspacePage.Overview);
                state.TickAchievements(now.AddSeconds(2));
                Check(state.CounterFor(1) is null && state.CompletionFor(1) == AchievementCompletion.Unknown,
                    "leaving the page still releases personal data");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Page refresh cannot carry counter evidence into a changed scope or owner", () =>
        {
            foreach (var change in new Action<Workspace>[] { x => x.PersonalScopeRevision++,
                x => x.ObserveAchievementSession(true, 2), x => x.Game.IsLoggedIn = false })
            {
                var state = Open();
                var now = Now();
                try
                {
                    Query(state, 1, 10, 10, now);
                    change(state);
                    state.RefreshAchievements();
                    Check(state.CounterFor(1) is null && state.CompletionFor(1) == AchievementCompletion.Unknown,
                        "refresh rejects previously observed evidence after an identity boundary");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Cached incomplete batch action works during ordinary occupation and after leaving it", () =>
        {
            var state = Open();
            var now = Now();
            var activity = NotebookActivity.Combat | NotebookActivity.Occupied;
            try
            {
                Query(state, 1, 5, 10, now);
                foreach (var currentActivity in new[] { activity, NotebookActivity.None })
                {
                    now = now.AddSeconds(1);
                    state.TickAchievements(now, currentActivity);
                    Check(state.AchievementCounterBatchRequestBlock is null && state.RequestAchievementCounters([1]),
                        "ordinary activity and its removal do not disable a cached incomplete row");
                    state.TickAchievements(now.AddMilliseconds(10), currentActivity);
                    state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 6, 10);
                    state.TickAchievements(now.AddMilliseconds(60), currentActivity);
                    Check(!state.AchievementCounterBatchInProgress && state.CounterFor(1)?.Current == 6,
                        "the batch actually dispatches and publishes in either state");
                }
                state.TickAchievements(now.AddSeconds(1), NotebookActivity.Transition);
                Check(state.AchievementCounterBatchRequestBlock is not null && !state.RequestAchievementCounters([1]),
                    "actual transitions remain blocked with a reason");
                state.TickAchievements(now.AddSeconds(2));
                Check(state.AchievementCounterBatchRequestBlock is null, "the action recovers after the transition settles");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
    }
}
