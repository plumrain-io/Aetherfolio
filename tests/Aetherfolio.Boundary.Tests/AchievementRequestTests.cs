using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

internal static class AchievementRequestTests
{
    private static void Check(bool value, string scenario = "assertion")
    {
        if (!value)
            throw new Exception($"Achievement request boundary failed: {scenario}.");
    }
    private static Workspace Ready()
    {
        var state = new Workspace();
        state.Navigate(WorkspacePage.Achievements);
        state.SetAchievementsActive(true);
        state.PumpAchievements();
        return state;
    }
    private static DateTimeOffset Now() => DateTimeOffset.UtcNow.AddSeconds(1);

    public static void Register(Action<string, Action> test)
    {
        AchievementRefreshTests.Register(test);
        test("Achievement catalog browse refresh and export never implicitly request detailed progress", () =>
        {
            var state = Ready();
            try
            {
                state.BrowseAchievements(new("描述"));
                state.TickAchievements(Now());
                state.PumpAchievements();
                state.RefreshAchievements();
                state.PumpAchievements();
                Check(state.Game.ProgressRequests == 0);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement progress request accepts a single selected catalog ID and same-valued response", () =>
        {
            var state = Ready();
            var now = Now();
            try
            {
                state.RequestAchievementCounter(999);
                Check(state.Game.ProgressRequests == 0);
                state.TickAchievements(now);
                state.RequestAchievementCounter(1);
                state.RequestAchievementCounter(1);
                state.TickAchievements(now);
                Check(state.Game.ProgressRequests == 1);
                state.TickAchievements(now.AddMilliseconds(50));
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 7, 10);
                state.TickAchievements(now.AddMilliseconds(100));
                Check(state.AchievementRequestStatus == "achievement.progress.received"
                    && state.CounterFor(1) is { Current: 7, Maximum: 10, ObservedAt: var at } && at == now.AddMilliseconds(100));
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement callback already queued at the timeout boundary is consumed before timing out", () =>
        {
            var state = Ready();
            var now = Now();
            try
            {
                state.Game.UseProgressHook = true;
                state.TickAchievements(now);
                state.RequestAchievementCounter(1);
                state.TickAchievements(now);
                state.Game.EnqueueAchievementProgress(1, 7, 10);
                state.TickAchievements(now.AddSeconds(6));
                Check(state.AchievementRequestStatus == "achievement.progress.received"
                    && state.CounterFor(1) is { Current: 7, Maximum: 10 }
                    && state.Game.ProgressRequests == 1);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement deadline checks a witnessed loaded slot even before the next poll is due", () =>
        {
            foreach (var elapsed in new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6) })
            {
                var state = Ready();
                var now = Now();
                try
                {
                    state.TickAchievements(now);
                    state.RequestAchievementCounter(1);
                    state.TickAchievements(now);
                    state.TickAchievements(now.AddMilliseconds(4990));
                    var reads = state.Game.ProgressReads;
                    state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 7, 10);
                    state.TickAchievements(now + elapsed);
                    Check(state.Game.ProgressReads > reads
                        && state.AchievementRequestStatus == "achievement.progress.received"
                        && state.CounterFor(1) is { Current: 7, Maximum: 10 }
                        && state.Game.ProgressRequests == 1);
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Achievement deadline does not bypass callback identity counts or scope validation", () =>
        {
            foreach (var sample in new[] { (Id: 2u, Current: 7u, Maximum: 10u),
                (Id: 1u, Current: 0u, Maximum: 0u), (Id: 1u, Current: 11u, Maximum: 10u) })
            {
                foreach (var hooked in new[] { true, false })
                {
                    var state = Ready();
                    var now = Now();
                    try
                    {
                        state.Game.UseProgressHook = hooked;
                        state.TickAchievements(now);
                        state.RequestAchievementCounter(1);
                        state.TickAchievements(now);
                        if (hooked)
                            state.Game.EnqueueAchievementProgress(sample.Id, sample.Current, sample.Maximum);
                        else
                            state.Game.ProgressSample = new(AchievementProgressState.Loaded, sample.Id, sample.Current, sample.Maximum);
                        state.TickAchievements(now.AddSeconds(6));
                        Check(state.AchievementRequestStatus == (sample.Id == 1 ? "achievement.progress.invalid" : "achievement.progress.mismatch")
                            && state.CounterFor(1) is null && state.CounterFor(2) is null
                            && state.Game.ProgressRequests == 1);
                    }
                    finally
                    {
                        state.StopAchievementTests();
                    }
                }
            }

            var changed = Ready();
            try
            {
                var now = Now();
                changed.Game.UseProgressHook = true;
                changed.TickAchievements(now);
                changed.RequestAchievementCounter(1);
                changed.TickAchievements(now);
                changed.Game.EnqueueAchievementProgress(1, 7, 10);
                changed.PersonalScopeRevision++;
                changed.TickAchievements(now.AddSeconds(6));
                Check(changed.AchievementRequestStatus == "achievement.progress.interrupted"
                    && changed.CounterFor(1) is null && changed.Game.ProgressRequests == 1);
            }
            finally
            {
                changed.StopAchievementTests();
            }
        });

        test("Achievement progress queries remain available during fishing and other nonconflicting activities", () =>
        {
            foreach (var activity in new[] { NotebookActivity.Gathering, NotebookActivity.Occupied,
                NotebookActivity.Casting, NotebookActivity.Combat,
                NotebookActivity.Gathering | NotebookActivity.Occupied | NotebookActivity.Casting | NotebookActivity.Combat })
            {
                var state = Ready();
                var now = Now();
                try
                {
                    state.TickAchievements(now, activity);
                    Check(state.AchievementCounterRequestBlock is null && state.AchievementRequestBlock(1) is null,
                        $"{activity} permits explicit progress queries");
                    state.RequestAchievementCounter(1);
                    state.TickAchievements(now, activity);
                    Check(state.Game.ProgressRequests == 1 && state.AchievementCounterBatchInProgress);
                    state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 7, 10);
                    state.TickAchievements(now.AddMilliseconds(50), activity);
                    Check(state.CounterFor(1) is { Current: 7 } && state.AchievementRequestStatus == "achievement.progress.received");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Achievement counter batch continues sequentially during fishing with occupied and casting flags", () =>
        {
            var state = new Workspace();
            var now = Now();
            var activity = NotebookActivity.Gathering | NotebookActivity.Occupied | NotebookActivity.Casting;
            try
            {
                state.Game.AchievementCatalog = _ => Enumerable.Range(1, 2).Select(x => AchievementBoundaryTests.Row((uint)x)).ToArray();
                state.Game.Completion = _ => AchievementCompletion.Incomplete;
                state.Navigate(WorkspacePage.Achievements);
                state.SetAchievementsActive(true);
                state.PumpAchievements();
                state.TickAchievements(now, activity);
                Check(state.RequestAchievementCounters(state.AchievementResults.Rows.Select(x => x.Id)));
                state.TickAchievements(now, activity);
                Check(state.Game.ProgressRequests == 1);
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 2, 10);
                state.TickAchievements(now.AddMilliseconds(50), activity);
                Check(state.CounterFor(1) is null && state.AchievementCounterBatchProcessed == 1);
                state.TickAchievements(now.AddMilliseconds(100), activity);
                Check(state.Game.ProgressRequests == 2);
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 2, 3, 10);
                state.TickAchievements(now.AddMilliseconds(150), activity);
                Check(!state.AchievementCounterBatchInProgress && state.CounterFor(1)?.Current == 2
                    && state.CounterFor(2)?.Current == 3);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement completion and detailed progress queries remain available during crafting", () =>
        {
            var state = new Workspace();
            var now = Now();
            try
            {
                state.Game.AchievementCatalog = _ => [AchievementBoundaryTests.Row(1)];
                state.Game.Completion = _ => AchievementCompletion.Incomplete;
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.NotRequested;
                state.Navigate(WorkspacePage.Achievements);
                state.SetAchievementsActive(true);
                state.PumpAchievements(now, NotebookActivity.Crafting);
                Check(state.Game.CompletionLoadRequests == 1
                    && state.AchievementCompletionNotice == "achievement.completion.waitingReply");

                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.Ready;
                state.PumpAchievements(now.AddMilliseconds(300), NotebookActivity.Crafting);
                Check(state.AchievementCompletionReady && state.CompletionFor(1) == AchievementCompletion.Incomplete);
                Check(state.AchievementCounterRequestBlock is null && state.AchievementRequestBlock(1) is null);
                Check(state.RequestAchievementCounters([1]));
                state.TickAchievements(now.AddMilliseconds(350), NotebookActivity.Crafting);
                Check(state.Game.ProgressRequests == 1 && state.AchievementCounterBatchInProgress);
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 7, 10);
                state.TickAchievements(now.AddMilliseconds(400), NotebookActivity.Crafting);
                Check(!state.AchievementCounterBatchInProgress
                    && state.CounterFor(1) is { Current: 7 }
                    && state.AchievementRequestStatus == "achievement.progress.received");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement transition pauses an active batch and resumes without replay or timeout", () =>
        {
            var state = new Workspace();
            var now = Now();
            try
            {
                state.Game.AchievementCatalog = _ => Enumerable.Range(1, 2)
                    .Select(x => AchievementBoundaryTests.Row((uint)x)).ToArray();
                state.Game.Completion = _ => AchievementCompletion.Incomplete;
                state.Navigate(WorkspacePage.Achievements);
                state.SetAchievementsActive(true);
                state.PumpAchievements();
                state.RequestAchievementCounters(state.AchievementResults.Rows.Select(x => x.Id));
                state.TickAchievements(now);
                Check(state.Game.ProgressRequests == 1 && state.AchievementCounterBatchInProgress);

                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 4, 10);
                state.TickAchievements(now.AddMilliseconds(50));
                Check(state.AchievementCounterBatchProcessed == 1 && state.Game.ProgressRequests == 1);
                state.TickAchievements(now.AddMilliseconds(100));
                Check(state.Game.ProgressRequests == 2, "the second item is active before the transition");

                state.Game.IsRuntimeReady = false;
                state.TickAchievements(now.AddMilliseconds(150), NotebookActivity.Transition);
                Check(state.AchievementCounterBatchPaused
                    && state.AchievementRequestStatus == "achievement.progress.pausedTransition"
                    && state.AchievementCounterBatchProcessed == 1
                    && state.Game.ProgressRequests == 2);

                // 超过原5秒超时窗口也不能在暂停期间终止当前请求。
                state.TickAchievements(now.AddSeconds(10), NotebookActivity.Transition);
                Check(state.AchievementCounterBatchInProgress && state.AchievementCounterBatchPaused
                    && state.Game.ProgressRequests == 2);

                state.Game.IsRuntimeReady = true;
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 2, 5, 10);
                state.TickAchievements(now.AddSeconds(10).AddMilliseconds(100));
                Check(!state.AchievementCounterBatchInProgress
                    && state.CounterFor(1)?.Current == 4 && state.CounterFor(2)?.Current == 5,
                    "the resumed batch publishes all confirmed rows");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement fishing queries still stop on a busy shared slot and reject foreign replies", () =>
        {
            foreach (var busy in new[] { true, false })
            {
                var state = new Workspace();
                var now = Now();
                try
                {
                    state.Game.Completion = _ => AchievementCompletion.Incomplete;
                    state.Navigate(WorkspacePage.Achievements);
                    state.SetAchievementsActive(true);
                    state.PumpAchievements();
                    state.TickAchievements(now, NotebookActivity.Gathering);
                    if (busy)
                        state.Game.DispatchResult = AchievementProgressDispatch.Busy;
                    Check(state.RequestAchievementCounters([1]));
                    state.TickAchievements(now, NotebookActivity.Gathering);
                    if (!busy)
                    {
                        state.Game.ProgressSample = new(AchievementProgressState.Loaded, 99, 1, 10);
                        state.TickAchievements(now.AddMilliseconds(50), NotebookActivity.Gathering);
                    }
                    if (busy)
                        state.TickAchievements(now.AddSeconds(3), NotebookActivity.Gathering);
                    Check(state.Game.ProgressRequests == (busy ? 2 : 1) && !state.AchievementCounterBatchInProgress
                        && state.CounterFor(1) is null && state.AchievementRequestStatus == (busy
                            ? "achievement.progress.sharedBusy" : "achievement.progress.mismatch"));
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Achievement counter batch is explicit and sequential, and commits confirmed rows together", () =>
        {
            var state = new Workspace();
            var now = Now();
            try
            {
                state.Game.AchievementCatalog = _ => Enumerable.Range(1, 4).Select(x => AchievementBoundaryTests.Row((uint)x)).ToArray();
                state.Game.Completion = _ => AchievementCompletion.Incomplete;
                state.Navigate(WorkspacePage.Achievements);
                state.SetAchievementsActive(true);
                state.PumpAchievements();
                Check(state.RequestAchievementCounters(state.AchievementResults.Rows.Select(x => x.Id)));
                Check(state.AchievementCounterBatchTotal == 4 && state.Game.ProgressRequests == 0);
                state.TickAchievements(now);
                Check(state.Game.ProgressRequests == 1 && state.AchievementCounterBatchInProgress, "first request is dispatched while the batch remains active");
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 1, 10);
                state.TickAchievements(now.AddMilliseconds(50));
                Check(state.AchievementCounterBatchInProgress && state.AchievementCounterBatchProcessed == 1
                    && state.CounterFor(1) is null);
                for (uint id = 2; id <= 4; id++)
                {
                    now = now.AddMilliseconds(50);
                    state.TickAchievements(now);
                    Check(state.Game.ProgressRequests == id);
                    state.Game.ProgressSample = new(AchievementProgressState.Loaded, id, id, 10);
                    state.TickAchievements(now.AddMilliseconds(50));
                    if (id < 4)
                        Check(state.CounterFor(id) is null);
                }
                Check(!state.AchievementCounterBatchInProgress && state.AchievementCounterBatchProcessed == 4
                    && Enumerable.Range(1, 4).All(id => state.CounterFor((uint)id)?.Current == id));
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement counter batch isolates a foreign reply and publishes only accepted values", () =>
        {
            var state = new Workspace();
            var now = Now();
            try
            {
                state.Game.AchievementCatalog = _ => Enumerable.Range(1, 3).Select(x => AchievementBoundaryTests.Row((uint)x)).ToArray();
                state.Game.Completion = _ => AchievementCompletion.Incomplete;
                state.Navigate(WorkspacePage.Achievements);
                state.SetAchievementsActive(true);
                state.PumpAchievements();
                state.RequestAchievementCounters(state.AchievementResults.Rows.Select(x => x.Id));
                state.TickAchievements(now);
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 4, 10);
                state.TickAchievements(now.AddMilliseconds(50));
                Check(state.CounterFor(1) is null);
                state.TickAchievements(now.AddMilliseconds(100));
                Check(state.Game.ProgressRequests == 2);
                state.Game.ProgressSample = new(AchievementProgressState.Requested, 0, 0, 0);
                state.TickAchievements(now.AddMilliseconds(150));
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 99, 1, 10);
                state.TickAchievements(now.AddMilliseconds(200));
                Check(state.AchievementCounterBatchInProgress && state.AchievementCounterBatchFailed == 1);
                state.TickAchievements(now.AddMilliseconds(250));
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 3, 5, 10);
                state.TickAchievements(now.AddMilliseconds(300));
                Check(!state.AchievementCounterBatchInProgress && state.AchievementRequestStatus == "achievement.progress.partial"
                    && state.CounterFor(1)?.Current == 4 && state.CounterFor(2) is null && state.CounterFor(3)?.Current == 5
                    && state.AchievementCounterBatchFailures[2] == "achievement.progress.mismatch");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement counter batch commits accepted prefix on timeout and cancel but discards a changed character scope", () =>
        {
            foreach (var ending in new[] { "timeout", "cancel", "scope" })
            {
                var state = new Workspace();
                var now = Now();
                try
                {
                    state.Game.AchievementCatalog = _ => Enumerable.Range(1, 2).Select(x => AchievementBoundaryTests.Row((uint)x)).ToArray();
                    state.Game.Completion = _ => AchievementCompletion.Incomplete;
                    state.Navigate(WorkspacePage.Achievements);
                    state.SetAchievementsActive(true);
                    state.PumpAchievements();
                    state.RequestAchievementCounters(state.AchievementResults.Rows.Select(x => x.Id));
                    state.TickAchievements(now);
                    state.TickAchievements(now.AddMilliseconds(50));
                    state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 5, 10);
                    state.TickAchievements(now.AddMilliseconds(100));
                    if (ending == "timeout")
                    {
                        state.TickAchievements(now.AddMilliseconds(150));
                        state.TickAchievements(now.AddSeconds(6));
                    }
                    else if (ending == "cancel")
                        state.CancelAchievementCounterBatch();
                    else
                    {
                        state.PersonalScopeRevision++;
                        state.CancelAchievementCounterBatch();
                    }
                    Check(state.CounterFor(1) is { Current: 5 } == (ending != "scope"), $"batch {ending}");
                    Check(state.CounterFor(2) is null, $"later IDs are never fabricated after {ending}");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Achievement progress request is never replayed after refresh or pre-dispatch lifecycle changes", () =>
        {
            foreach (var change in new Action<Workspace>[]
            {
                s => s.RefreshAchievements(), s => s.PersonalScopeRevision++,
                s => s.Navigate(WorkspacePage.Overview), s => s.Game.IsRuntimeReady = false,
                s => s.LogoutForLinks(),
            })
            {
                var state = Ready();
                try
                {
                    var now = Now();
                    state.TickAchievements(now);
                    state.RequestAchievementCounter(1);
                    change(state);
                    state.TickAchievements(now.AddSeconds(3));
                    Check(state.Game.ProgressRequests == 0 && state.CounterFor(1) is null, $"no request replay after lifecycle change ({change.Method.Name})");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Achievement shared slot is accepted only after witnessing a matching requested transition", () =>
        {
            var state = Ready();
            var now = Now();
            try
            {
                state.Game.DispatchAfter = new(AchievementProgressState.Loaded, 1, 7, 10);
                state.TickAchievements(now);
                state.RequestAchievementCounter(1);
                state.TickAchievements(now);
                state.TickAchievements(now.AddMilliseconds(50));
                Check(state.CounterFor(1) is null);
                state.TickAchievements(now.AddSeconds(6));
                Check(state.AchievementRequestStatus == "achievement.progress.timeout" && state.Game.ProgressRequests == 1);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement progress request rejects another ID and stops on shared busy or unavailable slots", () =>
        {
            var state = Ready();
            var now = Now();
            try
            {
                state.TickAchievements(now);
                state.RequestAchievementCounter(1);
                state.TickAchievements(now);
                state.Game.ProgressSample = new(AchievementProgressState.Requested, 0, 0, 0);
                state.TickAchievements(now.AddMilliseconds(50));
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 2, 1, 10);
                state.TickAchievements(now.AddMilliseconds(100));
                Check(state.AchievementRequestStatus == "achievement.progress.mismatch" && state.CounterFor(2) is null);

                var busy = Ready();
                now = Now();
                busy.Game.DispatchResult = AchievementProgressDispatch.Busy;
                try
                {
                    busy.TickAchievements(now);
                    busy.RequestAchievementCounter(1);
                    busy.TickAchievements(now);
                    Check(busy.Game.ProgressRequests == 1 && busy.AchievementRequestStatus == "achievement.progress.waitingSlot");
                    busy.TickAchievements(now.AddSeconds(2));
                    Check(busy.HasDeferredAchievementCounters && busy.AchievementRequestStatus == "achievement.progress.sharedBusy");
                }
                finally
                {
                    busy.StopAchievementTests();
                }
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement progress request is canceled on session/page changes and blocks export while active", () =>
        {
            var state = Ready();
            var now = Now();
            try
            {
                state.Game.ObservedCounterId = 1;
                state.Game.ObservedCurrent = 2;
                state.TickAchievements(now);
                state.Game.ObservedCurrent = 3;
                state.TickAchievements(now.AddSeconds(1));
                Check(state.CounterFor(1) is not null);
                state.RequestAchievementCounter(1);
                state.TickAchievements(now.AddSeconds(2));
                Check(state.ExportAchievements(false) is null, "exports remain disabled while an explicit counter batch is in flight");
                state.Navigate(WorkspacePage.Overview);
                state.TickAchievements(now.AddSeconds(3));
                Check(state.Game.ProgressRequests == 1 && state.AchievementRequestStatus == "achievement.progress.idle");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement progress exception trips local fault latch and refresh does not replay the request", () =>
        {
            var state = Ready();
            var now = Now();
            try
            {
                state.TickAchievements(now);
                state.RequestAchievementCounter(1);
                state.Game.ThrowProgressRequest = true;
                state.TickAchievements(now);
                Check(state.Game.ProgressRequests == 1);
                state.Game.ThrowProgressRequest = false;
                state.RefreshAchievements();
                state.PumpAchievements();
                Check(state.Game.ProgressRequests == 1 && state.AchievementRequestStatus == "achievement.progress.idle");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
    }
}
