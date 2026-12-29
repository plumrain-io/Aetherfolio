using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Game
{
    public sealed partial class LocalGameData
    {
        public bool AchievementNativeStructuresCompatible { get; set; } = true;
        public bool IsNativeAchievementCompatible => IsCompatible && AchievementNativeStructuresCompatible;
        public bool IsNativeAchievementListRequestCompatible => IsCompatible && AchievementNativeStructuresCompatible;
        public bool IsNativeAchievementProgressCompatible => IsCompatible && AchievementNativeStructuresCompatible;
        public bool IsLoggedIn { get; set; } = true;
        public Func<CancellationToken, IReadOnlyList<AchievementEntry>> AchievementCatalog { get; set; } = _ => [AchievementBoundaryTests.Row(1)];
        public Func<uint, AchievementCompletion> Completion { get; set; } = _ => AchievementCompletion.Complete;
        public bool CompletionAvailable { get; set; } = true;
        public AchievementCompletionReadResult CompletionReadResult { get; set; } = AchievementCompletionReadResult.Ready;
        public bool ThrowCompletion
        {
            get; set;
        }
        public int CompletionCalls
        {
            get; private set;
        }
        public List<int> CompletionBatchSizes { get; } = [];
        public uint? MissingCompletionId
        {
            get; set;
        }
        public AchievementCompletionLoadResult CompletionLoadResult { get; set; } = AchievementCompletionLoadResult.Ready;
        public int CompletionLoadChecks
        {
            get; private set;
        }
        public int CompletionLoadRequests
        {
            get; private set;
        }
        public AchievementCompletionLoadResult EnsureAchievementCompletionLoaded(bool requestIfMissing)
        {
            CompletionLoadChecks++;
            if (CompletionLoadResult != AchievementCompletionLoadResult.NotRequested || !requestIfMissing)
                return CompletionLoadResult;
            CompletionLoadRequests++;
            CompletionLoadResult = AchievementCompletionLoadResult.WaitingForReply;
            return AchievementCompletionLoadResult.RequestSent;
        }
        public uint ObservedCounterId
        {
            get; set;
        }
        public uint ObservedCurrent
        {
            get; set;
        }
        public IReadOnlyList<AchievementEntry> ReadAchievementCatalog(CancellationToken token) => AchievementCatalog(token);
        public AchievementCompletionReadResult TryReadAchievementCompletion(
            IReadOnlyList<uint> ids,
            out IReadOnlyDictionary<uint, AchievementCompletion> states)
        {
            CompletionCalls++;
            CompletionBatchSizes.Add(ids.Count);
            if (ThrowCompletion)
                throw new InvalidOperationException("test source fault");
            states = ids.Where(x => x != MissingCompletionId).ToDictionary(x => x, Completion);
            return CompletionAvailable ? CompletionReadResult : AchievementCompletionReadResult.ReadUnavailable;
        }
        public AchievementProgressSample? ProgressSample
        {
            get; set;
        }
        public AchievementProgressSample? DispatchAfter { get; set; } = new(AchievementProgressState.Requested, 0, 0, 0);
        public AchievementProgressDispatch DispatchResult { get; set; } = AchievementProgressDispatch.Sent;
        public int ProgressRequests
        {
            get; private set;
        }
        public List<uint> ProgressRequestIds { get; } = [];
        public int ProgressReads
        {
            get; private set;
        }
        public bool UseProgressHook
        {
            get; set;
        }
        public bool ProgressHookActive
        {
            get; private set;
        }
        private readonly Queue<AchievementProgressSample> progressReplies = new();
        public bool TryStartAchievementProgressHook(Action<uint, uint, uint> receive)
            => ProgressHookActive = UseProgressHook;
        public void StopAchievementProgressHook()
        {
            ProgressHookActive = false;
            progressReplies.Clear();
        }
        public void EnqueueAchievementProgress(uint id, uint current, uint maximum)
        {
            if (ProgressHookActive)
                progressReplies.Enqueue(new(AchievementProgressState.Loaded, id, current, maximum));
        }
        public bool TryDequeueAchievementProgress(out AchievementProgressSample sample)
            => progressReplies.TryDequeue(out sample);
        public bool ThrowProgressRequest
        {
            get; set;
        }
        public AchievementProgressDispatch RequestAchievementProgress(uint id, out AchievementProgressSample? after)
        {
            ProgressRequests++;
            ProgressRequestIds.Add(id);
            if (ThrowProgressRequest)
                throw new InvalidOperationException("test request fault");
            after = DispatchAfter;
            if (DispatchResult == AchievementProgressDispatch.Sent)
                ProgressSample = after;
            return DispatchResult;
        }
        public bool TryReadAchievementProgress(out AchievementProgressSample sample)
        {
            ProgressReads++;
            sample = ProgressSample ?? new(AchievementProgressState.Loaded, ObservedCounterId, ObservedCurrent, 100);
            return ProgressSample is not null || ObservedCounterId != 0;
        }
    }
}

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public void ConfigureAchievementCache(string root) => partitions = new(root);
        public void TickAchievements(DateTimeOffset? now = null, NotebookActivity activity = NotebookActivity.None, bool loggingOut = false)
            => UpdateAchievements(now ?? DateTimeOffset.UtcNow, activity, loggingOut);
        public void ObserveAchievementSession(bool loaded, ulong owner = 1, bool loggedIn = true)
            => session.Observe(loggedIn, loaded, owner);
        public void ResetAchievementSession() => ResetAchievements();
        public void SetAchievementMaintenance(bool busy) => cacheResetRequestedOwner = busy ? session.ConfirmedOwner : null;
        public int RetainedAchievementRows => achievementCatalog.Count;
        public void PumpAchievements(DateTimeOffset? now = null, NotebookActivity activity = NotebookActivity.None)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                TickAchievements(now, activity);
                if (!AchievementBusy)
                    return;
                if (timer.Elapsed > TimeSpan.FromSeconds(5))
                    throw new TimeoutException("Achievement test did not settle.");
                Task.Delay(1).GetAwaiter().GetResult();
            } while (true);
        }
        public void StopAchievementTests()
        {
            disposed = true;
            DisposeAchievements();
            achievementCounterWriter.Dispose();
            background.Stop(TimeSpan.FromSeconds(2));
        }
    }
}

