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

    private static Workspace Open(int count = 1, bool completionAvailable = true, string? cacheRoot = null)
    {
        var state = new Workspace();
        if (cacheRoot is not null)
            state.ConfigureAchievementCache(cacheRoot);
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
        test("Achievement batches isolate bad counts and timeouts across 1495 items and retry only failures", () =>
        {
            foreach (var hook in new[] { true, false })
            {
                var state = Open(1495);
                try
                {
                    var now = Now();
                    state.Game.UseProgressHook = hook;
                    var ids = Enumerable.Range(1, 1495).Select(i => (uint)i).ToArray();
                    Check(state.RequestAchievementCounters(ids), "queue long batch");
                    foreach (var id in ids)
                    {
                        state.TickAchievements(now);
                        if (id == 128)
                            now = now.AddSeconds(5);
                        else
                        {
                            var current = id == 127 ? 11u : 0u;
                            var maximum = id == 126 ? 0u : 10u;
                            if (hook)
                                state.Game.EnqueueAchievementProgress(id, current, maximum);
                            else
                                state.Game.ProgressSample = new(AchievementProgressState.Loaded, id, current, maximum);
                            now = now.AddMilliseconds(50);
                        }
                        state.TickAchievements(now);
                        now = now.AddMilliseconds(50);
                    }
                    Check(state.Game.ProgressRequestIds.SequenceEqual(ids) && !state.AchievementCounterBatchInProgress
                        && state.AchievementCounterBatchSucceeded == 1492 && state.AchievementCounterBatchFailed == 3
                        && state.AchievementCounterBatchSkipped == 0 && state.AchievementCounterBatchNotExecuted == 0,
                        "all rows attempted exactly once despite consecutive failures");
                    Check(state.CounterFor(126) is null && state.CounterFor(127) is null && state.CounterFor(128) is null
                        && state.CounterFor(1495) is { Current: 0, Maximum: 10 }
                        && state.AchievementCounterBatchFailures[126] == "achievement.progress.invalid"
                        && state.AchievementCounterBatchFailures[127] == "achievement.progress.invalid"
                        && state.AchievementCounterBatchFailures[128] == "achievement.progress.timeout",
                        "unknown is not zero; the last real zero is accepted");
                    state.PumpAchievements(now);
                    var failures = state.GetAchievementFailureDetails();
                    Check(failures.Length == 3 && failures.All(row => row.Name == "成就")
                        && failures.Any(row => row.Id == 128 && row.Reason == "achievement.progress.timeout")
                        && failures.Count(row => row.Reason == "achievement.progress.invalid") == 2,
                        "failure details include the name, ID and specific reason, not successful rows");
                    Check(state.RetryFailedAchievementCounters(), "enqueue failures");
                    Check(state.GetAchievementFailureDetails().Length == 0 && state.AchievementCounterBatchFailures.Count == 0,
                        "starting a fresh retry clears old failure details");
                    foreach (var id in new uint[] { 126, 127, 128 })
                    {
                        now = now.AddSeconds(1);
                        state.TickAchievements(now);
                        state.Game.ProgressSample = new(AchievementProgressState.Loaded, id, 1, 10);
                        state.TickAchievements(now.AddMilliseconds(50));
                    }
                    Check(state.Game.ProgressRequestIds.Skip(ids.Length).SequenceEqual(new uint[] { 126, 127, 128 })
                        && state.AchievementCounterBatchSucceeded == 3 && state.AchievementCounterBatchFailed == 0
                        && !state.CanRetryFailedAchievementCounters && state.GetAchievementFailureDetails().Length == 0
                        && state.AchievementCounterBatchFailures.Count == 0, "successful retry leaves no stale failures");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("A fresh successful achievement query drops previous failures and retry state", () =>
        {
            var state = Open(2);
            try
            {
                var now = Now();
                Query(state, 1, 0, 0, now);
                Check(state.CanRetryFailedAchievementCounters && state.GetAchievementFailureDetails().Length == 1,
                    "previous failure is visible after the query");
                Query(state, 2, 2, 10, now.AddSeconds(1));
                Check(!state.CanRetryFailedAchievementCounters && state.GetAchievementFailureDetails().Length == 0
                    && state.AchievementCounterBatchFailures.Count == 0 && !state.RetryFailedAchievementCounters()
                    && state.AchievementRequestStatusFor(1) != "achievement.progress.invalid",
                    "the new query has no stale failed IDs, row messages or retries");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement slot waits are bounded and resume preserves previous results and failures", () =>
        {
            var state = Open(4);
            var now = Now();
            try
            {
                Check(state.RequestAchievementCounters([1, 2, 3, 4]), "queue batch");
                state.Game.DispatchResult = AchievementProgressDispatch.Busy;
                state.TickAchievements(now);
                state.TickAchievements(now.AddMilliseconds(249));
                Check(state.Game.ProgressRequests == 1 && state.AchievementRequestStatus == "achievement.progress.waitingSlot",
                    "avoid checking every frame");
                state.Game.DispatchResult = AchievementProgressDispatch.Sent;
                state.TickAchievements(now.AddMilliseconds(250));
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 1, 10);
                state.TickAchievements(now.AddMilliseconds(300));
                state.TickAchievements(now.AddMilliseconds(350));
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 2, 0, 0);
                state.TickAchievements(now.AddMilliseconds(400));
                state.Game.DispatchResult = AchievementProgressDispatch.Busy;
                state.TickAchievements(now.AddSeconds(1));
                state.TickAchievements(now.AddSeconds(3));
                Check(state.CanContinueAchievementCounters && !state.CanRetryFailedAchievementCounters
                    && state.AchievementCounterBatchNotExecuted == 2 && state.CounterFor(1)?.Current == 1,
                    "a busy slot defers the unsent suffix without discarding successful rows");
                state.Game.DispatchResult = AchievementProgressDispatch.Sent;
                var previousChecks = state.Game.ProgressRequests;
                state.ContinueAchievementCounters();
                state.TickAchievements(now.AddSeconds(4));
                state.Game.ProgressSample = new(AchievementProgressState.Loaded, 3, 3, 10);
                state.TickAchievements(now.AddSeconds(4.1));
                state.Game.DispatchResult = AchievementProgressDispatch.MissingRow;
                state.TickAchievements(now.AddSeconds(5));
                Check(state.Game.ProgressRequestIds.Skip(previousChecks).SequenceEqual(new uint[] { 3, 4 })
                    && state.AchievementCounterBatchSucceeded == 2 && state.AchievementCounterBatchSkipped == 1
                    && state.AchievementCounterBatchFailures[2] == "achievement.progress.invalid"
                    && state.AchievementCounterBatchNotExecuted == 0 && state.CanRetryFailedAchievementCounters,
                    "resume retains totals and only checks the unsent suffix");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });

        test("Achievement timeouts and busy slots stay distinct and do not resume after session or search changes", () =>
        {
            foreach (var change in new Action<Workspace>[] { x => x.PersonalScopeRevision++,
                x => x.ObserveAchievementSession(true, 2), x => x.BrowseAchievements(new("new")) })
            {
                var state = Open(3);
                var now = Now();
                try
                {
                    state.Game.UseProgressHook = true;
                    Check(state.RequestAchievementCounters([1, 2, 3]), "queue batch");
                    state.TickAchievements(now);
                    state.TickAchievements(now.AddSeconds(5));
                    state.Game.DispatchResult = AchievementProgressDispatch.Busy;
                    state.TickAchievements(now.AddSeconds(6));
                    state.TickAchievements(now.AddSeconds(8));
                    Check(state.AchievementCounterBatchFailures[1] == "achievement.progress.timeout"
                        && state.AchievementCounterBatchNotExecuted == 2 && state.CanContinueAchievementCounters
                        && state.AchievementRequestStatusFor(2) == "achievement.progress.resumeLater",
                        "do not treat unsent items as timeouts");
                    state.TickAchievements(now.AddMinutes(1));
                    Check(state.Game.ProgressRequests == 3 && !state.Game.ProgressHookActive,
                        "no automatic retries after the waiting budget");
                    change(state);
                    state.Game.DispatchResult = AchievementProgressDispatch.Sent;
                    state.ContinueAchievementCounters();
                    state.PumpAchievements(now.AddMinutes(2));
                    Check(state.Game.ProgressRequests == 3 && !state.CanContinueAchievementCounters,
                        "no request in the changed scope");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Achievement cancellation and host loss stop dispatch without dropping the accepted prefix", () =>
        {
            foreach (var cancel in new[] { true, false })
            {
                var state = Open(4);
                var now = Now();
                try
                {
                    Check(state.RequestAchievementCounters([1, 2, 3, 4]), "queue batch");
                    state.TickAchievements(now);
                    state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 3, 10);
                    state.TickAchievements(now.AddMilliseconds(50));
                    if (!cancel)
                        state.Game.DispatchResult = AchievementProgressDispatch.Unavailable;
                    state.TickAchievements(now.AddMilliseconds(100));
                    if (cancel)
                        state.CancelAchievementCounterBatch();
                    state.TickAchievements(now.AddSeconds(10));
                    Check(!state.AchievementCounterBatchInProgress && state.Game.ProgressRequests == 2
                        && state.AchievementCounterBatchSucceeded == 1 && state.CounterFor(1)?.Current == 3
                        && state.CounterFor(2) is null && state.AchievementCounterBatchSkipped == (cancel ? 1 : 0)
                        && state.AchievementCounterBatchNotExecuted == (cancel ? 2 : 3), "stop counts are disjoint");
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });

        test("Achievement history preserves old counts on failure and never proves completion across sessions", () =>
        {
            var root = Directory.CreateTempSubdirectory();
            try
            {
                var partitions = new CharacterDataPartition(root.FullName);
                var store = partitions.OpenAchievementCounters(1);
                var old = new AchievementCounter(10, 10, Now().AddDays(-1));
                store.Save(new Dictionary<uint, AchievementCounter> { [1] = old });
                var state = Open(2, cacheRoot: root.FullName);
                try
                {
                    var now = Now();
                    Check(state.CounterFor(1) == old && state.CompletionFor(1) == AchievementCompletion.Incomplete,
                        "history is not evidence of current completion");
                    Check(state.RequestAchievementCounters([1, 2]), "queue cached row and new row");
                    state.TickAchievements(now);
                    state.Game.ProgressSample = new(AchievementProgressState.Loaded, 1, 0, 0);
                    state.TickAchievements(now.AddMilliseconds(50));
                    state.TickAchievements(now.AddMilliseconds(100));
                    state.Game.ProgressSample = new(AchievementProgressState.Loaded, 2, 4, 10);
                    state.TickAchievements(now.AddMilliseconds(150));
                    Check(state.CounterFor(1) == old && state.CounterFor(2)?.Current == 4, "failure leaves old timestamp intact");
                }
                finally
                {
                    state.StopAchievementTests();
                }
                var saved = store.Load();
                Check(saved[1] == old && saved[2].Current == 4 && partitions.OpenAchievementCounters(2).Load().Count == 0,
                    "only valid results persist under the original character");
            }
            finally
            {
                root.Delete(true);
            }
        });

        test("Achievement file exports use the clicked snapshot and report final paths without host notifications", () =>
        {
            var root = Directory.CreateTempSubdirectory();
            var state = Open(3);
            try
            {
                var caller = Environment.CurrentManagedThreadId;
                var worker = caller;
                state.SetInventoryExportDirectory(() =>
                {
                    worker = Environment.CurrentManagedThreadId;
                    return root.FullName;
                });
                var notice = state.NoticeKey;
                Check(state.RequestAchievementFile(false) && !state.RequestAchievementFile(true), "one pending export");
                state.BrowseAchievements(new("2"));
                state.PumpAchievements();
                string? path = null;
                Check(SpinWait.SpinUntil(() => state.TryTakeAchievementFile(out path), TimeSpan.FromSeconds(5))
                    && path is not null && File.Exists(path) && worker != caller && state.NoticeKey == notice,
                    "write off the caller thread and leave the global notification alone");
                using var json = JsonDocument.Parse(File.ReadAllText(path!));
                Check(json.RootElement.GetProperty("rows").GetArrayLength() == 3 && state.AchievementResults.Total == 1,
                    "changing the query cannot change the export in progress");
                Check(state.RequestAchievementFile(true)
                    && SpinWait.SpinUntil(() => state.TryTakeAchievementFile(out path), TimeSpan.FromSeconds(5))
                    && File.ReadAllText(path!) == state.ExportAchievements(true), "CSV matches the clipboard content");
                state.SetInventoryExportDirectory(() => throw new IOException("private directory"));
                Check(state.RequestAchievementFile(true)
                    && SpinWait.SpinUntil(() => state.TryTakeAchievementFile(out path), TimeSpan.FromSeconds(5))
                    && path is null && !state.AchievementFileBusy && state.NoticeKey == notice,
                    "failed exports cannot show an old success or private error details");
            }
            finally
            {
                state.StopAchievementTests();
                root.Delete(true);
            }
        });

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
                            && state.AchievementRequestStatus == (reply.Id == 1 ? "achievement.progress.invalid" : "achievement.progress.mismatch"),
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
