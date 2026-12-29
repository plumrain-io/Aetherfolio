namespace Aetherfolio.Core;

public enum RetainerRefreshPhase
{
    Idle, Selecting, WaitingForMenu, WaitingForInventory, Reading, Closing,
    Leaving, ReturningToList, Saving, Completed, Cancelled, Failed
}

public enum RetainerRefreshAction
{
    Select, OpenInventory, CloseInventory, Leave, AdvanceTalk
}

/// <summary>一次用户发起的雇员访问；只持有至多10个稳定身份，不保存UI指针或姓名。</summary>
public sealed class RetainerRefreshRun
{
    private ulong[] targets = [];
    private ulong owner;
    private int cursor;
    private DateTimeOffset phaseStarted, inventoryOpened, nextAction;
    private long receiptBaseline;
    public RetainerRefreshPhase Phase
    {
        get; private set;
    }
    public string? FailureKey
    {
        get; private set;
    }
    public RetainerRefreshPhase? FailurePhase
    {
        get; private set;
    }
    public int Total => targets.Length;

    // 仅在已安全返回名单后重排尚未访问且用户已授权的后缀；全量刷新不调用。
    public void SelectRemaining(IReadOnlyList<ulong> next, DateTimeOffset now)
    {
        if (Phase != RetainerRefreshPhase.Selecting || cursor == 0 || next.Distinct().Count() != next.Count
            || next.Any(x => !targets.AsSpan(cursor).Contains(x)))
            throw new InvalidOperationException("Invalid visit transition.");
        if (next.Count == 0)
        {
            Move(RetainerRefreshPhase.Saving, now);
            return;
        }
        var index = Array.IndexOf(targets, next[0], cursor);
        (targets[index], targets[cursor]) = (targets[cursor], targets[index]);
    }
    public int Completed
    {
        get; private set;
    }
    public ulong Target => cursor < targets.Length ? targets[cursor] : 0;
    public bool Active => Phase is >= RetainerRefreshPhase.Selecting and <= RetainerRefreshPhase.Saving;

    public bool Start(ulong currentOwner, IReadOnlyList<ulong> orderedTargets, DateTimeOffset now)
    {
        if (Active || currentOwner == 0 || orderedTargets.Count is < 1 or > 10
            || orderedTargets.Any(x => x == 0) || orderedTargets.Distinct().Count() != orderedTargets.Count)
            return false;
        targets = orderedTargets.ToArray();
        owner = currentOwner;
        cursor = Completed = 0;
        FailureKey = null;
        FailurePhase = null;
        Move(RetainerRefreshPhase.Selecting, now);
        return true;
    }

    public RetainerRefreshAction? Next(RetainerRefreshObservation view, DateTimeOffset now, bool readingComplete = true)
    {
        if (!Active)
            return null;
        if (view.Owner != owner || !view.Safe)
        {
            Fail("retainer.refresh.interrupted");
            return null;
        }
        if (now - phaseStarted >= TimeSpan.FromSeconds(30))
        {
            Fail(Phase == RetainerRefreshPhase.Saving ? "retainer.refresh.saveFailed" : "retainer.refresh.timeout");
            return null;
        }
        if (view.ActiveToken != 0 && view.ActiveToken != Target && Phase != RetainerRefreshPhase.Saving)
        {
            Fail("retainer.refresh.selectionChanged");
            return null;
        }
        if (Phase == RetainerRefreshPhase.Saving)
        {
            if (view.SaveFailed)
                Fail("retainer.refresh.saveFailed");
            else if (!view.SavePending)
                Move(RetainerRefreshPhase.Completed, now);
            return null;
        }
        if (now < nextAction)
            return null;
        if (view.TalkOpen && Phase is RetainerRefreshPhase.WaitingForMenu or RetainerRefreshPhase.ReturningToList)
            return RetainerRefreshAction.AdvanceTalk;
        switch (Phase)
        {
            case RetainerRefreshPhase.Selecting:
                return view.ListOpen ? RetainerRefreshAction.Select : null;
            case RetainerRefreshPhase.WaitingForMenu:
                return !view.ListOpen && view.MenuReady && view.ActiveToken == Target
                    ? RetainerRefreshAction.OpenInventory : null;
            case RetainerRefreshPhase.WaitingForInventory:
                if (view.InventoryOpen && view.ActiveToken == Target)
                    Move(RetainerRefreshPhase.Reading, now);
                return null;
            case RetainerRefreshPhase.Reading:
                if (!view.InventoryOpen)
                {
                    Fail("retainer.refresh.interrupted");
                    return null;
                }
                if (view.ActiveToken != Target)
                    return null;
                // 缓存或上一轮接受凭据不能使本次遍历提前离开；需本次打开后的映射格位。
                if (readingComplete && view.Receipt is { Mapped: true } receipt && receipt.Token == Target
                    && receipt.Revision > receiptBaseline && receipt.At >= inventoryOpened)
                {
                    Completed++;
                    Move(RetainerRefreshPhase.Closing, now);
                }
                return null;
            case RetainerRefreshPhase.Closing:
                if (!view.InventoryOpen)
                {
                    Fail("retainer.refresh.interrupted");
                    return null;
                }
                return view.InventoryOpen ? RetainerRefreshAction.CloseInventory : null;
            case RetainerRefreshPhase.Leaving:
                return !view.InventoryOpen && view.MenuReady && view.ActiveToken == Target
                    ? RetainerRefreshAction.Leave : null;
            case RetainerRefreshPhase.ReturningToList:
                if (view.ListOpen)
                {
                    cursor++;
                    Move(cursor == targets.Length ? RetainerRefreshPhase.Saving : RetainerRefreshPhase.Selecting, now);
                }
                return null;
            default:
                return null;
        }
    }

