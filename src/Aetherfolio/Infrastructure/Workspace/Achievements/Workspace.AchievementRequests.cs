using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private static readonly TimeSpan AchievementCounterResponsePollInterval = TimeSpan.FromMilliseconds(50);
    private const string AchievementProgressTransitionPause = "achievement.progress.pausedTransition";
    private sealed record AchievementRequest(uint Id, long Scope, bool Dispatched = false,
        bool WitnessedRequested = false, DateTimeOffset Deadline = default,
        DateTimeOffset DispatchAfter = default, bool CrossedTransition = false, bool RecoveryUsed = false, DateTimeOffset? ResetObservedAt = null);
    private AchievementRequest? achievementRequest;
    private readonly Queue<uint> achievementRequestQueue = new();
    private uint[] deferredAchievementIds = [];
    private bool achievementCounterBatchActive;
    private bool achievementCounterBatchPaused;
    private DateTimeOffset? achievementCounterPauseStarted;
    private long achievementCounterBatchScope;
    private ulong? achievementCounterBatchOwner, achievementTransitionOwner;
    private Dictionary<uint, AchievementCounter>? achievementCounterDraft;
    private int achievementCounterBatchTotal, achievementCounterBatchSkipped, achievementCounterBatchSucceeded;
    private readonly Dictionary<uint, string> achievementCounterBatchFailures = new();
    // 回复轮询不增加原生请求次数。
    private DateTimeOffset nextAchievementResponsePoll;
    private string? achievementRequestBlock = "achievement.progress.unavailable";
    public uint AchievementRequestId
    {
        get; private set;
    }
    public string AchievementRequestStatus { get; private set; } = "achievement.progress.idle";
    public bool AchievementCounterBatchInProgress => achievementCounterBatchActive;
    public bool AchievementCounterBatchPaused => achievementCounterBatchPaused;
    public int AchievementCounterBatchProcessed => AchievementCounterBatchSucceeded + AchievementCounterBatchFailed + AchievementCounterBatchSkipped;
    public int AchievementCounterBatchTotal => achievementCounterBatchTotal;
    public int AchievementCounterBatchRemaining => Math.Max(0, achievementCounterBatchTotal - AchievementCounterBatchProcessed);
    public int AchievementCounterBatchSkipped => achievementCounterBatchSkipped;
    public int AchievementCounterBatchSucceeded => achievementCounterBatchSucceeded;
    public int AchievementCounterBatchFailed => achievementCounterBatchFailures.Count;
    public int AchievementCounterBatchNotExecuted => AchievementCounterBatchInProgress ? 0 : AchievementCounterBatchRemaining;
    public IReadOnlyDictionary<uint, string> AchievementCounterBatchFailures => achievementCounterBatchFailures;
    // 按完整目录补齐名称，不依赖当前表格的筛选、排序或可见行。
    public (uint Id, string Name, string Reason)[] GetAchievementFailureDetails()
        => achievementCounterBatchActive || achievementCounterBatchFailures.Count == 0 ? []
            : achievementCatalog.Where(row => achievementCounterBatchFailures.ContainsKey(row.Id))
            .Select(row => (row.Id, row.Name, achievementCounterBatchFailures[row.Id])).ToArray();

    public string? AchievementCounterRequestBlock
        => !achievementsActive || disposed || updatesPaused || InventoryCacheResetBusy
            || session.ConfirmedOwner is null || !Game.IsNativeAchievementProgressCompatible || !Game.IsLoggedIn ? "achievement.progress.unavailable"
        : achievementProgressFaulted ? "achievement.progress.failed"
        : achievementCounterBatchPaused ? AchievementProgressTransitionPause
        : !session.CanRead || !Game.IsRuntimeReady ? "achievement.progress.unavailable"
        : achievementHistoryTask is not null ? "common.loading"
        : achievementRequestBlock;
    public string? AchievementCounterBatchRequestBlock
        => AchievementCounterRequestBlock
        ?? (AchievementCounterBatchInProgress ? "achievement.progress.waiting"
            : AchievementError is { } error ? error
            : AchievementBusy ? "common.loading"
            : !AchievementCompletionReady ? "achievement.completion.preparing"
            : AchievementResults.Rows.Any(CanRefreshAchievementCounter) ? null : "achievement.counterBatch.noIncomplete");

    private bool CanRefreshAchievementCounter(uint id)
        => achievementIds.Contains(id) && CompletionFor(id) == AchievementCompletion.Incomplete;
    private bool CanRefreshAchievementCounter(AchievementEntry row) => CanRefreshAchievementCounter(row.Id);

    public string AchievementRequestStatusFor(uint id)
    {
        if (achievementCounterBatchFailures.TryGetValue(id, out var reason))
            return reason;
        if (AchievementRequestId == id && HasDeferredAchievementCounters)
            return "achievement.progress.resumeLater";
        if (AchievementRequestId == id && (AchievementCounterBatchInProgress || AchievementCounterBatchTotal == 1))
            return AchievementRequestStatus;
        if (CounterFor(id) is not null)
            return "achievement.progress.known";
        return AchievementRequestBlock(id) ?? "achievement.progress.idle";
    }
    public string? AchievementRequestBlock(uint id)
        => !achievementIds.Contains(id) ? "achievement.progress.unavailable"
        : AchievementCounterRequestBlock ?? (AchievementCounterBatchInProgress ? "achievement.progress.waiting" : null);

    public void RequestAchievementCounter(uint id)
    {
        if (AchievementRequestBlock(id) is not null || AchievementCounterBatchInProgress
            || !achievementIds.Contains(id))
            return;
        StartAchievementCounterBatch([id]);
    }

    public bool RequestAchievementCounters(IEnumerable<uint> ids)
    {
        if (AchievementCounterRequestBlock is not null || !AchievementCompletionReady
            || AchievementBusy || AchievementError is not null)
            return false;
        // 已有计数仍可能过时；显式刷新应覆盖全部命中的未完成项。
        var queued = ids.Take(20_000).Where(CanRefreshAchievementCounter)
            .Distinct().Take(20_000).ToArray();
        if (queued.Length == 0)
            return false;
        StartAchievementCounterBatch(queued);
        return true;
    }

    private bool CanResumeAchievementCounters => !AchievementBusy && AchievementError is null
        && AchievementCounterRequestBlock is null && achievementCounterBatchScope == PersonalScopeRevision
        && achievementCounterBatchOwner == session.ConfirmedOwner;
    public bool CanRetryFailedAchievementCounters => CanResumeAchievementCounters
        && achievementCounterBatchFailures.Count > 0 && deferredAchievementIds.Length == 0;
    public bool HasDeferredAchievementCounters => deferredAchievementIds.Length > 0;
    public bool CanContinueAchievementCounters => CanResumeAchievementCounters && HasDeferredAchievementCounters;

    public void ContinueAchievementCounters()
    {
        if (CanContinueAchievementCounters)
            StartAchievementCounterBatch(deferredAchievementIds, resume: true);
    }

    public bool RetryFailedAchievementCounters()
    {
        if (!CanRetryFailedAchievementCounters)
            return false;
        var ids = achievementCounterBatchFailures.Keys.Where(achievementIds.Contains).ToArray();
        if (ids.Length == 0)
            return false;
        StartAchievementCounterBatch(ids);
        return true;
    }

    private void StartAchievementCounterBatch(IReadOnlyList<uint> ids, bool resume = false)
    {
        if (ids.Count == 0)
            return;
        achievementRequestQueue.Clear();
        deferredAchievementIds = [];
        foreach (var id in ids)
            achievementRequestQueue.Enqueue(id);
        achievementCounterBatchActive = true;
        achievementCounterBatchPaused = false;
        achievementCounterPauseStarted = null;
        achievementCounterBatchScope = PersonalScopeRevision;
        achievementCounterBatchOwner = session.ConfirmedOwner;
        achievementCounterDraft = new Dictionary<uint, AchievementCounter>();
        if (!resume)
        {
            achievementCounterBatchSkipped = 0;
            achievementCounterBatchSucceeded = 0;
            achievementCounterBatchFailures.Clear();
            achievementCounterBatchTotal = achievementRequestQueue.Count;
        }
        AchievementRequestId = achievementRequestQueue.Peek();
        AchievementRequestStatus = "achievement.progress.queued";
        Trace.Event("achievements.progress.batchQueued", $"rows={achievementCounterBatchTotal}");
    }

    public void CancelAchievementCounterBatch()
    {
        if (!AchievementCounterBatchInProgress)
            return;
        CompleteAchievementCounterBatch("achievement.progress.interrupted");
    }

    private void ClearAchievementRequest()
    {
        if (achievementCounterBatchActive)
            CompleteAchievementCounterBatch("achievement.progress.interrupted", "reset");
        achievementRequest = null;
        AchievementRequestId = 0;
        deferredAchievementIds = [];
        achievementRequestQueue.Clear();
        achievementCounterBatchActive = false;
        achievementCounterDraft = null;
        achievementCounterBatchPaused = false;
        achievementCounterPauseStarted = null;
        achievementCounterBatchOwner = achievementTransitionOwner = null;
        achievementCounterBatchTotal = 0;
        achievementCounterBatchSkipped = 0;
        achievementCounterBatchSucceeded = 0;
        achievementCounterBatchFailures.Clear();
        AchievementRequestStatus = "achievement.progress.idle";
        achievementRequestBlock = "achievement.progress.unavailable";
    }

    private void CompleteAchievementCounterBatch(string status, string? reason = null)
    {
        if (status == "achievement.progress.received")
        {
            achievementCounterBatchFailures.Clear();
            deferredAchievementIds = [];
        }
        // 已派发但被取消的项属于跳过；尚未派发的项计入未执行。
        if (status == "achievement.progress.sharedBusy" && achievementRequest is { Dispatched: false } waiting)
            deferredAchievementIds = [waiting.Id, .. achievementRequestQueue];
        else if (achievementRequest is { Dispatched: true })
            achievementCounterBatchSkipped++;
        achievementRequest = null;
        achievementRequestQueue.Clear();
        achievementCounterBatchActive = false;
        achievementCounterBatchPaused = false;
        achievementCounterPauseStarted = null;
        AchievementRequestStatus = status;
        Game.StopAchievementProgressHook();
        previousAchievementCounterSlot = null;

        var draft = achievementCounterDraft;
        achievementCounterDraft = null;
        if (draft is { Count: > 0 })
        {
            // 写入目标在采集前绑定，换角后不向新角色的界面发布旧结果。
            SaveAchievementCounters(draft);
            if (achievementCounterBatchScope == PersonalScopeRevision && Game.IsLoggedIn
                && achievementCounterBatchOwner == session.ConfirmedOwner)
                PublishAchievementCounters(draft);
        }
        Trace.Event("achievements.progress.batchComplete",
            $"total={AchievementCounterBatchTotal};succeeded={AchievementCounterBatchSucceeded};failed={AchievementCounterBatchFailed};" +
            $"skipped={AchievementCounterBatchSkipped};notExecuted={AchievementCounterBatchNotExecuted};status={status};reason={reason ?? status}");
    }

    private void FinishAchievementItem(AchievementRequest request, string? failure = null, bool skipped = false)
    {
        if (skipped)
            achievementCounterBatchSkipped++;
        else if (failure is not null)
        {
            achievementCounterBatchFailures[request.Id] = failure;
            Trace.Event("achievements.progress.itemFailed", $"achievementId={request.Id};reason={failure}");
        }
        else
            achievementCounterBatchSucceeded++;

        achievementRequest = null;
        if (achievementRequestQueue.Count != 0)
        {
            AchievementRequestStatus = "achievement.progress.queued";
            return;
        }
        var status = AchievementCounterBatchTotal == 1 && failure is not null ? failure
            : AchievementCounterBatchFailed > 0 || AchievementCounterBatchSkipped > 0
                ? "achievement.progress.partial" : "achievement.progress.received";
        CompleteAchievementCounterBatch(status);
    }

    private void AcceptAchievementReply(AchievementRequest request, AchievementProgressSample sample, DateTimeOffset now)
    {
        if (sample.Id != request.Id || !sample.HasValidCounter)
        {
            var reason = sample.Id != request.Id ? "achievement.progress.mismatch" : "achievement.progress.invalid";
            FinishAchievementItem(request, reason);
            return;
        }
        achievementCounterDraft![request.Id] = new(sample.Current, sample.Maximum, now);
        FinishAchievementItem(request);
    }

    private void PauseAchievementCounterBatch(DateTimeOffset now)
    {
        if (!achievementCounterBatchActive || achievementCounterBatchPaused)
            return;
        achievementCounterBatchPaused = true;
        achievementCounterPauseStarted = now;
        if (achievementRequest is { Dispatched: true } request)
            achievementRequest = request with
            {
                CrossedTransition = true,
                ResetObservedAt = null
            };
        AchievementRequestStatus = AchievementProgressTransitionPause;
        Trace.Event("achievements.progress.batchPaused", $"rows={AchievementCounterBatchProcessed};total={achievementCounterBatchTotal};reason=transition");
    }

    private void ResumeAchievementCounterBatch(DateTimeOffset now)
    {
        if (!achievementCounterBatchPaused || !Game.IsRuntimeReady)
            return;
        if (achievementCounterPauseStarted is { } start && now > start)
        {
            var elapsed = now - start;
            if (achievementRequest is { } request && request.Deadline != default)
                achievementRequest = request with
                {
                    Deadline = request.Deadline + elapsed,
                    DispatchAfter = request.DispatchAfter == default ? default : request.DispatchAfter + elapsed
                };
        }
        // 恢复当帧即可接收暂停期间到达的回包，不额外等待暂停前的轮询间隔。
        nextAchievementResponsePoll = now;
        achievementCounterBatchPaused = false;
        achievementCounterPauseStarted = null;
        AchievementRequestStatus = achievementRequest is { Dispatched: true }
            ? "achievement.progress.waiting" : "achievement.progress.queued";
        Trace.Event("achievements.progress.batchResumed", $"rows={AchievementCounterBatchProcessed};total={achievementCounterBatchTotal}");
    }

    // UI只提交查询范围；Framework串行请求共享槽，UI不在逐行绘制时发出请求。
    private void UpdateAchievementRequest(NotebookActivity activity, DateTimeOffset now, bool loggingOut)
    {
        if (AchievementCounterBatchInProgress && (achievementCounterBatchScope != PersonalScopeRevision
            || achievementCounterBatchOwner != session.ConfirmedOwner))
        {
            CompleteAchievementCounterBatch("achievement.progress.interrupted", "scopeChanged");
            return;
        }

        // 硬边界先于切区暂停：退出、兼容失效或维护不能被Transition标志掩盖。
        var unavailable = !Game.IsNativeAchievementProgressCompatible || !Game.IsLoggedIn || session.ConfirmedOwner is null
            || InventoryCacheResetBusy || loggingOut;
        if (unavailable)
        {
            achievementTransitionOwner = null;
            achievementRequestBlock = "achievement.progress.unavailable";
            if (AchievementCounterBatchInProgress)
                CompleteAchievementCounterBatch(achievementRequestBlock,
                    loggingOut ? "loggingOut" : InventoryCacheResetBusy ? "maintenance" : $"activity:{activity}");
            return;
        }
        // 同一已确认角色的切区允许玩家对象暂时卸载。只保留托管数据，
        // 原生访问仍等CanRead与区域稳定；没有切区证据的失效不会开启暂停。
        var transitionPause = (activity & NotebookActivity.Transition) != 0
            || (achievementTransitionOwner == session.ConfirmedOwner && (!Game.IsRuntimeReady || !session.CanRead));
        if (transitionPause)
        {
            achievementTransitionOwner = session.ConfirmedOwner;
            achievementRequestBlock = AchievementProgressTransitionPause;
            PauseAchievementCounterBatch(now);
            return;
        }
        achievementTransitionOwner = null;
        if (achievementCounterBatchPaused)
            ResumeAchievementCounterBatch(now);

        // 制作、采集/钓鱼、施法、战斗和普通占用均不冲突；共享槽仍由本批次独占调度。
        achievementRequestBlock = !session.CanRead || !Game.IsRuntimeReady ? "achievement.progress.unavailable" : null;
        if (!AchievementCounterBatchInProgress)
            return;
        if (achievementRequest is null && achievementRequestQueue.Count > 0)
        {
            var id = achievementRequestQueue.Dequeue();
            achievementRequest = new(id, PersonalScopeRevision);
            AchievementRequestId = id;
            AchievementRequestStatus = "achievement.progress.queued";
        }
        if (achievementRequest is not { } request)
            return;
        if (request.Scope != PersonalScopeRevision)
        {
            CompleteAchievementCounterBatch("achievement.progress.interrupted", "scopeChanged");
            return;
        }
        if (achievementRequestBlock is { } blocked)
        {
            CompleteAchievementCounterBatch(blocked, $"activity:{activity}");
            return;
        }
        if (!request.Dispatched)
        {
            if (now < request.DispatchAfter)
                return;
            if (request.RecoveryUsed && now >= request.Deadline)
            {
                FinishAchievementItem(request, "achievement.progress.timeout");
                return;
            }
            Game.TryStartAchievementProgressHook(Game.EnqueueAchievementProgress);
            var result = Game.RequestAchievementProgress(request.Id, out var after);
            if (result == AchievementProgressDispatch.Unavailable)
            {
                CompleteAchievementCounterBatch("achievement.progress.unavailable", "hostUnavailable");
                return;
            }
            if (result == AchievementProgressDispatch.MissingRow)
            {
                FinishAchievementItem(request, "achievement.progress.missing", skipped: true);
                return;
            }
            if (result != AchievementProgressDispatch.Sent)
            {
                // 未发送请求时才允许有限等待；不覆盖忙槽、不重放已发送的请求。
                if (!request.RecoveryUsed
                    && (request.Deadline == default || now < request.Deadline))
                {
                    AchievementRequestStatus = result == AchievementProgressDispatch.Busy
                        ? "achievement.progress.waitingSlot" : "achievement.progress.checkingSlot";
                    achievementRequest = request with
                    {
                        Deadline = request.Deadline == default ? now.AddSeconds(2) : request.Deadline,
                        DispatchAfter = now.AddMilliseconds(250)
                    };
                    return;
                }
                if (result == AchievementProgressDispatch.Busy && !request.RecoveryUsed)
                    CompleteAchievementCounterBatch("achievement.progress.sharedBusy");
                else
                    FinishAchievementItem(request, result == AchievementProgressDispatch.Busy
                        ? "achievement.progress.sharedBusy" : "achievement.progress.unstable");
                return;
            }
            achievementRequest = request with
            {
                Dispatched = true,
                Deadline = now.AddSeconds(5),
                WitnessedRequested = after?.State == AchievementProgressState.Requested
            };
            nextAchievementResponsePoll = now.Add(AchievementCounterResponsePollInterval);
            AchievementRequestStatus = "achievement.progress.waiting";
            Trace.Event("achievements.progress.sent", $"achievementId={request.Id}");
            return;
        }
        // Framework下一帧可能已晚于截止时间，但回复早已到达；先消费受检回包再判超时。
        ReceiveAchievementProgress(request, now);
        if (achievementRequest is { Dispatched: true } pending && now >= pending.Deadline)
            FinishAchievementItem(pending, "achievement.progress.timeout");
    }

    private void ReceiveAchievementProgress(AchievementRequest request, DateTimeOffset now)
    {
        // 只消费匹配的回包；如同一帧已有正确回复，不因队首的无关回复丢掉它。
        for (var i = 0; i < 16 && Game.TryDequeueAchievementProgress(out var hooked); i++)
        {
            if (hooked.Id != request.Id && AchievementCounterBatchTotal > 1)
                continue;
            AcceptAchievementReply(request, hooked, now);
            return;
        }
        // 到期时也核对一次共享槽，不能因50ms轮询节流丢掉已完成的结果。
        if (now < nextAchievementResponsePoll && now < request.Deadline)
            return;
        nextAchievementResponsePoll = now.Add(AchievementCounterResponsePollInterval);
        if (!Game.TryReadAchievementProgress(out var sample))
            return;
        if (sample.State == AchievementProgressState.Invalid && request.CrossedTransition && !request.RecoveryUsed
            && now < request.Deadline)
        {
            // 只有切区后连续两次明确为空才恢复当前项，且每项最多一次。
            // Requested槽不重发；真正派发时原生适配器仍会再次核验共享槽是否忙。
            if (request.ResetObservedAt is not { } resetAt)
                achievementRequest = request with
                {
                    ResetObservedAt = now
                };
            else if (now - resetAt >= AchievementCounterResponsePollInterval)
            {
                achievementRequest = request with
                {
                    Dispatched = false,
                    WitnessedRequested = false,
                    RecoveryUsed = true,
                    ResetObservedAt = null
                };
                AchievementRequestStatus = "achievement.progress.queued";
                Trace.Event("achievements.progress.transitionRetry", $"achievementId={request.Id}");
            }
            return;
        }
        if (request.ResetObservedAt is not null)
            achievementRequest = request = request with
            {
                ResetObservedAt = null
            };
        if (sample.State == AchievementProgressState.Requested)
        {
            achievementRequest = request with
            {
                WitnessedRequested = true
            };
            return;
        }
        if (sample.State != AchievementProgressState.Loaded || !request.WitnessedRequested)
            return;
        AcceptAchievementReply(request, sample, now);
    }
}
