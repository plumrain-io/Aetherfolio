using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Integrations;

using Dalamud.Game.ClientState.Conditions;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private readonly RetainerRefreshRun retainerRun = new();
    private readonly RetainerAutomationInterlock retainerInterlock;
    private sealed record RetainerRunRequest(ulong Owner, RetainerWithdrawalItem[]? Items, ulong[]? Allowed,
        IReadOnlyDictionary<ItemKey, long>? TopUpLimits);
    public sealed record SourcePreview(IReadOnlyList<RetainerWithdrawalItem> Items, IReadOnlyList<WithdrawalSource> Sources,
        IReadOnlySet<ulong> Allowed, WithdrawalVisitPlan Plan, long Quantity, IReadOnlyDictionary<ItemKey, long>? TopUpLimits);
    public SourcePreview? WithdrawalPreview
    {
        get; private set;
    }
    // 已退出名单者的别名在本会话内仍然保留，不能只检查 AliasFor 是否非零。
    // 仅比较身份和顺序，不因缓存重采样让用户反复确认。刷新预估时仍沿用原授权交集。
    public bool WithdrawalPreviewCurrent(IReadOnlyList<RetainerWithdrawalItem> items)
    {
        var owners = RetainerInventory.Owners;
        if (disposed || updatesPaused || InventoryCacheResetBusy || !session.CanRead
            || WithdrawalPreview is not { } preview || !preview.Items.SequenceEqual(items)
            || preview.Sources.Count != owners.Count)
            return false;
        for (var i = 0; i < owners.Count; i++)
            if (RetainerInventory.AliasFor(preview.Sources[i].Token) != owners[i].Alias)
                return false;
        return true;
    }
    private WithdrawalSource[] visitSources = [];
    private readonly HashSet<ulong> visitedRetainers = [];
    public WithdrawalMode PreviewMode
    {
        get; private set;
    }
    public WithdrawalMode RunMode => withdrawal?.Mode ?? WithdrawalMode.Fixed;
    public IReadOnlyDictionary<ItemKey, long>? RunLimits
    {
        get; private set;
    }
    public int WithdrawalNotVisited => visitSources.Length - visitedRetainers.Count;

    public void PreviewWithdrawal(IReadOnlyList<RetainerWithdrawalItem> items, IReadOnlySet<ulong>? allowed = null,
        WithdrawalMode mode = WithdrawalMode.Fixed)
    {
        if (disposed || RetainerAutomationBusy || !session.CanRead || items.Count == 0)
            return;
        PreviewMode = mode;
        Dictionary<ItemKey, long>? limits = null;
        if (mode == WithdrawalMode.TopUp)
        {
            var bag = Game.Snapshot;
            if (bag.Quality != DataQuality.Fresh || !bag.IsComplete)
            {
                WithdrawalPreview = null;
                NoticeKey = "retainer.withdraw.freshBagRequired";
                return;
            }
            limits = items.ToDictionary(x => x.Key, x => Math.Max(0, x.Quantity - bag.GetCount(x.Key).Quantity!.Value));
        }
        var requested = new RetainerWithdrawal(items, limits);
        var sources = RetainerInventory.Owners.Select(x => RetainerInventory.TokenFor(x.Alias)).Where(x => x != 0)
            .Select(x => WithdrawalSource.From(x, RetainerInventory.Snapshot(x))).ToArray();
        var eligible = sources.Where(x => allowed == null || allowed.Contains(x.Token)).ToArray();
        WithdrawalPreview = new(items.ToArray(), sources, eligible.Select(x => x.Token).ToHashSet(),
            WithdrawalVisitPlan.Estimate(requested.Remaining, eligible), requested.Remaining.Values.Sum(), limits);
    }

    public bool StartPreviewedWithdrawal(IReadOnlyList<RetainerWithdrawalItem> items)
    {
        if (WithdrawalPreview is not { } preview || !WithdrawalPreviewCurrent(items)
            || preview.Plan.Visits.Count == 0)
            return false;
        return RequestRetainerRefresh(items, preview.Allowed, preview.TopUpLimits);
    }
    private RetainerRunRequest? requestedRetainerRun;
    private int cancelRetainerRun;
    private RetainerWithdrawal? withdrawal;
    private readonly Dictionary<ulong, IReadOnlyList<RetainerWithdrawalSlot>> withdrawalHints = [];
    private uint activeRetainerObject;
    private ulong retainerRunOwner;
    private enum WithdrawalStep
    {
        None, Context, Numeric, Transfer, Recapture
    }
    private WithdrawalStep withdrawalStep;
    private DateTimeOffset withdrawalDeadline, nextWithdrawalStep, lastRetainerUi, nextRetainerAutomationTick;
    private RetainerRefreshPhase publishedRetainerPhase;
    private string? retainerStartBlock, stopAfterTransfer;
    public RetainerRefreshRun RetainerRun => retainerRun;
    public bool RetainerAutomationBusy => retainerRun.Active || requestedRetainerRun is not null;
    public bool RetainerWithdrawalRunning => withdrawal is not null;
    public long RetainerRetrievedQuantity => withdrawal?.Retrieved ?? 0;
    public IReadOnlyDictionary<ItemKey, long> RetainerWithdrawalRemaining => withdrawal?.Remaining
        ?? new Dictionary<ItemKey, long>();
    public string? RetainerStartBlock => retainerStartBlock;
    public string? RetainerAutomationStatus
    {
        get; private set;
    }

    /// <summary>UI只排托管请求，开始/取消/IPC和原生动作均在Framework消费。</summary>
    internal bool RequestRetainerRefresh(IReadOnlyList<RetainerWithdrawalItem>? items = null, IReadOnlySet<ulong>? allowed = null,
        IReadOnlyDictionary<ItemKey, long>? topUpLimits = null)
    {
        if (disposed || RetainerAutomationBusy || session.ConfirmedOwner is not { } owner || owner == 0)
            return false;
        if (items is not null)
            _ = new RetainerWithdrawal(items, topUpLimits);
        requestedRetainerRun = new(owner, items?.ToArray(), allowed?.ToArray(), topUpLimits?.ToDictionary());
        WithdrawalPreview = null;
        return true;
    }

    public void RequestCancelRetainerRefresh() => Interlocked.Exchange(ref cancelRetainerRun, 1);

    private void StopRetainerAutomation(bool reset = false)
    {
        if (retainerRun.Active && withdrawal?.Pending is not null)
        {
            RetainerAutomationStatus = "retainer.withdraw.unconfirmed";
            if (!reset)
            {
                inventoryRefresh.Signal(DateTimeOffset.UtcNow);
                refreshRequested = true;
            }
        }
        requestedRetainerRun = null;
        withdrawalHints.Clear();
        activeRetainerObject = 0;
        retainerRun.Cancel();
        RetainerInventory.CancelFullRefreshVisit();
        withdrawalStep = WithdrawalStep.None;
        if (reset)
        {
            WithdrawalPreview = null;
            PreviewMode = WithdrawalMode.Fixed;
            RunLimits = null;
            visitSources = [];
            visitedRetainers.Clear();
            retainerRun.Reset();
            withdrawal = null;
            retainerRunOwner = 0;
            RetainerAutomationStatus = null;
        }
    }

    private string? RetainerSafetyBlock()
    {
        if (!session.CanRead || !Game.IsRuntimeReady || updatesPaused || InventoryCacheResetBusy
            || conditions[ConditionFlag.LoggingOut] || !conditions[ConditionFlag.OccupiedSummoningBell]
            || ReadInventoryRefreshActivity(true) != InventoryActivityBlock.None)
            return "retainer.refresh.openBell";
        if (!Game.CanInteractWithRetainers)
            return "retainer.refresh.unsupported";
        if (!RetainerInventory.CacheWritable)
            return "storage.cacheReadOnly";
        if (Game.RetainerDialogOpen("SelectYesno") || Game.RetainerDialogOpen("RetainerSellList")
            || Game.RetainerDialogOpen("RetainerItemTransferProgress"))
            return "retainer.refresh.interrupted";
        return retainerInterlock.Check();
    }

    private void UpdateRetainerAutomation(DateTimeOffset now)
    {
        if (Interlocked.Exchange(ref cancelRetainerRun, 0) != 0)
            StopRetainerAutomation();
        if (now < nextRetainerAutomationTick && requestedRetainerRun is null)
            return;
        nextRetainerAutomationTick = now + (RetainerAutomationBusy ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(1));
        if (!RetainerAutomationBusy && Page != WorkspacePage.Retainers)
            return;
        retainerStartBlock = RetainerSafetyBlock();
        if (requestedRetainerRun is { } request)
        {
            requestedRetainerRun = null;
            var initial = retainerStartBlock is null ? Game.ReadRetainerInteraction(now) : null;
            if (request.Items is not null && !Game.CanWithdrawFromRetainers)
            {
                RejectRetainerStart("retainer.refresh.unsupported");
                return;
            }
            if (initial is not { ListOpen: true } || initial.Owner != request.Owner)
            {
                RejectRetainerStart(retainerStartBlock ?? "retainer.refresh.openBell");
                return;
            }
            var nextWithdrawal = request.Items is null ? null : new RetainerWithdrawal(request.Items, request.TopUpLimits);
            // 名单实时身份只缩小授权。缓存可用于排序，但不证明现场数量或允许执行。
            var sources = nextWithdrawal == null ? Array.Empty<WithdrawalSource>() : initial.Targets
                .Where(token => request.Allowed == null || request.Allowed.Contains(token))
                .Select(token => WithdrawalSource.From(token, RetainerInventory.Snapshot(token))).ToArray();
            var targets = initial.Targets.ToArray();
            if (nextWithdrawal != null)
            {
                var first = WithdrawalVisitPlan.Estimate(nextWithdrawal.Remaining, sources).Visits.FirstOrDefault();
                targets = first == null ? [] : sources.OrderByDescending(x => x.Token == first.Token).Select(x => x.Token).ToArray();
            }
            if (targets.Length == 0 || !retainerRun.Start(request.Owner, targets, now))
            {
                RejectRetainerStart("retainer.withdraw.noSources");
                return;
            }
            visitSources = sources;
            visitedRetainers.Clear();
            stopAfterTransfer = null;
            withdrawal = nextWithdrawal;
            RunLimits = request.TopUpLimits;
            PreviewMode = WithdrawalMode.Fixed;
            withdrawalHints.Clear();
            if (withdrawal is not null)
                foreach (var token in targets)
                    withdrawalHints[token] = RetainerInventory.Snapshot(token)?.Containers
                        .Where(c => c.PositionKind == SlotPositionKind.Storage).SelectMany(c => c.Locations)
                        .Select(s => new RetainerWithdrawalSlot(s.Item, s.Container, s.Slot, s.Quantity)).ToArray() ?? [];
            retainerRunOwner = request.Owner;
            lastRetainerUi = now;
            withdrawalStep = WithdrawalStep.None;
            activeRetainerObject = 0;
            nextWithdrawalStep = default;
            RetainerAutomationStatus = null;
            Trace.Info("inventory.retainer.run.started", $"mode={(withdrawal is null ? "refresh" : "withdraw")};owners={targets.Length}");
        }
        if (!retainerRun.Active)
            return;
        // 已发出的取物只允许继续读数对账。即使另一插件很快恢复空闲，也不能继续发动作。
        if (withdrawalStep == WithdrawalStep.Transfer && withdrawal?.Pending is not null
            && session.ConfirmedOwner == retainerRunOwner && retainerStartBlock is null
                or "retainer.refresh.otherPlugin" or "retainer.refresh.ipcUnavailable")
        {
            stopAfterTransfer ??= retainerStartBlock;
            if (stopAfterTransfer is not null)
            {
                var current = Game.ReadRetainerInteraction(now);
                if (now < withdrawalDeadline && current is { InventoryOpen: true } && current.Owner == retainerRunOwner
                    && current.ActiveToken == retainerRun.Target && current.ObjectId == activeRetainerObject && current.ObjectId != 0)
                {
                    UpdateRetainerWithdrawal(current, now);
                    if (withdrawal.Pending is not null)
                        return;
                }
                retainerRun.Fail(stopAfterTransfer);
                FinishRetainerAutomation();
                return;
            }
        }
        if (retainerStartBlock is not null || session.ConfirmedOwner != retainerRunOwner)
        {
            retainerRun.Fail(retainerStartBlock ?? "retainer.refresh.interrupted");
            FinishRetainerAutomation();
            return;
        }
        var ui = Game.ReadRetainerInteraction(now);
        if (ui is null)
        {
            if (now - lastRetainerUi > TimeSpan.FromSeconds(10))
            {
                retainerRun.Fail("retainer.refresh.timeout");
                FinishRetainerAutomation();
            }
            return;
        }
        lastRetainerUi = now;
        if (ui.ActiveToken == retainerRun.Target && ui.ObjectId != 0)
        {
            if (activeRetainerObject != 0 && activeRetainerObject != ui.ObjectId)
            {
                retainerRun.Fail("retainer.refresh.selectionChanged");
                FinishRetainerAutomation();
                return;
            }
            activeRetainerObject = ui.ObjectId;
        }
        var readingComplete = true;
        if (withdrawal is not null && retainerRun.Phase == RetainerRefreshPhase.Reading)
            readingComplete = UpdateRetainerWithdrawal(ui, now);
        var observation = new RetainerRefreshObservation(ui.Owner, true, ui.ListOpen, ui.MenuReady,
            ui.InventoryOpen, ui.ActiveToken, RetainerInventory.PositionReceipt,
            RetainerInventory.CacheWritePending, RetainerInventory.CacheWriteFailed)
        {
            TalkOpen = ui.TalkOpen
        };
        var before = retainerRun.Phase;
        var action = retainerRun.Next(observation, now, readingComplete);
        if (action is { } operation)
        {
            // 每个动作前现场重验IPC，不能使用30秒一次的状态面板缓存充当互斥。
            var conflict = RetainerSafetyBlock();
            if (conflict is not null || !Game.InteractWithRetainer(operation, retainerRun.Target, retainerRunOwner, now))
                RejectRetainerAction(operation.ToString(), conflict ?? "retainer.refresh.actionRejected");
            else
            {
                Trace.Event("inventory.retainer.run.dispatched", $"action={operation};phase={retainerRun.Phase}");
                retainerRun.Sent(operation, now, RetainerInventory.PositionReceipt?.Revision ?? 0);
                if (operation == RetainerRefreshAction.Select)
                    activeRetainerObject = 0;
                if (operation == RetainerRefreshAction.OpenInventory)
                {
                    if (withdrawal != null)
                        visitedRetainers.Add(retainerRun.Target);
                    RetainerInventory.RequestFullRefreshVisit(retainerRun.Target);
                    withdrawalStep = WithdrawalStep.None;
                }
            }
        }
        if (before == RetainerRefreshPhase.ReturningToList && retainerRun.Phase == RetainerRefreshPhase.Selecting
            && withdrawal != null)
        {
            var remaining = visitSources.Where(x => !visitedRetainers.Contains(x.Token) && ui.Targets.Contains(x.Token)).ToArray();
            var plan = WithdrawalVisitPlan.Estimate(withdrawal.Actionable, remaining);
            retainerRun.SelectRemaining(plan.Visits.Select(x => x.Token).ToArray(), now);
        }
        if (before != RetainerRefreshPhase.Saving && retainerRun.Phase == RetainerRefreshPhase.Saving)
            RetainerInventory.FlushFullRefresh();
        if (publishedRetainerPhase != retainerRun.Phase)
        {
            publishedRetainerPhase = retainerRun.Phase;
            Trace.Event("inventory.retainer.run.phase", $"phase={retainerRun.Phase};done={retainerRun.Completed};total={retainerRun.Total}");
        }
        if (!retainerRun.Active)
            FinishRetainerAutomation();
    }

    private void FinishRetainerAutomation()
    {
        var lastStep = withdrawalStep;
        withdrawalHints.Clear();
        RetainerInventory.CancelFullRefreshVisit();
        withdrawalStep = WithdrawalStep.None;
        if (withdrawal?.Pending is not null)
        {
            inventoryRefresh.Signal(DateTimeOffset.UtcNow);
            refreshRequested = true;
        }
        RetainerAutomationStatus = withdrawal?.Pending is not null ? "retainer.withdraw.unconfirmed"
            : retainerRun.FailureKey ?? (withdrawal is { Complete: false }
            && retainerRun.Phase == RetainerRefreshPhase.Completed ? withdrawal.LimitReached ? "visit.cap" : "retainer.withdraw.shortfall" : null);
        Trace.Info("inventory.retainer.run.ended", $"phase={retainerRun.Phase};step={lastStep};done={retainerRun.Completed};total={retainerRun.Total};reason={RetainerAutomationStatus ?? "none"}");
    }

    private void RejectRetainerAction(string action, string reason = "retainer.refresh.actionRejected")
    {
        Trace.Info("inventory.retainer.run.rejected", $"action={action};phase={retainerRun.Phase};step={withdrawalStep};reason={reason}");
        retainerRun.Fail(reason);
    }

    private void RejectRetainerStart(string reason)
    {
        // 新请求没有启动，不能用它的前置条件覆盖上一轮失败及已确认数量。
        if (retainerRun.Phase == RetainerRefreshPhase.Idle)
            RetainerAutomationStatus = reason;
        NoticeKey = reason;
        Trace.Event("inventory.retainer.run.startRejected", $"reason={reason}");
    }

    private bool UpdateRetainerWithdrawal(RetainerInteractionView ui, DateTimeOffset now)
    {
        if (!ui.InventoryOpen || ui.ActiveToken != retainerRun.Target)
            return false;
        var receipt = RetainerInventory.PositionReceipt;
        if (withdrawalStep == WithdrawalStep.None && (receipt is not { Mapped: true } || receipt.Token != retainerRun.Target))
            return false;
        if (now < nextWithdrawalStep)
            return false;
        if (withdrawalStep is not (WithdrawalStep.None or WithdrawalStep.Recapture) && now >= withdrawalDeadline)
        {
            retainerRun.Fail("retainer.withdraw.unconfirmed");
            return false;
        }
        var live = Game.ReadRetainerWithdrawal(retainerRun.Target, retainerRunOwner, now);
        if (live is null)
            return false;
        if (withdrawalStep == WithdrawalStep.Recapture)
            return receipt is { Mapped: true } && receipt.Token == retainerRun.Target;
        var transfer = withdrawal!.Pending;
        if (withdrawalStep == WithdrawalStep.Transfer)
        {
            if (withdrawal.Confirm(live.Counts.GetValueOrDefault(transfer!.Source.Item), live.RetainerCount(transfer.Source.Item)))
            {
                inventoryRefresh.Signal(now);
                refreshRequested = true;
                if (!RetainerInventory.RequestWithdrawalRecapture(live.Retainer))
                {
                    retainerRun.Fail("retainer.withdraw.recaptureFailed");
                    return false;
                }
                retainerRun.ReadingProgress(now);
                withdrawalStep = WithdrawalStep.None;
                nextWithdrawalStep = now + TimeSpan.FromMilliseconds(500);
            }
            return false;
        }
        if (RetainerSafetyBlock() is { } blocked)
        {
            retainerRun.Fail(blocked);
            return false;
        }
        if (withdrawalStep == WithdrawalStep.Context)
        {
            if (!Game.RetainerDialogOpen("ContextMenu"))
                return false;
            if (!Game.ChooseWithdrawal(retainerRun.Target, retainerRunOwner, transfer!, now))
                RejectRetainerAction("ChooseWithdrawal");
            else
                withdrawalStep = transfer!.RequiresQuantityInput ? WithdrawalStep.Numeric : WithdrawalStep.Transfer;
        }
        else if (withdrawalStep == WithdrawalStep.Numeric)
        {
            if (!Game.RetainerDialogOpen("InputNumeric"))
                return false;
            if (!Game.EnterWithdrawalQuantity(retainerRun.Target, retainerRunOwner, transfer!, now))
                RejectRetainerAction("EnterWithdrawalQuantity");
            else
                withdrawalStep = WithdrawalStep.Transfer;
        }
        else
        {
            if (Game.RetainerDialogOpen("ContextMenu") || Game.RetainerDialogOpen("InputNumeric"))
            {
                retainerRun.Fail("retainer.refresh.interrupted");
                return false;
            }
            // 实际物品栏快照已经重查所有容器；源槽位只有现场一致才会被提交。
            var hints = withdrawalHints.GetValueOrDefault(retainerRun.Target) ?? [];
            var ordered = live.Slots.OrderByDescending(s => hints.Any(h => h.Container == s.Container
                && h.Slot == s.Slot && h.Item == s.Item));
            transfer = withdrawal.Prepare(ordered, live.Counts, key => Game.WithdrawalCapacity(live, key));
            if (transfer is null)
            {
                withdrawalStep = WithdrawalStep.Recapture;
                return true;
            }
            if (!Game.OpenWithdrawalContext(retainerRun.Target, retainerRunOwner, transfer, now))
                RejectRetainerAction("OpenWithdrawalContext");
            else
            {
                withdrawalStep = WithdrawalStep.Context;
                withdrawalDeadline = now + TimeSpan.FromSeconds(10);
            }
        }
        nextWithdrawalStep = now + TimeSpan.FromMilliseconds(300);
        return false;
    }
}
