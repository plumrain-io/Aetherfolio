using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

internal static class AchievementTransitionTests
{
    private static void Check(bool value, string scenario)
    {
        if (!value)
            throw new Exception($"Achievement transition: {scenario}");
    }
    private static Workspace Ready(int count = 3, bool hooked = false)
    {
        var state = new Workspace();
        state.Game.AchievementCatalog = _ => Enumerable.Range(1, count).Select(x => AchievementBoundaryTests.Row((uint)x)).ToArray();
        state.Game.Completion = _ => AchievementCompletion.Incomplete;
        state.Game.UseProgressHook = hooked;
        state.Navigate(WorkspacePage.Achievements);
        state.SetAchievementsActive(true);
        state.PumpAchievements();
        return state;
    }
    private static void Start(Workspace state, DateTimeOffset now)
    {
        Check(state.RequestAchievementCounters(state.AchievementResults.Rows.Select(x => x.Id)), "batch queues");
        state.TickAchievements(now);
    }
    private static void Pause(Workspace state, DateTimeOffset now)
    {
        state.Game.IsRuntimeReady = false;
        state.TickAchievements(now, NotebookActivity.Transition);
    }
    private static void Reply(Workspace state, uint id, DateTimeOffset now)
    {
        state.Game.ProgressSample = new(AchievementProgressState.Loaded, id, id, 10);
        state.TickAchievements(now);
    }

