using Aetherfolio.Core;
using Aetherfolio.Game;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private sealed record NotebookRequest(NotebookKind Kind, uint ItemId, uint RecipeId, long ScopeRevision);
    private NotebookRequest? requestedNotebook;
    private NotebookBlockReason craftingNotebookState = NotebookBlockReason.Unavailable;
    private NotebookBlockReason gatheringNotebookState = NotebookBlockReason.Unavailable;
    private bool notebooksFailed;
    private DateTimeOffset notebookLastUsed, notebookLastChecked;
    private GatheringNotebookIndex? gatheringNotebookIndex;
    private Task<GatheringNotebookIndex>? gatheringNotebookTask;
    private BackgroundOperationCancellation? gatheringNotebookCancellation;
    private bool gatheringNotebookIndexFailed;
    private bool gatheringNotebookSourcesLoaded;
    private bool gatheringNotebookProgressRequested;
    private DateTimeOffset gatheringNotebookProgressLastRead;
    public bool GatheringNotebookProgressInProgress
    {
        get; private set;
    }
    public bool GatheringNotebookProgressReady
    {
        get; private set;
    }
    public bool GatheringNotebookProgressFailed
    {
        get; private set;
    }
    public bool GatheringNotebookDataFailed => gatheringNotebookIndexFailed || ItemCatalogFailed;
    public bool GatheringNotebookDataLoading => !GatheringNotebookDataFailed
        && (gatheringNotebookTask is not null || itemCatalogTask is not null || ItemCatalog.Count == 0);
    public bool GatheringNotebookSourcesLoading => Knowledge is null && KnowledgeBusy && !KnowledgeFailed;
    public bool GatheringNotebookSourcesFailed => KnowledgeFailed && !gatheringNotebookSourcesLoaded;
    public bool GatheringNotebookNeedsRetry => GatheringNotebookDataFailed || GatheringNotebookSourcesFailed;
    public int GatheringNotebookProgressProcessed => Game.GatheringNotebookProgressReadCount;
    public IReadOnlyList<GatheringNotebookFact> GatheringNotebookFacts => Game.GatheringNotebookFacts;

    public void RefreshGatheringNotebookProgress()
    {
        if (GatheringNotebookProgressInProgress)
            return;
        gatheringNotebookProgressRequested = true;
        GatheringNotebookProgressFailed = false;
        notebookLastUsed = DateTimeOffset.UtcNow;
    }

    public void EnsureGatheringNotebook()
    {
        notebookLastUsed = DateTimeOffset.UtcNow;
        if (ItemCatalog.Count == 0 && !ItemCatalogFailed)
            LoadItemCatalog();
        if (Knowledge is null && !KnowledgeFailed)
            LoadKnowledge();
        if (Game.GatheringNotebookFacts.Count > 0 && !GatheringNotebookProgressReady
            && !GatheringNotebookProgressInProgress && !GatheringNotebookProgressFailed
            && !gatheringNotebookProgressRequested)
            gatheringNotebookProgressRequested = true;
    }

    public void RetryGatheringNotebookData()
    {
        notebookLastUsed = DateTimeOffset.UtcNow;
        if (ItemCatalogFailed)
        {
            ItemCatalogFailed = false;
            LoadItemCatalog();
        }
        if (KnowledgeFailed)
            RetryKnowledge();
        gatheringNotebookSourcesLoaded = Knowledge is not null;
        RetryNotebooks();
    }

    private void ResetGatheringNotebookProgressState()
    {
        Game.ResetGatheringNotebookProgress();
        gatheringNotebookProgressRequested = false;
        GatheringNotebookProgressInProgress = false;
        GatheringNotebookProgressReady = false;
        GatheringNotebookProgressFailed = false;
        gatheringNotebookProgressLastRead = default;
    }

    public NotebookBlockReason NotebookAvailability(NotebookKind kind, uint itemId, uint recipeId = 0)
    {
        notebookLastUsed = DateTimeOffset.UtcNow;
        if (kind is not (NotebookKind.Crafting or NotebookKind.Gathering) || itemId == 0
            || kind == NotebookKind.Crafting && recipeId == 0
            || kind == NotebookKind.Gathering && (itemId > ushort.MaxValue || recipeId != 0))
            return NotebookBlockReason.NotApplicable;
        if (disposed || updatesPaused || InventoryCacheResetBusy)
            return NotebookBlockReason.Paused;
        if (!Game.IsNativeNotebookCompatible(kind))
            return NotebookBlockReason.Incompatible;
        if (!session.CanRead)
            return NotebookBlockReason.LoggedOut;
        if (!Game.IsRuntimeReady)
            return NotebookBlockReason.Transition;
        if (notebooksFailed)
            return NotebookBlockReason.Failed;
        var state = kind == NotebookKind.Crafting ? craftingNotebookState : gatheringNotebookState;
        if (kind == NotebookKind.Gathering)
        {
            if (gatheringNotebookIndex is not null && !gatheringNotebookIndex.Contains(itemId))
                return NotebookBlockReason.NotApplicable;
            // 活动阻塞优先于尚未启动的静态索引，不能在制作中一直提示“加载中”。
            if (state is NotebookBlockReason.Crafting or NotebookBlockReason.Transition)
                return state;
            if (gatheringNotebookIndexFailed)
                return NotebookBlockReason.IndexFailed;
            if (gatheringNotebookIndex is null)
                return NotebookBlockReason.Loading;
        }
        return state;
    }

    public void RequestNotebook(NotebookKind kind, uint itemId, uint recipeId = 0)
    {
        var reason = NotebookAvailability(kind, itemId, recipeId);
        if (reason != NotebookBlockReason.None)
        {
            NoticeKey = NotebookNotice(reason);
            return;
        }
        Interlocked.Exchange(ref requestedNotebook, new(kind, itemId, recipeId, PersonalScopeRevision));
        Trace.Event("notebook.request", $"kind={kind};itemId={itemId};recipeId={recipeId}");
    }

    public static string NotebookNotice(NotebookBlockReason reason) => "notebook.block." + reason.ToString().ToLowerInvariant();

    // 仅Framework调用。UI只读取托管状态，原生资格最多每250ms按需检查，执行前仍完整重验。
    private void UpdateNotebooks(NotebookActivity activity, DateTimeOffset now)
    {
        if (disposed || updatesPaused || InventoryCacheResetBusy)
        {
            InvalidateNotebookActions();
            CancelNotebookIndexWork();
            return;
        }
        if (now - notebookLastUsed > TimeSpan.FromSeconds(30))
        {
            ReleaseNotebooks();
            return;
        }
        ExceptionBoundary.Run("notebook.catalog", UpdateGatheringNotebookCatalog, (name, error) =>
        {
            gatheringNotebookIndexFailed = true;
            Trace.Fault(name, error);
        });

        if (session.CanRead && Game.IsRuntimeReady)
            UpdateGatheringNotebookProgress(activity, now);
        if (!session.CanRead || !Game.IsCompatible || !Game.IsRuntimeReady)
        {
            InvalidateNotebookActions();
            return;
        }
        var craftingBlocked = NotebookNavigation.BlockedBy(NotebookKind.Crafting, activity);
        var gatheringBlocked = NotebookNavigation.BlockedBy(NotebookKind.Gathering, activity);
        if (craftingBlocked == NotebookBlockReason.Transition || gatheringBlocked == NotebookBlockReason.Transition)
        {
            craftingNotebookState = gatheringNotebookState = NotebookBlockReason.Transition;
            RejectNotebookRequest(NotebookBlockReason.Transition);
            return;
        }
        if (craftingBlocked != NotebookBlockReason.None)
        {
            craftingNotebookState = craftingBlocked;
            if (requestedNotebook is { Kind: NotebookKind.Crafting })
                RejectNotebookRequest(craftingBlocked);
        }
        if (gatheringBlocked != NotebookBlockReason.None)
        {
            gatheringNotebookState = gatheringBlocked;
            if (requestedNotebook is { Kind: NotebookKind.Gathering })
                RejectNotebookRequest(gatheringBlocked);
        }
        if (notebooksFailed)
        {
            RejectNotebookRequest(NotebookBlockReason.Failed);
            return;
        }
        ExceptionBoundary.Run("notebook.state", () =>
        {
            if (now - notebookLastChecked >= TimeSpan.FromMilliseconds(250))
            {
                notebookLastChecked = now;
                if (craftingBlocked == NotebookBlockReason.None)
                    craftingNotebookState = Game.IsNativeNotebookCompatible(NotebookKind.Crafting)
                        ? Game.ReadNotebookState(NotebookKind.Crafting) : NotebookBlockReason.Incompatible;
                if (gatheringBlocked == NotebookBlockReason.None)
                    gatheringNotebookState = Game.IsNativeNotebookCompatible(NotebookKind.Gathering)
                        ? Game.ReadNotebookState(NotebookKind.Gathering) : NotebookBlockReason.Incompatible;
            }
            if (Interlocked.Exchange(ref requestedNotebook, null) is not { } request)
                return;
            if (request.ScopeRevision != PersonalScopeRevision)
                return;
            var reason = NotebookAvailability(request.Kind, request.ItemId, request.RecipeId);
            if (reason != NotebookBlockReason.None)
            {
                NoticeKey = NotebookNotice(reason);
                return;
            }
            using var operation = Trace.Start("notebook.open", $"kind={request.Kind};itemId={request.ItemId};recipeId={request.RecipeId}");
            reason = Game.OpenNotebook(request.Kind, request.ItemId, request.RecipeId, gatheringNotebookIndex);
            NoticeKey = reason == NotebookBlockReason.None ? "notebook.opened" : NotebookNotice(reason);
            if (request.Kind == NotebookKind.Crafting)
                craftingNotebookState = reason;
            else
                gatheringNotebookState = reason;
            operation.Success($"result={reason}");
        }, (name, error) =>
        {
            notebooksFailed = true;
            craftingNotebookState = gatheringNotebookState = NotebookBlockReason.Failed;
            RejectNotebookRequest(NotebookBlockReason.Failed);
            NoticeKey = NotebookNotice(NotebookBlockReason.Failed);
            Trace.Fault(name, error);
        });
    }

    private void UpdateGatheringNotebookProgress(NotebookActivity activity, DateTimeOffset now)
    {
        ExceptionBoundary.Run("notebook.progress", () =>
        {
            if (gatheringNotebookProgressRequested && !GatheringNotebookProgressInProgress
                && Game.GatheringNotebookFacts.Count > 0)
            {
                gatheringNotebookProgressRequested = false;
                GatheringNotebookProgressInProgress = true;
                GatheringNotebookProgressReady = false;
                GatheringNotebookProgressFailed = false;
            }
            if (!GatheringNotebookProgressInProgress || (activity & NotebookActivity.Combat) != 0
                || now - gatheringNotebookProgressLastRead < TimeSpan.FromMilliseconds(50))
                return;

            gatheringNotebookProgressLastRead = now;
            var result = Game.RefreshGatheringNotebookProgress();
            if (result == LocalGameData.GatheringProgressChunkStatus.InProgress)
                return;

            GatheringNotebookProgressInProgress = false;
            GatheringNotebookProgressReady = result == LocalGameData.GatheringProgressChunkStatus.Complete;
            GatheringNotebookProgressFailed = result == LocalGameData.GatheringProgressChunkStatus.Unavailable;
        }, (name, error) =>
        {
            GatheringNotebookProgressInProgress = false;
            GatheringNotebookProgressFailed = true;
            Trace.Fault(name, error);
        });
    }

    private void UpdateGatheringNotebookCatalog()
    {
        UpdateGatheringNotebookIndex();
        if (gatheringNotebookIndex is null || ItemCatalog.Count == 0)
            return;

        if (Game.GatheringNotebookFacts.Count == 0)
        {
            var ids = gatheringNotebookIndex.ItemIds.ToHashSet();
            var names = new Dictionary<uint, string>();
            foreach (var item in ItemCatalog)
                if (ids.Contains(item.Id))
                    names[item.Id] = item.Name;
            Game.SetGatheringNotebookFacts(gatheringNotebookIndex,
                Knowledge?.AllGatheringSources ?? [],
                id => names.GetValueOrDefault(id));
            gatheringNotebookSourcesLoaded = Knowledge is not null;
            gatheringNotebookProgressRequested = true;
        }
        else if (Knowledge is not null && !gatheringNotebookSourcesLoaded)
        {
            Game.SetGatheringNotebookSources(Knowledge.AllGatheringSources);
            gatheringNotebookSourcesLoaded = true;
        }
    }

    public void RetryNotebooks()
    {
        // 只恢复此局部功能，失败请求不会因此重放；仍需用户再次点击目标。
        InvalidateNotebookActions();
        CancelNotebookIndexWork();
        notebooksFailed = gatheringNotebookIndexFailed = false;
        notebookLastUsed = DateTimeOffset.UtcNow;
        notebookLastChecked = default;
    }

    private void UpdateGatheringNotebookIndex()
    {
        if (gatheringNotebookTask?.IsCompleted == true)
        {
            var task = gatheringNotebookTask;
            gatheringNotebookTask = null;
            gatheringNotebookCancellation = null;
            try
            {
                gatheringNotebookIndex = task.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                gatheringNotebookIndexFailed = true;
                Trace.Fault("notebook.index", error);
            }
        }
        if (gatheringNotebookIndex is not null || gatheringNotebookTask is not null || gatheringNotebookIndexFailed)
            return;
        try
        {
            gatheringNotebookTask = background.RunCancelable(out gatheringNotebookCancellation, Game.ReadGatheringNotebookIndex);
        }
        catch
        {
            gatheringNotebookCancellation = null;
            throw;
        }
    }

    private void RejectNotebookRequest(NotebookBlockReason reason)
    {
        if (Interlocked.Exchange(ref requestedNotebook, null) is not null)
            NoticeKey = NotebookNotice(reason);
    }
    private void InvalidateNotebookActions()
    {
        RejectNotebookRequest(NotebookBlockReason.Unavailable);
        craftingNotebookState = gatheringNotebookState = NotebookBlockReason.Unavailable;
        notebookLastChecked = default;
    }
    private void CancelNotebookIndexWork()
    {
        gatheringNotebookCancellation?.Cancel();
        gatheringNotebookCancellation = null;
        gatheringNotebookTask = null; // BackgroundWorkScope观察取消/异常，晚结果不再接收。
    }
    private void ReleaseNotebooks()
    {
        InvalidateNotebookActions();
        CancelNotebookIndexWork();
        gatheringNotebookIndex = null;
        Game.ClearGatheringNotebookFacts();
        gatheringNotebookSourcesLoaded = false;
        ResetGatheringNotebookProgressState();
        notebookLastUsed = default;
    }
}
