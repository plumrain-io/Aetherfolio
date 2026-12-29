using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private static readonly TimeSpan AchievementCounterResponsePollInterval = TimeSpan.FromMilliseconds(50);
    private const string AchievementProgressTransitionPause = "achievement.progress.pausedTransition";
    private sealed record AchievementRequest(uint Id, long Scope, bool Dispatched = false,
        bool WitnessedRequested = false, DateTimeOffset Deadline = default,
        bool CrossedTransition = false, bool RecoveryUsed = false, DateTimeOffset? ResetObservedAt = null);
    private AchievementRequest? achievementRequest;
    private readonly Queue<uint> achievementRequestQueue = new();
    private bool achievementCounterBatchActive;
    private bool achievementCounterBatchPaused;
    private DateTimeOffset? achievementCounterPauseStarted;
    private long achievementCounterBatchScope;
    private ulong? achievementCounterBatchOwner, achievementTransitionOwner;
    private Dictionary<uint, AchievementCounter>? achievementCounterDraft;
    private int achievementCounterBatchProcessed, achievementCounterBatchTotal;
    // 刷新/离页不重置节流时间，不能借此重复下发；只保留常数规模托管状态。
    private DateTimeOffset nextAchievementResponsePoll;
    private string? achievementRequestBlock = "achievement.progress.unavailable";
    public uint AchievementRequestId
    {
        get; private set;
    }
    public string AchievementRequestStatus { get; private set; } = "achievement.progress.idle";
    public bool AchievementCounterBatchInProgress => achievementCounterBatchActive;
    public bool AchievementCounterBatchPaused => achievementCounterBatchPaused;
    public int AchievementCounterBatchProcessed => achievementCounterBatchProcessed;
    public int AchievementCounterBatchTotal => achievementCounterBatchTotal;
    public int AchievementCounterBatchRemaining => Math.Max(0, achievementCounterBatchTotal - achievementCounterBatchProcessed);
    public string? AchievementCounterRequestBlock
        => !achievementsActive || disposed || updatesPaused || InventoryCacheResetBusy
            || session.ConfirmedOwner is null || !Game.IsNativeAchievementProgressCompatible || !Game.IsLoggedIn ? "achievement.progress.unavailable"
        : achievementProgressFaulted ? "achievement.progress.failed"
        : achievementCounterBatchPaused ? AchievementProgressTransitionPause
        : !session.CanRead || !Game.IsRuntimeReady ? "achievement.progress.unavailable"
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
        if (AchievementRequestId == id && AchievementRequestStatus != "achievement.progress.idle")
            return AchievementRequestStatus;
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

    private void StartAchievementCounterBatch(IReadOnlyList<uint> ids)
    {
        if (ids.Count == 0)
            return;
        achievementRequestQueue.Clear();
        foreach (var id in ids)
            achievementRequestQueue.Enqueue(id);
        achievementCounterBatchActive = true;
        achievementCounterBatchPaused = false;
        achievementCounterPauseStarted = null;
        achievementCounterBatchScope = PersonalScopeRevision;
        achievementCounterBatchOwner = session.ConfirmedOwner;
        achievementCounterDraft = new Dictionary<uint, AchievementCounter>();
        achievementCounterBatchProcessed = 0;
        achievementCounterBatchTotal = achievementRequestQueue.Count;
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
        if (achievementCounterBatchActive || achievementRequest is not null)
            Game.StopAchievementProgressHook();
        achievementRequest = null;
        AchievementRequestId = 0;
        achievementRequestQueue.Clear();
        achievementCounterBatchActive = false;
        achievementCounterDraft = null;
        achievementCounterBatchPaused = false;
        achievementCounterPauseStarted = null;
        achievementCounterBatchOwner = achievementTransitionOwner = null;
        achievementCounterBatchProcessed = achievementCounterBatchTotal = 0;
        AchievementRequestStatus = "achievement.progress.idle";
        achievementRequestBlock = "achievement.progress.unavailable";
    }

    private void CompleteAchievementCounterBatch(string status, string? reason = null)
    {
        achievementRequest = null;
        achievementRequestQueue.Clear();
        // 单次替换冻结快照，UI不会读到逐行写入的中间批次状态。
        if (achievementCounterDraft is { Count: > 0 } draft && achievementCounterBatchScope == PersonalScopeRevision
            && Game.IsLoggedIn && achievementCounterBatchOwner == session.ConfirmedOwner)
            PublishAchievementCounters(draft);
        achievementCounterDraft = null;
        achievementCounterBatchActive = false;
        achievementCounterBatchPaused = false;
        achievementCounterPauseStarted = null;
        achievementCounterBatchOwner = null;
        AchievementRequestStatus = status;
        Game.StopAchievementProgressHook();
        previousAchievementCounterSlot = null;
        Trace.Event("achievements.progress.batchComplete", $"rows={achievementCounterBatchProcessed};total={achievementCounterBatchTotal};status={status};reason={reason ?? status}");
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
        Trace.Event("achievements.progress.batchPaused", $"rows={achievementCounterBatchProcessed};total={achievementCounterBatchTotal};reason=transition");
    }

    private void ResumeAchievementCounterBatch(DateTimeOffset now)
    {
        if (!achievementCounterBatchPaused || !Game.IsRuntimeReady)
            return;
        if (achievementCounterPauseStarted is { } start && now > start)
        {
            var elapsed = now - start;
            if (achievementRequest is { Dispatched: true } request)
                achievementRequest = request with
                {
                    Deadline = request.Deadline + elapsed
                };
        }
        // 恢复当帧即可接收暂停期间到达的回包，不额外等待暂停前的轮询间隔。
        nextAchievementResponsePoll = now;
        achievementCounterBatchPaused = false;
        achievementCounterPauseStarted = null;
        AchievementRequestStatus = achievementRequest is { Dispatched: true }
            ? "achievement.progress.waiting" : "achievement.progress.queued";
        Trace.Event("achievements.progress.batchResumed", $"rows={achievementCounterBatchProcessed};total={achievementCounterBatchTotal}");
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
            if (request.RecoveryUsed && now >= request.Deadline)
            {
                CompleteAchievementCounterBatch("achievement.progress.timeout");
                return;
            }
            Game.TryStartAchievementProgressHook(Game.EnqueueAchievementProgress);
            var result = Game.RequestAchievementProgress(request.Id, out var after);
            if (result != AchievementProgressDispatch.Sent)
            {
                CompleteAchievementCounterBatch(result == AchievementProgressDispatch.Busy
                    ? "achievement.progress.sharedBusy" : "achievement.progress.unavailable");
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
            CompleteAchievementCounterBatch("achievement.progress.timeout");
    }

    private void ReceiveAchievementProgress(AchievementRequest request, DateTimeOffset now)
    {
        if (Game.TryDequeueAchievementProgress(out var hooked))
        {
            if (hooked.Id != request.Id || hooked.Maximum == 0 || hooked.Current > hooked.Maximum)
            {
                CompleteAchievementCounterBatch("achievement.progress.interrupted", "callbackMismatch");
                return;
            }
            achievementCounterDraft ??= new Dictionary<uint, AchievementCounter>();
            achievementCounterDraft[request.Id] = new(hooked.Current, hooked.Maximum, now);
            achievementCounterBatchProcessed++;
            achievementRequest = null;
            AchievementRequestStatus = "achievement.progress.waiting";
            previousAchievementCounterSlot = (hooked.Id, hooked.Current, hooked.Maximum);
            if (achievementRequestQueue.Count == 0)
                CompleteAchievementCounterBatch("achievement.progress.received");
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
        if (sample.Id != request.Id || sample.Maximum == 0 || sample.Current > sample.Maximum)
        {
            CompleteAchievementCounterBatch("achievement.progress.interrupted", "sharedSlotMismatch");
            return;
        }
        achievementCounterDraft ??= new Dictionary<uint, AchievementCounter>();
        achievementCounterDraft[request.Id] = new(sample.Current, sample.Maximum, now);
        achievementCounterBatchProcessed++;
        achievementRequest = null;
        AchievementRequestStatus = "achievement.progress.waiting";
        previousAchievementCounterSlot = (sample.Id, sample.Current, sample.Maximum);
        if (achievementRequestQueue.Count == 0)
            CompleteAchievementCounterBatch("achievement.progress.received");
    }
}