    public static void Register(Action<string, Action> test)
    {
        test("Achievement transition recovery never redispatches an expired empty slot", () =>
        {
            foreach (var recoveryBeforeDeadline in new[] { false, true })
            {
                var state = Ready(1);
                var now = DateTimeOffset.UtcNow.AddSeconds(1);
                try
                {
                    Start(state, now);
                    Pause(state, now.AddSeconds(1));
                    state.Game.IsRuntimeReady = true;
                    state.TickAchievements(now.AddSeconds(10));
                    state.Game.ProgressSample = new(AchievementProgressState.Invalid, 0, 0, 0);
                    state.TickAchievements(now.AddMilliseconds(13900));
                    state.TickAchievements(now.AddMilliseconds(recoveryBeforeDeadline ? 13950 : 14000));
                    state.TickAchievements(now.AddMilliseconds(14100));
                    Check(state.Game.ProgressRequests == 1 && state.CounterFor(1) is null
                        && state.AchievementRequestStatus == "achievement.progress.timeout"
                        && !state.AchievementCounterBatchInProgress, "expired recovery does not receive a new deadline");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });
        test("Achievement transition retains prefix and remaining queue while the player is unloaded", () =>
        {
            var state = Ready();
            var now = DateTimeOffset.UtcNow.AddSeconds(1);
            try
            {
                Start(state, now);
                Reply(state, 1, now.AddMilliseconds(50));
                state.TickAchievements(now.AddMilliseconds(100));
                state.ObserveAchievementSession(false, 0);
                Pause(state, now.AddMilliseconds(150));
                var reads = state.Game.ProgressReads;
                var completionCalls = state.Game.CompletionCalls;
                state.TickAchievements(now.AddSeconds(20));
                Check(state.AchievementCounterBatchPaused && state.AchievementCounterBatchProcessed == 1
                    && state.AchievementCounterBatchRemaining == 2 && state.AchievementCompletionReady, "unloaded player retains same session");
                Check(state.AchievementCounterRequestBlock == "achievement.progress.pausedTransition"
                    && state.Game.ProgressReads == reads && state.Game.CompletionCalls == completionCalls, "no native reads while paused");
                state.ObserveAchievementSession(true);
                state.TickAchievements(now.AddSeconds(21), NotebookActivity.Transition);
                state.Game.IsRuntimeReady = true;
                Reply(state, 2, now.AddSeconds(22));
                Check(state.Game.ProgressRequests == 2 && state.CounterFor(1) is null, "prefix stays unpublished and no request replays");
                state.TickAchievements(now.AddSeconds(22).AddMilliseconds(50));
                Reply(state, 3, now.AddSeconds(22).AddMilliseconds(100));
                Check(!state.AchievementCounterBatchInProgress && state.Game.ProgressRequestIds.SequenceEqual(new uint[] { 1, 2, 3 })
                    && Enumerable.Range(1, 3).All(id => state.CounterFor((uint)id)?.Current == id), "remaining queue finishes and publishes atomically");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement transition preserves completed snapshots even without an active batch", () =>
        {
            var state = Ready(1);
            var now = DateTimeOffset.UtcNow.AddSeconds(1);
            try
            {
                Start(state, now);
                Reply(state, 1, now.AddMilliseconds(50));
                state.ObserveAchievementSession(false, 0);
                Pause(state, now.AddMilliseconds(100));
                state.TickAchievements(now.AddSeconds(10));
                Check(state.AchievementCompletionReady && state.CounterFor(1)?.Current == 1, "read snapshots survive a known transition");
                state.ObserveAchievementSession(true);
                state.Game.IsRuntimeReady = true;
                state.TickAchievements(now.AddSeconds(11));
                Check(state.Game.ProgressRequests == 1 && state.CounterFor(1)?.Current == 1, "no implicit refresh");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement repeated transitions freeze only paused time and retain the normal timeout", () =>
        {
            var state = Ready(1);
            var now = DateTimeOffset.UtcNow.AddSeconds(1);
            try
            {
                Start(state, now);
                Pause(state, now.AddSeconds(1));
                state.Game.IsRuntimeReady = true;
                state.TickAchievements(now.AddSeconds(11));
                Pause(state, now.AddSeconds(12));
                state.Game.IsRuntimeReady = true;
                state.TickAchievements(now.AddSeconds(32));
                state.TickAchievements(now.AddMilliseconds(34999));
                Check(state.AchievementCounterBatchInProgress && state.Game.ProgressRequests == 1, "five seconds excludes both pauses");
                state.TickAchievements(now.AddSeconds(35));
                Check(!state.AchievementCounterBatchInProgress && state.AchievementRequestStatus == "achievement.progress.timeout", "a stuck Requested slot eventually times out");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement paused batches never resume after hard lifecycle boundaries", () =>
        {
            foreach (var ending in new[] { "logoutFlag", "loggedOut", "sessionLogout", "owner", "scope", "incompatible", "page", "stop" })
            {
                var state = Ready(2, hooked: true);
                var now = DateTimeOffset.UtcNow.AddSeconds(1);
                try
                {
                    Start(state, now);
                    Reply(state, 1, now.AddMilliseconds(50));
                    state.TickAchievements(now.AddMilliseconds(100));
                    Pause(state, now.AddMilliseconds(150));
                    switch (ending)
                    {
                        case "loggedOut":
                            state.Game.IsLoggedIn = false;
                            break;
                        case "sessionLogout":
                            state.ObserveAchievementSession(false, 0, false);
                            break;
                        case "owner":
                            state.ObserveAchievementSession(true, 2);
                            break;
                        case "scope":
                            state.PersonalScopeRevision++;
                            break;
                        case "incompatible":
                            state.Game.IsCompatible = false;
                            break;
                        case "page":
                            state.Navigate(WorkspacePage.Overview);
                            break;
                        case "stop":
                            state.CancelAchievementCounterBatch();
                            break;
                    }
                    state.TickAchievements(now.AddSeconds(10), NotebookActivity.Transition, loggingOut: ending == "logoutFlag");
                    Check(!state.AchievementCounterBatchInProgress && !state.Game.ProgressHookActive, $"{ending} releases batch and hook");
                    if (ending is "owner" or "scope" or "loggedOut" or "sessionLogout" or "logoutFlag" or "incompatible" or "page")
                        Check(state.CounterFor(1) is null && state.CounterFor(2) is null, $"{ending} never publishes another session's prefix");
                    if (ending == "stop")
                        Check(state.CounterFor(1)?.Current == 1, "explicit stop publishes accepted prefix");
                    state.Game.EnqueueAchievementProgress(2, 2, 10);
                    state.Game.IsLoggedIn = state.Game.IsCompatible = state.Game.IsRuntimeReady = true;
                    state.ObserveAchievementSession(true);
                    state.TickAchievements(now.AddSeconds(11));
                    Check(state.Game.ProgressRequests == 2 && state.CounterFor(2) is null, $"{ending} rejects late callbacks without replay");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Achievement transition recovers a proven empty slot only once for the current item", () =>
        {
            var state = Ready(2);
            var now = DateTimeOffset.UtcNow.AddSeconds(1);
            try
            {
                Start(state, now);
                Reply(state, 1, now.AddMilliseconds(50));
                state.TickAchievements(now.AddMilliseconds(100));
                Pause(state, now.AddMilliseconds(150));
                state.Game.ProgressSample = new(AchievementProgressState.Invalid, 0, 0, 0);
                state.Game.IsRuntimeReady = true;
                state.TickAchievements(now.AddSeconds(10));
                state.TickAchievements(now.AddSeconds(10).AddMilliseconds(50));
                Check(state.Game.ProgressRequests == 2, "two empty observations only schedule recovery");
                state.TickAchievements(now.AddSeconds(10).AddMilliseconds(100));
                Check(state.Game.ProgressRequestIds.SequenceEqual(new uint[] { 1, 2, 2 }), "confirmed prefix is never replayed");
                Pause(state, now.AddSeconds(11));
                state.Game.ProgressSample = new(AchievementProgressState.Invalid, 0, 0, 0);
                state.Game.IsRuntimeReady = true;
                state.TickAchievements(now.AddSeconds(20));
                state.TickAchievements(now.AddSeconds(20).AddMilliseconds(50));
                state.TickAchievements(now.AddSeconds(25));
                Check(state.Game.ProgressRequests == 3 && !state.AchievementCounterBatchInProgress
                    && state.CounterFor(1)?.Current == 1 && state.CounterFor(2) is null, "second reset is bounded by timeout");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement recovery rechecks busy slots and does not retry ordinary invalid samples", () =>
        {
            foreach (var transition in new[] { false, true })
            {
                var state = Ready(1);
                var now = DateTimeOffset.UtcNow.AddSeconds(1);
                try
                {
                    Start(state, now);
                    if (transition)
                        Pause(state, now.AddMilliseconds(50));
                    state.Game.ProgressSample = new(AchievementProgressState.Invalid, 0, 0, 0);
                    state.Game.IsRuntimeReady = true;
                    state.TickAchievements(now.AddSeconds(1));
                    state.TickAchievements(now.AddSeconds(1).AddMilliseconds(50));
                    state.Game.DispatchResult = AchievementProgressDispatch.Busy;
                    state.TickAchievements(now.AddSeconds(1).AddMilliseconds(100));
                    if (transition)
                        Check(state.Game.ProgressRequests == 2 && state.AchievementRequestStatus == "achievement.progress.sharedBusy", "native busy result stops recovery");
                    else
                        Check(state.Game.ProgressRequests == 1 && state.AchievementCounterBatchInProgress, "invalid without transition never retries");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Achievement callbacks queued during transition are validated after resume", () =>
        {
            foreach (var responseId in new uint[] { 1, 99 })
            {
                var state = Ready(1, hooked: true);
                var now = DateTimeOffset.UtcNow.AddSeconds(1);
                try
                {
                    Start(state, now);
                    Pause(state, now.AddMilliseconds(50));
                    state.Game.EnqueueAchievementProgress(responseId, 1, 10);
                    state.TickAchievements(now.AddSeconds(10), NotebookActivity.Transition);
                    Check(state.CounterFor(1) is null && state.AchievementCounterBatchPaused, "no callback accepted during transition");
                    state.Game.IsRuntimeReady = true;
                    state.TickAchievements(now.AddSeconds(11));
                    Check(!state.AchievementCounterBatchInProgress && state.Game.ProgressRequests == 1
                        && (state.CounterFor(1) is not null) == (responseId == 1)
                        && !state.Game.ProgressHookActive, "resume validates callback identity and releases hook");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });
    }
}
