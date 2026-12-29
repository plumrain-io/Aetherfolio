using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Game
{
    public sealed partial class LocalGameData
    {
        public IReadOnlyList<GatheringNotebookFact> GatheringNotebookFacts
        {
            get; private set;
        } = [];
        public enum GatheringProgressChunkStatus
        {
            Unavailable, InProgress, Complete
        }
        public int GatheringNotebookProgressReadCount
        {
            get; set;
        }
        public int GatheringNotebookProgressRefreshCalls
        {
            get; private set;
        }
        public void ResetGatheringNotebookProgress()
        {
            GatheringNotebookFacts = GatheringNotebookFacts
                .Select(fact => fact with { Completion = GatheringCompletion.Unknown })
                .ToArray();
        }
        public void SetGatheringNotebookFacts(GatheringNotebookIndex index, IReadOnlyList<ItemGatheringSource> sources,
            Func<uint, string?> name)
        {
            GatheringNotebookFacts = index.ItemIds
                .Select(id => new GatheringNotebookFact(id, name(id) ?? id.ToString(),
                    Array.AsReadOnly(sources.Where(source => source.ItemId == id).ToArray()), GatheringCompletion.Unknown))
                .ToArray();
        }
        public void SetGatheringNotebookSources(IReadOnlyList<ItemGatheringSource> sources)
        {
            GatheringNotebookFacts = GatheringNotebookFacts
                .Select(fact => fact with
                {
                    Sources = Array.AsReadOnly(sources.Where(source => source.ItemId == fact.ItemId).ToArray())
                })
                .ToArray();
        }
        public GatheringProgressChunkStatus RefreshGatheringNotebookProgress()
        {
            GatheringNotebookProgressRefreshCalls++;
            GatheringNotebookFacts = GatheringNotebookFacts
                .Select(fact => fact with { Completion = GatheringCompletion.Complete })
                .ToArray();
            return GatheringProgressChunkStatus.Complete;
        }
        public void ClearGatheringNotebookFacts()
        {
            GatheringNotebookFacts = [];
        }
        public void UseKnowledge()
        {
        }
        public bool KnowledgeBusy => false;
        public bool KnowledgeFailed => false;
        public object? Knowledge => null;
        public void LoadKnowledge()
        {
        }
        public Func<CancellationToken, GatheringNotebookIndex> NotebookIndexSource
        {
            get; set;
        }
            = _ => new([(10u, (ushort)1), (20u, (ushort)2)]);
        public Func<NotebookKind, NotebookBlockReason> NotebookStateSource { get; set; } = _ => NotebookBlockReason.None;
        public bool CraftingNotebookCompatible { get; set; } = true;
        public bool GatheringNotebookCompatible { get; set; } = true;
        public bool IsNativeNotebookCompatible(NotebookKind kind) => IsCompatible && (kind switch
        {
            NotebookKind.Crafting => CraftingNotebookCompatible,
            NotebookKind.Gathering => GatheringNotebookCompatible,
            _ => false
        });
        public NotebookBlockReason NotebookExecutionResult
        {
            get; set;
        }
        public bool ThrowNotebookExecution
        {
            get; set;
        }
        public int NotebookStateReads
        {
            get; private set;
        }
        public List<(NotebookKind Kind, uint ItemId, uint RecipeId)> NotebookCalls { get; } = [];
        public GatheringNotebookIndex ReadGatheringNotebookIndex(CancellationToken token) => NotebookIndexSource(token);
        public NotebookBlockReason ReadNotebookState(NotebookKind kind)
        {
            NotebookStateReads++;
            return NotebookStateSource(kind);
        }
        public NotebookBlockReason OpenNotebook(NotebookKind kind, uint item, uint recipe, GatheringNotebookIndex? index)
        {
            NotebookCalls.Add((kind, item, recipe));
            if (ThrowNotebookExecution)
                throw new IOException("test notebook fault");
            return NotebookExecutionResult;
        }
    }
}

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public void PrimeNotebooks()
        {
            gatheringNotebookIndex = new([(10u, (ushort)1), (20u, (ushort)2)]);
            notebookLastUsed = notebookLastChecked = DateTimeOffset.UtcNow;
            craftingNotebookState = gatheringNotebookState = NotebookBlockReason.None;
        }
        public void PrepareGatheringCatalogRead()
        {
            gatheringNotebookIndex = null;
            gatheringNotebookIndexFailed = false;
            gatheringNotebookSourcesLoaded = false;
            itemCatalog = [new(10, "原木", "木材", true), new(20, "矿石", "材料", false)];
            Game.NotebookIndexSource = _ => new([(10u, (ushort)1), (20u, (ushort)2)]);
            notebookLastUsed = DateTimeOffset.UtcNow;
        }
        public void TickNotebooks(NotebookActivity activity = NotebookActivity.None, DateTimeOffset? now = null)
            => UpdateNotebooks(activity, now ?? DateTimeOffset.UtcNow);
        public bool NotebookIndexHeld => gatheringNotebookIndex is not null;
        public bool NotebookWorkHeld => gatheringNotebookTask is not null || gatheringNotebookCancellation is not null;
        internal BackgroundOperationCancellation InjectNotebookTask(Task<GatheringNotebookIndex> task)
        {
            gatheringNotebookIndex = null;
            gatheringNotebookTask = task;
            gatheringNotebookCancellation = new();
            var cancellation = gatheringNotebookCancellation;
            _ = task.ContinueWith(_ => cancellation.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return cancellation;
        }
        public void MaintainForNotebooks() => cacheResetRequestedOwner = 1;
        public void StopNotebookTests()
        {
            disposed = true;
            ReleaseNotebooks();
            background.Stop(TimeSpan.FromSeconds(2));
        }
        public void StopNotebookBackground() => background.Stop(TimeSpan.Zero);
        public void PumpNotebookIndex(NotebookActivity activity = NotebookActivity.None)
        {
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                TickNotebooks(activity);
                if (!NotebookWorkHeld)
                    return;
                if (timeout.Elapsed > TimeSpan.FromSeconds(5))
                    throw new TimeoutException("Notebook index did not settle.");
                Task.Delay(1).GetAwaiter().GetResult();
            } while (true);
        }
    }
}