    public void Sent(RetainerRefreshAction action, DateTimeOffset now, long currentReceipt)
    {
        if (!Active)
            return;
        switch (Phase, action)
        {
            case (RetainerRefreshPhase.WaitingForMenu or RetainerRefreshPhase.ReturningToList, RetainerRefreshAction.AdvanceTalk):
                nextAction = now + TimeSpan.FromMilliseconds(500);
                break;
            case (RetainerRefreshPhase.Selecting, RetainerRefreshAction.Select):
                Move(RetainerRefreshPhase.WaitingForMenu, now);
                break;
            case (RetainerRefreshPhase.WaitingForMenu, RetainerRefreshAction.OpenInventory):
                inventoryOpened = now;
                receiptBaseline = currentReceipt;
                Move(RetainerRefreshPhase.WaitingForInventory, now);
                break;
            case (RetainerRefreshPhase.Closing, RetainerRefreshAction.CloseInventory):
                Move(RetainerRefreshPhase.Leaving, now);
                break;
            case (RetainerRefreshPhase.Leaving, RetainerRefreshAction.Leave):
                Move(RetainerRefreshPhase.ReturningToList, now);
                break;
            default:
                Fail("retainer.refresh.interrupted");
                break;
        }
    }

    public void Cancel()
    {
        if (Active)
            Phase = RetainerRefreshPhase.Cancelled;
    }

    public void ReadingProgress(DateTimeOffset now)
    {
        if (Phase == RetainerRefreshPhase.Reading)
            phaseStarted = now;
    }

    public void Fail(string key)
    {
        if (Phase != RetainerRefreshPhase.Failed)
            FailurePhase = Phase;
        FailureKey = key;
        Phase = RetainerRefreshPhase.Failed;
    }

    public void Reset()
    {
        targets = [];
        owner = 0;
        cursor = Completed = 0;
        FailureKey = null;
        FailurePhase = null;
        Phase = RetainerRefreshPhase.Idle;
    }

    private void Move(RetainerRefreshPhase phase, DateTimeOffset now)
    {
        Phase = phase;
        phaseStarted = now;
        nextAction = now + TimeSpan.FromMilliseconds(300);
    }
}

public sealed record RetainerPositionReceipt(ulong Token, long Revision, DateTimeOffset At, bool Mapped);
public sealed record RetainerRefreshObservation(ulong Owner, bool Safe, bool ListOpen, bool MenuReady,
    bool InventoryOpen, ulong ActiveToken, RetainerPositionReceipt? Receipt, bool SavePending, bool SaveFailed)
{
    public bool TalkOpen
    {
        get; init;
    }
}