internal static class AchievementBoundaryTests
{
    public static AchievementEntry Row(uint id, string name = "成就") => new(id, name, "描述", new(1, "大类", 1), new(2, "分类", 1), 1, 10, 0, "", "", []);
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Achievement workspace boundary assertion failed.");
    }
    private static Workspace Open()
    {
        var state = new Workspace();
        state.Navigate(WorkspacePage.Achievements);
        state.SetAchievementsActive(true);
        return state;
    }
    public static void Register(Action<string, Action> test)
    {
        test("Public completion facts remain available when unrelated and achievement native capabilities are unavailable", () =>
        {
            var state = Open();
            try
            {
                state.Game.NativeStructuresCompatible = false;
                state.Game.AchievementNativeStructuresCompatible = false;
                state.Game.AchievementCatalog = _ => Enumerable.Range(1, 4005).Select(x => Row((uint)x)).ToArray();
                state.Game.Completion = id => id % 2 == 0 ? AchievementCompletion.Complete : AchievementCompletion.Incomplete;
                state.BrowseAchievements(new(Completion: AchievementCompletion.Incomplete, HideUnavailableAndLegacy: false));
                state.PumpAchievements();
                Check(state.AchievementCompletionReady && state.AchievementCompletionNotice is null);
                Check(state.AchievementResults.Total == 2003 && state.Game.CompletionLoadRequests == 0);
                Check(state.Game.CompletionBatchSizes.Sum() == 4005 && state.Game.CompletionBatchSizes.All(x => x <= 128));
                Check(state.AchievementCounterBatchRequestBlock == "achievement.progress.unavailable");
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Audited achievement requests work independently of unrelated native capabilities", () =>
        {
            var state = Open();
            try
            {
                state.Game.NativeStructuresCompatible = false;
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.NotRequested;
                state.PumpAchievements();
                Check(state.Game.CompletionLoadRequests == 1 && !state.AchievementCompletionReady);
                Check(state.AchievementCompletionNotice == "achievement.completion.waitingReply");
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.Ready;
                state.PumpAchievements(DateTimeOffset.UtcNow.AddSeconds(1));
                Check(state.AchievementCompletionReady && state.AchievementResults.Total == 1);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("An incompatible achievement request reports its actual cause without publishing incomplete facts", () =>
        {
            var state = Open();
            try
            {
                state.Game.AchievementNativeStructuresCompatible = false;
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.Incompatible;
                state.PumpAchievements();
                Check(!state.AchievementCompletionReady && state.Game.CompletionCalls == 0);
                Check(state.AchievementCompletionNotice == "achievement.completion.incompatible");
                Check(state.CompletionFor(1) == AchievementCompletion.Unknown);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Missing completion list is requested once and state-filtered results republish after the reply", () =>
        {
            var state = Open();
            try
            {
                var now = DateTimeOffset.UtcNow;
                state.Game.AchievementCatalog = _ => Enumerable.Range(1, 4005).Select(x => Row((uint)x)).ToArray();
                state.Game.Completion = id => id % 2 == 0 ? AchievementCompletion.Complete : AchievementCompletion.Incomplete;
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.NotRequested;
                state.BrowseAchievements(new(Completion: AchievementCompletion.Incomplete, HideUnavailableAndLegacy: false));
                state.PumpAchievements(now);
                Check(state.Game.CompletionLoadRequests == 1 && state.Game.CompletionCalls == 0
                    && state.AchievementResults.Total == 0 && !state.AchievementCompletionReady
                    && state.AchievementCompletionNotice == "achievement.completion.waitingReply");
                var waits = state.Trace.Events.Count(x => x == "achievements.completion.wait");
                for (var i = 1; i <= 20; i++)
                    state.TickAchievements(now.AddSeconds(i));
                var settledWaits = state.Trace.Events.Count(x => x == "achievements.completion.wait");
                for (var i = 21; i <= 40; i++)
                    state.TickAchievements(now.AddSeconds(i));
                Check(state.Game.CompletionLoadRequests == 1 && state.Game.CompletionCalls == 0
                    && settledWaits <= waits + 1 && state.Trace.Events.Count(x => x == "achievements.completion.wait") == settledWaits);
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.Ready;
                state.PumpAchievements(now.AddSeconds(41));
                Check(state.AchievementCompletionReady && state.AchievementCompletionNotice is null
                    && state.AchievementResults.Total == 2003 && state.Game.CompletionBatchSizes.Count == 32
                    && state.AchievementResults.Rows.All(x => state.CompletionFor(x.Id) == AchievementCompletion.Incomplete));
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("An existing completion-list request is observed without dispatching or treating unknown as incomplete", () =>
        {
            var state = Open();
            try
            {
                var now = DateTimeOffset.UtcNow;
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.WaitingForReply;
                state.PumpAchievements(now);
                Check(state.AchievementResults.Total == 1 && state.CompletionFor(1) == AchievementCompletion.Unknown
                    && state.Game.CompletionLoadRequests == 0 && state.Game.CompletionCalls == 0);
                state.RefreshAchievements();
                state.PumpAchievements(now.AddSeconds(1));
                Check(state.Game.CompletionLoadRequests == 0);
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.Ready;
                state.PumpAchievements(now.AddSeconds(2));
                Check(state.AchievementCompletionReady && state.CompletionFor(1) == AchievementCompletion.Complete);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Completion-list request does not repeat after invalid state or runtime loss and refresh is throttled", () =>
        {
            var state = Open();
            try
            {
                var now = DateTimeOffset.UtcNow;
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.NotRequested;
                state.PumpAchievements(now);
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.NotRequested;
                state.TickAchievements(now.AddSeconds(1));
                Check(state.Game.CompletionLoadRequests == 1 && state.AchievementCompletionNotice == "achievement.completion.retry");
                state.Game.IsRuntimeReady = false;
                state.TickAchievements(now.AddSeconds(2));
                state.Game.IsRuntimeReady = true;
                state.TickAchievements(now.AddSeconds(12));
                Check(state.Game.CompletionLoadRequests == 1);
                state.RefreshAchievements();
                state.PumpAchievements(now.AddSeconds(13));
                Check(state.Game.CompletionLoadRequests == 2);
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.NotRequested;
                state.RefreshAchievements();
                state.PumpAchievements(now.AddSeconds(14));
                Check(state.Game.CompletionLoadRequests == 2);
                state.PumpAchievements(now.AddSeconds(24));
                Check(state.Game.CompletionLoadRequests == 3);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Crafting permits missing-list requests while maintenance defers them", () =>
        {
            var state = Open();
            try
            {
                var now = DateTimeOffset.UtcNow;
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.NotRequested;
                state.PumpAchievements(now, NotebookActivity.Crafting);
                Check(state.Game.CompletionLoadRequests == 1
                    && state.AchievementCompletionNotice == "achievement.completion.waitingReply");
                state.Game.CompletionLoadResult = AchievementCompletionLoadResult.NotRequested;
                state.SetAchievementMaintenance(true);
                state.TickAchievements(now.AddSeconds(1), NotebookActivity.Crafting);
                Check(state.Game.CompletionLoadRequests == 1
                    && state.AchievementCompletionNotice == "achievement.completion.waitingMaintenance");
                state.SetAchievementMaintenance(false);
                state.RefreshAchievements();
                state.PumpAchievements(now.AddSeconds(11), NotebookActivity.Crafting);
                Check(state.Game.CompletionLoadRequests == 2);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Unsafe completion sources expose a wait reason and never dispatch or invent completion", () =>
        {
            foreach (var result in new[] { AchievementCompletionLoadResult.ListUnreadable, AchievementCompletionLoadResult.RequestUnavailable,
                AchievementCompletionLoadResult.CompletionUnavailable, AchievementCompletionLoadResult.PlayerUnavailable })
            {
                var state = Open();
                try
                {
                    state.Game.CompletionLoadResult = result;
                    state.PumpAchievements();
                    Check(!state.AchievementCompletionReady && state.AchievementCompletionNotice is not null
                        && state.CompletionFor(1) == AchievementCompletion.Unknown && state.Game.CompletionCalls == 0
                        && state.Game.CompletionLoadRequests == 0);
                }
                finally
                {
                    state.StopAchievementTests();
                }
            }
        });
        test("Achievement completion publishes atomically in bounded Framework chunks and exports every match", () =>
        {
            var state = Open();
            try
            {
                state.Game.AchievementCatalog = _ => Enumerable.Range(1, 300).Select(x => Row((uint)x)).ToArray();
                state.PumpAchievements();
                Check(state.AchievementCompletionReady && state.Game.CompletionBatchSizes.SequenceEqual([128, 128, 44]));
                using var json = System.Text.Json.JsonDocument.Parse(state.ExportAchievements(false)!);
                Check(json.RootElement.GetProperty("rows").GetArrayLength() == 300);
                Check(state.AchievementCategoryInKind(2, 1) && !state.AchievementCategoryInKind(2, 3));
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Partial achievement completion chunks remain unknown and retry without advancing", () =>
        {
            var state = Open();
            try
            {
                var now = DateTimeOffset.UtcNow;
                state.Game.AchievementCatalog = _ => Enumerable.Range(1, 130).Select(x => Row((uint)x)).ToArray();
                state.Game.Completion = _ => AchievementCompletion.Incomplete;
                state.Game.MissingCompletionId = 1;
                state.BrowseAchievements(new(Completion: AchievementCompletion.Incomplete));
                state.PumpAchievements(now);
                Check(!state.AchievementCompletionReady
                    && state.AchievementCompletionNotice == "achievement.completion.unavailable"
                    && state.CompletionFor(2) == AchievementCompletion.Unknown
                    && state.Trace.Events.Contains("achievements.completion.chunkRejected"));

                state.Game.MissingCompletionId = null;
                var retry = now.AddSeconds(3);
                state.TickAchievements(retry);
                state.TickAchievements(retry.AddMilliseconds(300));
                state.PumpAchievements(retry.AddSeconds(1));
                Check(state.AchievementCompletionReady && state.AchievementResults.Total == 130
                    && state.AchievementResults.Rows.All(x => state.CompletionFor(x.Id) == AchievementCompletion.Incomplete));
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Achievement chunk rejection records a fixed read reason and preserves unknown state", () =>
        {
            var state = Open();
            try
            {
                state.Game.CompletionReadResult = AchievementCompletionReadResult.PlayerUnavailable;
                state.PumpAchievements();
                Check(!state.AchievementCompletionReady
                    && state.CompletionFor(1) == AchievementCompletion.Unknown
                    && state.Trace.Events.Contains("achievements.completion.chunkRejected")
                    && state.Trace.Details.Any(x => x.Contains("reason=playerUnavailable", StringComparison.Ordinal)));

                state.Game.CompletionReadResult = AchievementCompletionReadResult.Ready;
                var retry = DateTimeOffset.UtcNow.AddSeconds(3);
                state.TickAchievements(retry);
                state.PumpAchievements(retry);
                Check(state.AchievementCompletionReady
                    && state.CompletionFor(1) == AchievementCompletion.Complete);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Unavailable completion exports unknown and retries readiness with backoff", () =>
        {
            var state = Open();
            try
            {
                state.Game.CompletionAvailable = false;
                state.PumpAchievements();
                Check(!state.AchievementCompletionReady && state.AchievementProgressWaiting && state.CompletionFor(1) == AchievementCompletion.Unknown);
                Check(state.ExportAchievements(false)!.Contains("\"unknown\"", StringComparison.Ordinal));
                var calls = state.Game.CompletionCalls;
                state.TickAchievements();
                Check(state.Game.CompletionCalls == calls);
                state.Game.CompletionAvailable = true;
                state.TickAchievements(DateTimeOffset.UtcNow.AddSeconds(3));
                state.PumpAchievements();
                Check(state.AchievementCompletionReady);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Achievement shared counter slot is bounded to catalog and unchanged values retain observation time", () =>
        {
            var state = Open();
            try
            {
                state.Game.ObservedCounterId = 1;
                state.Game.ObservedCurrent = 2;
                state.PumpAchievements();
                Check(state.CounterFor(1) is null);
                state.Game.ObservedCurrent = 3;
                state.TickAchievements(DateTimeOffset.UtcNow.AddSeconds(1));
                var first = state.CounterFor(1)!;
                state.TickAchievements(first.ObservedAt.AddSeconds(1));
                Check(state.CounterFor(1)!.ObservedAt == first.ObservedAt);
                state.Game.ObservedCurrent = 4;
                state.TickAchievements(first.ObservedAt.AddSeconds(2));
                Check(state.CounterFor(1)!.Current == 4);
                state.Game.ObservedCounterId = 999;
                state.TickAchievements(first.ObservedAt.AddSeconds(3));
                Check(state.CounterFor(999) is null);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Achievement counter first loaded sample and unchanged slot after session reset never become current character facts", () =>
        {
            var state = Open();
            try
            {
                state.Game.ObservedCounterId = 1;
                state.Game.ObservedCurrent = 8;
                state.PumpAchievements();
                var now = DateTimeOffset.UtcNow;
                state.TickAchievements(now.AddSeconds(1));
                Check(state.CounterFor(1) is null);
                state.Game.ObservedCurrent = 9;
                state.TickAchievements(now.AddSeconds(2));
                Check(state.CounterFor(1)!.Current == 9);
                state.ResetAchievementSession();
                state.PumpAchievements();
                state.TickAchievements(now.AddSeconds(4));
                Check(state.CounterFor(1) is null);
                using var json = System.Text.Json.JsonDocument.Parse(state.ExportAchievements(false)!);
                Check(json.RootElement.GetProperty("rows")[0].GetProperty("current").ValueKind == System.Text.Json.JsonValueKind.Null);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Achievement temporary runtime loss clears personal results and recovers with unknown states", () =>
        {
            var state = Open();
            try
            {
                state.Game.ObservedCounterId = 1;
                state.PumpAchievements();
                state.Game.ObservedCurrent = 1;
                state.TickAchievements(DateTimeOffset.UtcNow.AddSeconds(1));
                Check(state.CounterFor(1) is { Current: 1 });
                state.Game.IsRuntimeReady = false;
                state.TickAchievements();
                Check(state.AchievementResults.Total == 0 && state.CounterFor(1) is null && state.CompletionFor(1) == AchievementCompletion.Unknown);
                state.PumpAchievements();
                Check(state.AchievementResults.Total == 1 && !state.AchievementCompletionReady);
                state.Game.IsRuntimeReady = true;
                state.PumpAchievements();
                Check(state.AchievementCompletionReady);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Runtime loss drops an unaccepted shared-counter baseline while completion is still unavailable", () =>
        {
            var state = Open();
            try
            {
                state.Game.CompletionAvailable = false;
                state.Game.ObservedCounterId = 1;
                state.Game.ObservedCurrent = 2;
                state.PumpAchievements();
                Check(!state.AchievementCompletionReady && state.CounterFor(1) is null);
                var now = DateTimeOffset.UtcNow;
                state.Game.IsRuntimeReady = false;
                state.TickAchievements(now.AddSeconds(1));
                state.Game.ObservedCurrent = 3;
                state.Game.IsRuntimeReady = true;
                state.TickAchievements(now.AddSeconds(2));
                Check(state.CounterFor(1) is null);
                state.Game.ObservedCurrent = 4;
                state.TickAchievements(now.AddSeconds(3));
                Check(state.CounterFor(1) is { Current: 4 });
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Leaving achievement page releases catalog counters and rejects late background results", () =>
        {
            var state = Open();
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            try
            {
                state.Game.AchievementCatalog = _ =>
{
    entered.Set();
    if (!release.Wait(TimeSpan.FromSeconds(3)))
        throw new TimeoutException();
    return [Row(9, "旧目录")];
};
                state.TickAchievements();
                Check(entered.Wait(TimeSpan.FromSeconds(3)));
                state.Navigate(WorkspacePage.Overview);
                state.TickAchievements();
                release.Set();
                state.TickAchievements();
                Check(state.RetainedAchievementRows == 0 && state.AchievementResults.Total == 0 && state.ExportAchievements(false) is null);
                state.Game.AchievementCatalog = _ => [Row(1, "新目录")];
                state.Navigate(WorkspacePage.Achievements);
                state.SetAchievementsActive(true);
                state.PumpAchievements();
                Check(state.AchievementResults.Rows.Single().Name == "新目录");
            }
            finally
            {
                release.Set();
                state.StopAchievementTests();
            }
        });
        test("Achievement faults stay isolated until explicit refresh and query edits cannot hide them", () =>
        {
            var state = Open();
            try
            {
                state.Game.ThrowCompletion = true;
                state.PumpAchievements();
                Check(state.AchievementError == "achievement.failed" && state.ExportAchievements(false) is null);
                var calls = state.Game.CompletionCalls;
                state.BrowseAchievements(new("成就"));
                state.TickAchievements();
                Check(state.AchievementError == "achievement.failed" && state.Game.CompletionCalls == calls);
                state.Game.ThrowCompletion = false;
                state.RefreshAchievements();
                state.PumpAchievements();
                Check(state.AchievementCompletionReady && state.AchievementError is null);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Achievement session reset clears personal data even when paused and refresh cannot bypass global pause", () =>
        {
            var state = Open();
            try
            {
                state.Game.ObservedCounterId = 1;
                state.PumpAchievements();
                state.Game.ObservedCurrent = 1;
                state.TickAchievements(DateTimeOffset.UtcNow.AddSeconds(1));
                Check(state.CounterFor(1) is { Current: 1 });
                state.StopForLinks(false);
                state.ResetAchievementSession();
                state.RefreshAchievements();
                state.TickAchievements();
                Check(state.RetainedAchievementRows == 0 && state.AchievementResults.Total == 0 && state.CounterFor(1) is null && state.ExportAchievements(false) is null);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Achievement regex errors recover through editing and never export stale matches", () =>
        {
            var state = Open();
            try
            {
                state.PumpAchievements();
                state.BrowseAchievements(new("["));
                state.PumpAchievements();
                Check(state.AchievementError == "search.invalidRegex" && state.ExportAchievements(false) is null);
                state.BrowseAchievements(new("成就"));
                state.PumpAchievements();
                Check(state.AchievementError is null && state.AchievementResults.Total == 1);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
    }
}