internal static class NotebookBoundaryTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Notebook workspace assertion failed.");
    }
    private static Workspace Ready()
    {
        var state = new Workspace();
        state.PrimeNotebooks();
        return state;
    }
    public static void Register(Action<string, Action> test)
    {
        test("Notebook actions survive unrelated native commit changes", () =>
        {
            var state = Ready();
            try
            {
                state.Game.NativeStructuresCompatible = false;
                state.TickNotebooks(now: DateTimeOffset.UtcNow.AddSeconds(1));
                Check(state.NotebookAvailability(NotebookKind.Crafting, 10, 123) == NotebookBlockReason.None
                    && state.NotebookAvailability(NotebookKind.Gathering, 10) == NotebookBlockReason.None);
                state.RequestNotebook(NotebookKind.Crafting, 10, 123);
                state.TickNotebooks();
                state.RequestNotebook(NotebookKind.Gathering, 10);
                state.TickNotebooks();
                Check(state.Game.NotebookCalls.Select(x => x.Kind).SequenceEqual([NotebookKind.Crafting, NotebookKind.Gathering]));
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("A notebook contract mismatch disables only its own action and rejects queued requests", () =>
        {
            foreach (var blocked in Enum.GetValues<NotebookKind>())
            {
                var state = Ready();
                var allowed = blocked == NotebookKind.Crafting ? NotebookKind.Gathering : NotebookKind.Crafting;
                try
                {
                    state.RequestNotebook(blocked, 10, blocked == NotebookKind.Crafting ? 123u : 0);
                    state.Game.CraftingNotebookCompatible = blocked != NotebookKind.Crafting;
                    state.Game.GatheringNotebookCompatible = blocked != NotebookKind.Gathering;
                    state.TickNotebooks(now: DateTimeOffset.UtcNow.AddSeconds(1));
                    Check(state.NotebookAvailability(blocked, 10, blocked == NotebookKind.Crafting ? 123u : 0)
                        == NotebookBlockReason.Incompatible && state.Game.NotebookCalls.Count == 0);
                    state.RequestNotebook(allowed, 10, allowed == NotebookKind.Crafting ? 123u : 0);
                    state.TickNotebooks();
                    Check(state.Game.NotebookCalls.Count == 1 && state.Game.NotebookCalls[0].Kind == allowed
                        && state.Game.NotebookStateReads == 1);
                }
                finally
                {
                    state.StopNotebookTests();
                }
            }
        });
        test("Notebook requests preserve the exact recipe ID and are consumed once", () =>
        {
            var state = Ready();
            try
            {
                state.RequestNotebook(NotebookKind.Crafting, 10, 98765);
                state.TickNotebooks();
                state.TickNotebooks();
                Check(state.Game.NotebookCalls.SequenceEqual([(NotebookKind.Crafting, 10u, 98765u)]));
                Check(state.NoticeKey == "notebook.opened");
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Notebook requests in the same frame coalesce to the latest explicit target", () =>
        {
            var state = Ready();
            try
            {
                state.RequestNotebook(NotebookKind.Crafting, 10, 123);
                state.RequestNotebook(NotebookKind.Gathering, 20);
                state.TickNotebooks();
                Check(state.Game.NotebookCalls.SequenceEqual([(NotebookKind.Gathering, 20u, 0u)]));
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Only crafting blocks the crafting notebook; other activities allow the game preflight to decide", () =>
        {
            foreach (var activity in Enum.GetValues<NotebookActivity>().Where(x => x != NotebookActivity.None))
            {
                var state = Ready();
                try
                {
                    state.RequestNotebook(NotebookKind.Crafting, 10, 123);
                    state.TickNotebooks(activity);
                    var blocksCrafting = activity.HasFlag(NotebookActivity.Transition) || activity.HasFlag(NotebookActivity.Crafting);
                    Check(state.NotebookAvailability(NotebookKind.Crafting, 10, 123) == (blocksCrafting
                        ? NotebookNavigation.BlockedBy(NotebookKind.Crafting, activity) : NotebookBlockReason.None));
                    Check(state.NotebookAvailability(NotebookKind.Gathering, 10) == (activity.HasFlag(NotebookActivity.Transition)
                        ? NotebookBlockReason.Transition : NotebookBlockReason.None));
                    state.TickNotebooks();
                    Check(state.Game.NotebookCalls.Count == (blocksCrafting ? 0 : 1));
                }
                finally
                {
                    state.StopNotebookTests();
                }
            }
        });
        test("Native gates preserve static notebook reads while pause maintenance and disposal cancel them", () =>
        {
            (Action<Workspace> Change, bool Cancels)[] cases =
            [
                (s => s.Game.IsRuntimeReady = false, false),
                (s => s.LogoutForLinks(), false),
                (s => s.Game.IsCompatible = false, false),
                (s => s.Game.CraftingNotebookCompatible = false, false),
                (s => s.StopForLinks(false), true),
                (s => s.MaintainForNotebooks(), true),
                (s => s.StopForLinks(true), true)
            ];
            foreach (var (change, cancels) in cases)
            {
                var state = Ready();
                var completion = new TaskCompletionSource<GatheringNotebookIndex>();
                try
                {
                    state.RequestNotebook(NotebookKind.Crafting, 10, 123);
                    var cancellation = state.InjectNotebookTask(completion.Task);
                    change(state);
                    state.TickNotebooks();
                    Check(cancellation.IsCancellationRequested == cancels && state.NotebookWorkHeld != cancels
                        && state.Game.NotebookCalls.Count == 0);
                    completion.SetResult(new([99]));
                    if (!cancels)
                    {
                        state.TickNotebooks();
                        Check(state.NotebookIndexHeld);
                    }
                }
                finally
                {
                    completion.TrySetCanceled();
                    state.StopNotebookTests();
                }
            }
        });
        test("Static gathering codex remains available without native compatibility or full knowledge data", () =>
        {
            var state = Ready();
            try
            {
                state.PrepareGatheringCatalogRead();
                state.Game.GatheringNotebookCompatible = false;
                state.PumpNotebookIndex();
                state.TickNotebooks();
                Check(state.NotebookIndexHeld);
                Check(state.Game.GatheringNotebookFacts.Select(x => x.ItemId).SequenceEqual([10u, 20u]));
                Check(state.Game.GatheringNotebookFacts.Select(x => x.Name).SequenceEqual(["原木", "矿石"]));
                Check(state.Game.GatheringNotebookFacts.All(x => x.Sources.Count == 0));
                Check(state.NotebookAvailability(NotebookKind.Gathering, 10) == NotebookBlockReason.Incompatible);
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Late gathering source facts enrich the existing list without resetting progress", () =>
        {
            var state = Ready();
            try
            {
                state.PrepareGatheringCatalogRead();
                state.PumpNotebookIndex(NotebookActivity.Crafting);
                Check(state.Game.GatheringNotebookFacts.Count == 2);
                Check(state.Game.GatheringNotebookFacts.All(x => x.Completion == GatheringCompletion.Complete));
                Check(state.GatheringNotebookProgressReady && state.Game.GatheringNotebookProgressRefreshCalls == 1);
                state.Knowledge = new([], [],
                    gathering: [new(10, 1, 1, 1, "node", "Miner", 10, null, null, 0,
                        false, false, null, GatheringLocationKind.Unknown, GatheringSchedule.Unknown)]);
                state.TickNotebooks(NotebookActivity.Crafting);

                Check(state.Game.GatheringNotebookFacts[0].Sources.Count == 1);
                Check(state.Game.GatheringNotebookFacts[0].Completion == GatheringCompletion.Complete);
                Check(state.Game.GatheringNotebookFacts[1].Completion == GatheringCompletion.Complete);
                Check(state.Game.GatheringNotebookProgressRefreshCalls == 1);
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Notebook requests cannot cross a personal scope revision", () =>
        {
            var state = Ready();
            try
            {
                state.RequestNotebook(NotebookKind.Crafting, 10, 123);
                state.PersonalScopeRevision++;
                state.TickNotebooks();
                Check(state.Game.NotebookCalls.Count == 0);
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Notebook cached readiness does not override a fresh preflight or execution refusal", () =>
        {
            var state = Ready();
            try
            {
                state.RequestNotebook(NotebookKind.Crafting, 10, 123);
                state.Game.NotebookStateSource = _ => NotebookBlockReason.NotActivatable;
                state.TickNotebooks(now: DateTimeOffset.UtcNow.AddMilliseconds(300));
                Check(state.Game.NotebookCalls.Count == 0);
                state.PrimeNotebooks();
                state.Game.NotebookExecutionResult = NotebookBlockReason.Crafting;
                state.RequestNotebook(NotebookKind.Crafting, 10, 123);
                state.TickNotebooks();
                Check(state.NoticeKey == "notebook.block.crafting" && state.Game.NotebookCalls.Count == 1);
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Notebook state failures latch locally and explicit recovery does not replay a failed request", () =>
        {
            var state = Ready();
            try
            {
                state.Game.NotebookStateSource = _ => throw new IOException("test state fault");
                state.RequestNotebook(NotebookKind.Crafting, 10, 123);
                state.TickNotebooks(now: DateTimeOffset.UtcNow.AddSeconds(1));
                var reads = state.Game.NotebookStateReads;
                state.TickNotebooks(now: DateTimeOffset.UtcNow.AddSeconds(2));
                Check(state.NotebookAvailability(NotebookKind.Crafting, 10, 123) == NotebookBlockReason.Failed && state.Game.NotebookStateReads == reads);
                state.Game.NotebookStateSource = _ => NotebookBlockReason.None;
                state.RetryNotebooks();
                state.PumpNotebookIndex();
                Check(state.Game.NotebookCalls.Count == 0);
                state.RequestNotebook(NotebookKind.Crafting, 10, 123);
                state.TickNotebooks();
                Check(state.Game.NotebookCalls.Count == 1);
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Notebook execution exceptions remain local and do not loop or retry automatically", () =>
        {
            var state = Ready();
            try
            {
                state.Game.ThrowNotebookExecution = true;
                state.RequestNotebook(NotebookKind.Crafting, 10, 123);
                state.TickNotebooks();
                state.TickNotebooks();
                Check(state.Game.NotebookCalls.Count == 1 && state.NoticeKey == "notebook.block.failed");
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Static gathering index work survives activity transitions and accepts its result once ready", () =>
        {
            var state = Ready();
            var completion = new TaskCompletionSource<GatheringNotebookIndex>();
            try
            {
                var cancellation = state.InjectNotebookTask(completion.Task);
                state.TickNotebooks(NotebookActivity.Transition);
                Check(!cancellation.IsCancellationRequested && state.NotebookWorkHeld);
                completion.SetResult(new([(99u, (ushort)1)]));
                state.TickNotebooks(NotebookActivity.Transition);
                Check(state.NotebookIndexHeld);
                state.TickNotebooks(now: DateTimeOffset.UtcNow.AddMilliseconds(300));
                Check(state.NotebookAvailability(NotebookKind.Gathering, 10) == NotebookBlockReason.NotApplicable);
                Check(state.NotebookAvailability(NotebookKind.Gathering, 99) == NotebookBlockReason.None);
            }
            finally
            {
                completion.TrySetCanceled();
                state.StopNotebookTests();
            }
        });
        test("Gathering index failure allows crafting and requires explicit recovery before rebuilding", () =>
        {
            var state = Ready();
            try
            {
                state.InjectNotebookTask(Task.FromException<GatheringNotebookIndex>(new IOException("test index fault")));
                state.PumpNotebookIndex();
                Check(state.NotebookAvailability(NotebookKind.Gathering, 10) == NotebookBlockReason.IndexFailed);
                state.RequestNotebook(NotebookKind.Crafting, 10, 123);
                state.TickNotebooks();
                Check(state.Game.NotebookCalls.Count == 1);
                state.RetryNotebooks();
                state.PumpNotebookIndex();
                Check(state.NotebookAvailability(NotebookKind.Gathering, 10) == NotebookBlockReason.None);
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Unused notebook data expires and background startup failure retains no task or cancellation", () =>
        {
            var state = Ready();
            try
            {
                state.TickNotebooks(now: DateTimeOffset.UtcNow.AddSeconds(31));
                Check(!state.NotebookIndexHeld && !state.NotebookWorkHeld);
                state.StopNotebookBackground();
                state.RetryNotebooks();
                state.TickNotebooks();
                Check(!state.NotebookWorkHeld && state.GatheringNotebookDataFailed
                    && state.NotebookAvailability(NotebookKind.Crafting, 10, 123) == NotebookBlockReason.None);
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Notebook UI reads remain managed and native eligibility checks are throttled", () =>
        {
            var state = Ready();
            try
            {
                for (var i = 0; i < 100; i++)
                    state.NotebookAvailability(NotebookKind.Gathering, 10);
                Check(state.Game.NotebookStateReads == 0);
                var now = DateTimeOffset.UtcNow.AddMilliseconds(300);
                state.TickNotebooks(now: now);
                for (var i = 0; i < 20; i++)
                    state.TickNotebooks(now: now.AddMilliseconds(i));
                Check(state.Game.NotebookStateReads == 2);
                state.TickNotebooks(now: now.AddMilliseconds(250));
                Check(state.Game.NotebookStateReads == 4);
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Gathering progress uses its own checked capability when notebook navigation is incompatible", () =>
        {
            var state = Ready();
            state.PrepareGatheringCatalogRead();
            try
            {
                state.Game.CraftingNotebookCompatible = state.Game.GatheringNotebookCompatible = false;
                state.PumpNotebookIndex();
                Check(state.GatheringNotebookProgressReady && state.Game.GatheringNotebookProgressRefreshCalls > 0);
                Check(state.Game.GatheringNotebookFacts.All(x => x.Completion == GatheringCompletion.Complete));
                Check(state.Game.NotebookStateReads == 0
                    && state.NotebookAvailability(NotebookKind.Gathering, 10) == NotebookBlockReason.Incompatible);
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
        test("Notebook applicability rejects invalid IDs and every displayed blocked reason has a translation", () =>
        {
            var state = Ready();
            try
            {
                Check(state.NotebookAvailability(NotebookKind.Crafting, 10) == NotebookBlockReason.NotApplicable);
                Check(state.NotebookAvailability(NotebookKind.Gathering, 65536) == NotebookBlockReason.NotApplicable);
                Check(state.NotebookAvailability(NotebookKind.Gathering, 10, 123) == NotebookBlockReason.NotApplicable);
                Check(state.NotebookAvailability((NotebookKind)9, 10, 123) == NotebookBlockReason.NotApplicable);
                foreach (var bundle in UiText.LoadAll().Values)
                    foreach (var reason in Enum.GetValues<NotebookBlockReason>().Where(x => x is not (NotebookBlockReason.None or NotebookBlockReason.NotApplicable)))
                        Check(bundle.ContainsKey(Workspace.NotebookNotice(reason)));
            }
            finally
            {
                state.StopNotebookTests();
            }
        });
    }
}
