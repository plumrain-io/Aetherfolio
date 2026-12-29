using System.Collections.Frozen;

using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    // 目录只属于打开的成就页。离页取消任务并丢弃所有可重建派生数据，不持有表行。
    private bool achievementsActive, achievementCatalogRequested, achievementQueryRequested;
    private long achievementGeneration, achievementQueryRevision, runningAchievementCatalogGeneration, runningAchievementQueryRevision;
    private Task<IReadOnlyList<AchievementEntry>>? achievementCatalogTask;
    private Task<AchievementQueryResult>? achievementQueryTask;
    private BackgroundOperationCancellation? achievementCatalogCancellation, achievementQueryCancellation;
    private IReadOnlyList<AchievementEntry> achievementCatalog = [];
    private FrozenSet<uint> achievementIds = FrozenSet<uint>.Empty;
    private FrozenDictionary<uint, uint> achievementCategoryKinds = FrozenDictionary<uint, uint>.Empty;
    private IReadOnlyDictionary<uint, AchievementCompletion> achievementCompletion = FrozenDictionary<uint, AchievementCompletion>.Empty;
    private FrozenDictionary<uint, AchievementCounter> achievementCounters = FrozenDictionary<uint, AchievementCounter>.Empty;
    private long achievementCounterSnapshotScope;
    private ulong? achievementCounterSnapshotOwner;
    private (uint Id, uint Current, uint Maximum)? previousAchievementCounterSlot;
    private Dictionary<uint, AchievementCompletion>? achievementCompletionDraft;
    private int achievementCompletionOffset;
    private bool achievementCompletionRequested, achievementProgressFaulted;
    private DateTimeOffset nextAchievementCompletion, nextAchievementCounter;
    // 每次进入或显式刷新最多请求一次；节流不因离页/刷新清零，避免反复点击刷请求。
    private bool achievementCompletionLoadDispatched;
    private DateTimeOffset nextAchievementCompletionLoad;
    private string? achievementCompletionWaitReason;

    public IReadOnlyList<AchievementGroup> AchievementKinds { get; private set; } = [];
    public IReadOnlyList<AchievementGroup> AchievementCategories { get; private set; } = [];
    public AchievementQuery AchievementQuery { get; private set; } = new();
    public AchievementQueryResult AchievementResults { get; private set; } = new([], 0);
    public long AchievementFactsRevision
    {
        get; private set;
    }
    public string? AchievementError
    {
        get; private set;
    }
    public bool AchievementCompletionReady
    {
        get; private set;
    }
    public bool AchievementProgressWaiting => achievementCompletionRequested && !AchievementCompletionReady;
    public string? AchievementCompletionNotice
    {
        get; private set;
    }
    public bool AchievementBusy => achievementsActive && (achievementCatalogRequested || achievementCatalogTask is not null
        || achievementQueryRequested || achievementQueryTask is not null || achievementCompletionDraft is not null
        || AchievementCounterBatchInProgress);
    public AchievementCompletion CompletionFor(uint id) => achievementCompletion.GetValueOrDefault(id);
    public AchievementCounter? CounterFor(uint id) => achievementCounters.GetValueOrDefault(id);
    public bool AchievementCategoryInKind(uint category, uint kind) => achievementCategoryKinds.TryGetValue(category, out var parent) && parent == kind;

    public bool SearchAchievementsForItem(uint itemId)
    {
        if (disposed || itemId == 0)
            return false;
        SelectAchievementView(null);
        Navigate(WorkspacePage.Achievements);
        BrowseAchievements(new AchievementQuery(RewardItemId: itemId));
        Trace.Event("achievements.rewardItemTarget", $"itemId={itemId}");
        return true;
    }

    public void SetAchievementsActive(bool active)
    {
        active &= !disposed && Page == WorkspacePage.Achievements;
        if (active == achievementsActive)
            return;
        achievementsActive = active;
        ResetAchievements();
    }

    public void BrowseAchievements(AchievementQuery query)
    {
        if (disposed)
            return;
        CancelAchievementCounterBatch();
        achievementQueryCancellation?.Cancel();
        AchievementQuery = query;
        CaptureAchievementView(query);
        achievementQueryRevision++;
        achievementQueryRequested = achievementsActive && !updatesPaused && !achievementProgressFaulted;
        AchievementResults = new([], 0);
        // 查询错误可通过改查询恢复，采集/目录故障仍须显式刷新。
        if (!achievementProgressFaulted)
            AchievementError = null;
    }

    public void RefreshAchievements()
    {
        if (disposed || updatesPaused || !achievementsActive)
            return;
        // 同一可读会话显式刷新目录时保留已受检计数。已Loaded的完成位图
        // 可能早于最新单项回包，不能让旧false抹掉已经证实的完成结果。
        var observed = session.CanRead && Game.IsNativeAchievementProgressCompatible && Game.IsLoggedIn && Game.IsRuntimeReady
            && achievementCounterSnapshotScope == PersonalScopeRevision && achievementCounterSnapshotOwner == session.ConfirmedOwner
            ? achievementCounters : FrozenDictionary<uint, AchievementCounter>.Empty;
        ResetAchievements();
        achievementCounters = observed;
        if (observed.Count > 0)
        {
            achievementCounterSnapshotScope = PersonalScopeRevision;
            achievementCounterSnapshotOwner = session.ConfirmedOwner;
        }
        achievementCompletion = observed.Where(x => CounterProvesCompletion(x.Value))
            .ToFrozenDictionary(x => x.Key, _ => AchievementCompletion.Complete);
        Trace.Event("achievements.refresh");
    }

    private static bool CounterProvesCompletion(AchievementCounter counter)
        => counter.Maximum > 0 && counter.Current == counter.Maximum;

    private static string AchievementCompletionReadReason(AchievementCompletionReadResult result)
        => result switch
        {
            AchievementCompletionReadResult.WrongThread => "wrongThread",
            AchievementCompletionReadResult.Incompatible => "incompatible",
            AchievementCompletionReadResult.RuntimeUnavailable => "runtimeUnavailable",
            AchievementCompletionReadResult.PlayerUnavailable => "playerUnavailable",
            AchievementCompletionReadResult.ListUnavailable => "listUnavailable",
            AchievementCompletionReadResult.ReadUnavailable => "readUnavailable",
            AchievementCompletionReadResult.FunctionUnavailable => "functionUnavailable",
            AchievementCompletionReadResult.InstanceUnavailable => "instanceUnavailable",
            AchievementCompletionReadResult.InvalidBatch => "invalidBatch",
            AchievementCompletionReadResult.InvalidAchievementId => "invalidAchievementId",
            AchievementCompletionReadResult.SessionChanged => "sessionChanged",
            _ => "unknown"
        };

    private static bool HasCompleteAchievementChunk(IReadOnlyList<uint> requestedIds,
        IReadOnlyDictionary<uint, AchievementCompletion> chunk)
    {
        if (requestedIds.Count == 0 || chunk.Count != requestedIds.Count)
            return false;
        foreach (var id in requestedIds)
            if (!chunk.TryGetValue(id, out var completion) || !Enum.IsDefined(completion))
                return false;
        return true;
    }

    private void PublishAchievementCounters(IEnumerable<KeyValuePair<uint, AchievementCounter>> counters)
    {
        var published = achievementCounters.ToDictionary();
        Dictionary<uint, AchievementCompletion>? completed = null;
        var completionChanges = 0;
        foreach (var pair in counters)
        {
            if (!achievementIds.Contains(pair.Key) || pair.Value.Maximum == 0
                || pair.Value.Current > pair.Value.Maximum)
                continue;
            published[pair.Key] = pair.Value;
            // 只以有效满计数作正向证据；未满计数不推断未知状态，也不降级已完成。
            if (!CounterProvesCompletion(pair.Value) || CompletionFor(pair.Key) == AchievementCompletion.Complete)
                continue;
            completed ??= achievementCompletion.ToDictionary();
            completed[pair.Key] = AchievementCompletion.Complete;
            completionChanges++;
        }
        achievementCounters = published.ToFrozenDictionary();
        AchievementFactsRevision++;
        achievementCounterSnapshotScope = PersonalScopeRevision;
        achievementCounterSnapshotOwner = session.ConfirmedOwner;
        if (completed is null)
            return;
        achievementCompletion = completed.ToFrozenDictionary();
        if (AchievementQuery.Completion is not null)
        {
            achievementQueryRevision++;
            achievementQueryRequested = true;
            achievementQueryCancellation?.Cancel();
        }
        Trace.Event("achievements.completion.fromCounters", $"rows={completionChanges}");
    }

    private void ResetAchievements()
    {
        achievementGeneration++;
        achievementQueryRevision++;
        achievementCatalogCancellation?.Cancel();
        achievementQueryCancellation?.Cancel();
        achievementCatalogCancellation = achievementQueryCancellation = null;
        // BackgroundWorkScope独立观察晚完成/异常；旧任务不再被页面引用或接收。
        achievementCatalogTask = null;
        achievementQueryTask = null;
        achievementCatalog = [];
        achievementIds = FrozenSet<uint>.Empty;
        achievementCategoryKinds = FrozenDictionary<uint, uint>.Empty;
        AchievementKinds = [];
        AchievementCategories = [];
        AchievementResults = new([], 0);
        achievementCompletionLoadDispatched = false;
        ClearAchievementProgress();
        AchievementError = updatesPaused ? "quick.paused" : null;
        achievementProgressFaulted = false;
        achievementCatalogRequested = achievementsActive && !disposed && !updatesPaused;
        achievementQueryRequested = false;
    }

    private void ClearAchievementProgress()
    {
        AchievementFactsRevision++;
        ClearAchievementRequest();
        achievementCompletion = FrozenDictionary<uint, AchievementCompletion>.Empty;
        achievementCompletionDraft = null;
        achievementCompletionOffset = 0;
        achievementCounters = FrozenDictionary<uint, AchievementCounter>.Empty;
        previousAchievementCounterSlot = null;
        AchievementCompletionReady = false;
        achievementCounterSnapshotScope = 0;
        achievementCounterSnapshotOwner = null;
        achievementCompletionRequested = achievementsActive;
        achievementCompletionWaitReason = null;
        AchievementCompletionNotice = achievementsActive ? "achievement.completion.preparing" : null;
        nextAchievementCompletion = nextAchievementCounter = DateTimeOffset.MinValue;
    }

    private void UpdateAchievements(DateTimeOffset now, NotebookActivity activity = NotebookActivity.None, bool loggingOut = false)
    {
        if (Page != WorkspacePage.Achievements)
            SetAchievementsActive(false);
        if (!achievementsActive || disposed || updatesPaused)
        {
            ClearAchievementRequest();
            return;
        }
        if (achievementProgressFaulted)
            return;
        try
        {
            UpdateAchievementTasks();
            UpdateAchievementRequest(activity, now, loggingOut);
            UpdateAchievementProgress(now, loggingOut);
        }
        catch (Exception ex)
        {
            // 局部熔断；不能让成就页失败停止其他库存功能，也不能每帧重试原生读取。
            achievementCatalogCancellation?.Cancel();
            achievementQueryCancellation?.Cancel();
            achievementCatalogTask = null;
            achievementQueryTask = null;
            achievementCatalogRequested = achievementQueryRequested = false;
            achievementCompletionDraft = null;
            achievementCompletionRequested = false;
            ClearAchievementProgress();
            achievementCompletionRequested = false;
            AchievementResults = new([], 0);
            achievementProgressFaulted = true;
            AchievementError = "achievement.failed";
            Trace.Fault("achievements.update", ex);
        }
    }

    private void UpdateAchievementTasks()
    {
        if (achievementCatalogTask?.IsCompleted == true)
        {
            var task = achievementCatalogTask;
            achievementCatalogTask = null;
            achievementCatalogCancellation = null;
            var rows = task.GetAwaiter().GetResult();
            if (runningAchievementCatalogGeneration == achievementGeneration)
            {
                achievementCatalog = rows;
                achievementIds = rows.Select(x => x.Id).ToFrozenSet();
                AchievementFactsRevision++;
                if (achievementCounters.Keys.Any(id => !achievementIds.Contains(id)))
                    achievementCounters = achievementCounters.Where(x => achievementIds.Contains(x.Key)).ToFrozenDictionary();
                if (achievementCompletion.Keys.Any(id => !achievementIds.Contains(id)))
                    achievementCompletion = achievementCompletion.Where(x => achievementIds.Contains(x.Key)).ToFrozenDictionary();
                achievementCategoryKinds = rows.DistinctBy(x => x.Category.Id).ToFrozenDictionary(x => x.Category.Id, x => x.Kind.Id);
                AchievementKinds = Array.AsReadOnly(rows.Select(x => x.Kind).DistinctBy(x => x.Id).OrderBy(x => x.Order).ThenBy(x => x.Id).ToArray());
                AchievementCategories = Array.AsReadOnly(rows.Select(x => x.Category).DistinctBy(x => x.Id).OrderBy(x => x.Order).ThenBy(x => x.Id).ToArray());
                achievementQueryRequested = true;
                Trace.Event("achievements.catalog.accept", $"rows={rows.Count}");
            }
        }
        if (achievementCatalogRequested && achievementCatalogTask is null)
        {
            achievementCatalogRequested = false;
            runningAchievementCatalogGeneration = achievementGeneration;
            try
            {
                achievementCatalogTask = background.RunCancelable(out achievementCatalogCancellation,
                    token => Game.ReadAchievementCatalog(token));
            }
            catch
            {
                achievementCatalogCancellation = null;
                throw;
            }
        }
        if (achievementQueryTask?.IsCompleted == true)
        {
            var task = achievementQueryTask;
            achievementQueryTask = null;
            achievementQueryCancellation = null;
            try
            {
                var result = task.GetAwaiter().GetResult();
                if (runningAchievementQueryRevision == achievementQueryRevision)
                {
                    AchievementResults = result;
                    Trace.Event("achievements.query.accept", $"rows={result.Total}");
                }
            }
            catch (OperationCanceledException) { }
            catch (AchievementQueryException ex)
            {
                if (runningAchievementQueryRevision == achievementQueryRevision)
                    AchievementError = ex.Code;
            }
        }
        if (!achievementQueryRequested || achievementCatalogTask is not null || achievementQueryTask is not null)
            return;
        achievementQueryRequested = false;
        runningAchievementQueryRevision = achievementQueryRevision;
        var catalog = achievementCatalog;
        var query = AchievementQuery;
        var completion = achievementCompletion;
        try
        {
            achievementQueryTask = background.RunCancelable(out achievementQueryCancellation,
                token => AchievementBrowser.Query(catalog, query, completion, token));
        }
        catch
        {
            achievementQueryCancellation = null;
            throw;
        }
    }

    private void SetAchievementCompletionWait(string reason, string notice)
    {
        AchievementCompletionNotice = notice;
        if (achievementCompletionWaitReason == reason)
            return;
        achievementCompletionWaitReason = reason;
        Trace.Event("achievements.completion.wait", $"reason={reason}");
    }

    private void UpdateAchievementProgress(DateTimeOffset now, bool loggingOut)
    {
        if (!Game.IsCompatible || !Game.IsLoggedIn || !session.CanRead || !Game.IsRuntimeReady || loggingOut
            || achievementTransitionOwner is not null)
        {
            // 暂时没有玩家对象不等于换角。只在明确同一角色的切区上下文中
            // 保留托管进度；登出、兼容失效和其他不可恢复边界仍清理。
            if (Game.IsCompatible && Game.IsLoggedIn && !loggingOut && session.ConfirmedOwner is not null
                && achievementTransitionOwner == session.ConfirmedOwner)
            {
                if (!AchievementCompletionReady)
                    SetAchievementCompletionWait("transition", "achievement.progress.pausedTransition");
                return;
            }
            if (AchievementCompletionReady || achievementCompletionDraft is not null || achievementCounters.Count != 0
                || previousAchievementCounterSlot is not null)
            {
                ClearAchievementProgress();
                AchievementResults = new([], 0);
                achievementQueryRevision++;
                achievementQueryRequested = true;
                achievementQueryCancellation?.Cancel();
            }
            if (!AchievementCompletionReady)
                SetAchievementCompletionWait(loggingOut ? "loggingOut" : !Game.IsCompatible ? "incompatible"
                    : !Game.IsLoggedIn ? "loggedOut" : !session.CanRead ? "session" : "runtime",
                    !Game.IsCompatible ? "achievement.completion.incompatible" : "achievement.completion.waitingRuntime");
            return;
        }
        if (achievementProgressFaulted || achievementCatalog.Count == 0)
            return;
        if (achievementCompletionRequested && now >= nextAchievementCompletion)
        {
            var canRequest = !InventoryCacheResetBusy && !achievementCompletionLoadDispatched
                && now >= nextAchievementCompletionLoad;
            var load = Game.EnsureAchievementCompletionLoaded(canRequest);
            if (load == AchievementCompletionLoadResult.RequestSent)
            {
                achievementCompletionLoadDispatched = true;
                nextAchievementCompletionLoad = now.AddSeconds(10);
                Trace.Event("achievements.completion.request");
            }
            if (load != AchievementCompletionLoadResult.Ready)
            {
                achievementCompletionDraft = null;
                achievementCompletionOffset = 0;
                var notice = load switch
                {
                    AchievementCompletionLoadResult.RequestSent or AchievementCompletionLoadResult.WaitingForReply => "achievement.completion.waitingReply",
                    AchievementCompletionLoadResult.NotRequested when InventoryCacheResetBusy => "achievement.completion.waitingMaintenance",
                    AchievementCompletionLoadResult.NotRequested when !achievementCompletionLoadDispatched => "achievement.completion.preparing",
                    AchievementCompletionLoadResult.NotRequested => "achievement.completion.retry",
                    AchievementCompletionLoadResult.Incompatible => "achievement.completion.incompatible",
                    AchievementCompletionLoadResult.RequestUnavailable or AchievementCompletionLoadResult.CompletionUnavailable
                        or AchievementCompletionLoadResult.ListUnreadable => "achievement.completion.unavailable",
                    _ => "achievement.completion.waitingRuntime"
                };
                var reason = load == AchievementCompletionLoadResult.NotRequested
                    ? InventoryCacheResetBusy ? "maintenance"
                        : achievementCompletionLoadDispatched ? "notLoadedAfterRequest" : "throttled"
                    : load.ToString();
                SetAchievementCompletionWait(reason, notice);
                nextAchievementCompletion = now.AddMilliseconds(250);
            }
            else
            {
                var requestedIds = achievementCatalog.Skip(achievementCompletionOffset).Take(128)
                    .Select(x => x.Id).ToArray();
                var readResult = Game.TryReadAchievementCompletion(requestedIds, out var chunk);
                var readSucceeded = readResult == AchievementCompletionReadResult.Ready;
                var completeChunk = readSucceeded && HasCompleteAchievementChunk(requestedIds, chunk);
                if (!completeChunk)
                {
                    achievementCompletionDraft = null;
                    achievementCompletionOffset = 0;
                    var reason = readSucceeded ? "partial" : AchievementCompletionReadReason(readResult);
                    Trace.Event("achievements.completion.chunkRejected",
                        $"reason={reason};requested={requestedIds.Length};received={chunk.Count}");
                    SetAchievementCompletionWait("incompleteChunk", "achievement.completion.unavailable");
                    nextAchievementCompletion = now.AddSeconds(2);
                }
                else
                {
                    SetAchievementCompletionWait("reading", "achievement.completion.reading");
                    achievementCompletionDraft ??= [];
                    foreach (var pair in chunk)
                        achievementCompletionDraft[pair.Key] = pair.Value;
                    achievementCompletionOffset += requestedIds.Length;
                    if (achievementCompletionOffset >= achievementCatalog.Count)
                    {
                        // 分片读取期间可能已收到单项满计数；旧分片不得覆盖该完成证据。
                        foreach (var pair in achievementCompletion)
                            if (pair.Value == AchievementCompletion.Complete)
                                achievementCompletionDraft[pair.Key] = pair.Value;
                        achievementCompletion = achievementCompletionDraft.ToFrozenDictionary();
                        AchievementFactsRevision++;
                        achievementCompletionDraft = null;
                        achievementCompletionRequested = false;
                        AchievementCompletionReady = true;
                        AchievementCompletionNotice = null;
                        achievementCompletionWaitReason = null;
                        achievementQueryRevision++;
                        achievementQueryRequested = true;
                        achievementQueryCancellation?.Cancel();
                        var completed = achievementCompletion.Count(x => x.Value == AchievementCompletion.Complete);
                        var incomplete = achievementCompletion.Count(x => x.Value == AchievementCompletion.Incomplete);
                        var unknown = Math.Max(0, achievementCatalog.Count - achievementCompletion.Count);
                        Trace.Event("achievements.completion.accept",
                            $"rows={achievementCompletion.Count};complete={completed};incomplete={incomplete};unknown={unknown}");
                    }
                }
            }
        }
        if (AchievementCounterBatchInProgress || now < nextAchievementCounter)
            return;
        nextAchievementCounter = now.AddMilliseconds(750);
        if (Game.TryReadAchievementProgress(out var sample) && sample.State == AchievementProgressState.Loaded
            && sample.Maximum > 0 && sample.Current <= sample.Maximum && achievementIds.Contains(sample.Id))
        {
            var id = sample.Id;
            var counter = new AchievementCounter(sample.Current, sample.Maximum, now);
            var slot = (id, counter.Current, counter.Maximum);
            var previousSlot = previousAchievementCounterSlot;
            previousAchievementCounterSlot = slot;
            // 共享槽没有角色字段，首次读到的Loaded可能属于进入页面/换角前的旧回包。
            // 首样本只作基线；本页观察到内容变化后才能归入当前会话，失败不算新回包。
            if (previousSlot is null || previousSlot == slot)
                return;
            var previous = achievementCounters.GetValueOrDefault(id);
            // 同一个共享槽持续存在不算新回包，不把旧计数的时间不断刷新。
            if (previous is null || previous.Current != counter.Current || previous.Maximum != counter.Maximum)
            {
                PublishAchievementCounters([new(id, counter)]);
                Trace.Event("achievements.counter.observed", $"achievementId={id}");
            }
        }
    }

    public string? ExportAchievements(bool csv)
    {
        if (!achievementsActive || updatesPaused || AchievementBusy || AchievementError is not null)
            return null;
        var result = AchievementExport.Create(AchievementResults.Rows, achievementCompletion, achievementCounters, DateTimeOffset.UtcNow, csv);
        Trace.Event("achievements.export", $"rows={AchievementResults.Total};csv={csv}");
        return result;
    }

    private void PauseAchievements()
    {
        ResetAchievements();
        achievementCatalogRequested = false;
    }
    private void DisposeAchievements()
    {
        achievementsActive = false;
        ResetAchievements();
    }
}
