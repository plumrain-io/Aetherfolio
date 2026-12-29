using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private IReadOnlyList<CatalogItem>? quickCatalog;
    private ItemBrowser? quickIndex;
    private Task<(ItemBrowser Index, ItemBrowsePage Page)>? quickTask;
    private BackgroundOperationCancellation? quickTaskCancellation;
    private long quickRevision, runningQuickRevision;
    private bool quickRequested, quickActive;
    public string QuickQuery { get; set; } = "";
    public ItemQualityFilter QuickQuality { get; set; } = ItemQualityFilter.Nq;
    public int QuickPage
    {
        get; set;
    }
    public ItemBrowsePage QuickResults { get; private set; } = new([], 0, 0, 1);
    public string? QuickError
    {
        get; private set;
    }
    public bool QuickBusy => !updatesPaused && (quickRequested || quickTask is not null);
    public long QuickResultsRevision
    {
        get; private set;
    }

    public void SearchQuickItems(string? query = null, bool resetPage = true)
    {
        CancelQuickSearchTask("queryReplaced");
        if (query is not null)
        {
            QuickQuery = query.Trim();
            if (ItemSearchText.TryRemoveHqSuffix(QuickQuery, out var keywords))
            {
                QuickQuery = keywords;
                QuickQuality = ItemQualityFilter.Hq;
            }
        }
        if (resetPage)
            QuickPage = 0;
        quickActive = true;
        quickRequested = true;
        quickRevision++;
        QuickError = null;
        QuickResults = new([], 0, 0, 1);
        QuickResultsRevision++;
        if (updatesPaused)
        {
            quickRequested = false;
            QuickError = "quick.paused";
        }
    }
    private void ResetQuickSearch()
    {
        CancelQuickSearchTask("sessionReset");
        QuickQuery = "";
        QuickQuality = ItemQualityFilter.Nq;
        QuickPage = 0;
        quickActive = false;
        quickRequested = false;
        quickRevision++;
        QuickError = null;
        QuickResults = new([], 0, 0, 1);
        QuickResultsRevision++;
        quickCatalog = null;
        quickIndex = null;
    }
    public void CloseQuickSearch()
    {
        CancelQuickSearchTask("closed");
        quickActive = false;
        quickRequested = false;
        quickRevision++;
        quickCatalog = null;
        quickIndex = null;
        QuickResults = new([], 0, 0, 1);
        QuickResultsRevision++;
    }
    private void UpdateQuickSearch()
    {
        if (disposed)
            return;
        if (quickTask?.IsCompleted == true)
        {
            var task = quickTask;
            quickTask = null;
            try
            {
                var result = task.GetAwaiter().GetResult();
                if (quickActive && runningQuickRevision == quickRevision)
                {
                    quickIndex = result.Index;
                    QuickResults = result.Page;
                    QuickPage = result.Page.Page;
                    QuickResultsRevision++;
                    Trace.Event("items.quick.accept", $"rows={result.Page.Total} page={result.Page.Page}");
                }
                else
                    Trace.Event("items.quick.discard", "reason=inputsChanged");
            }
            catch (OperationCanceledException)
            {
                Trace.Event("items.quick.cancelled", "reason=operationStopped");
            }
            catch (Exception ex)
            {
                if (quickActive && runningQuickRevision == quickRevision)
                {
                    QuickError = ex is ItemQueryException error ? error.Code : "common.failed";
                    Trace.Fault("items.quick.accept", ex);
                }
                else
                    Trace.Fault("items.quick.discardedFailure", ex);
            }
            DisposeQuickSearchCancellation();
        }
        if (updatesPaused)
            return;
        if (quickActive && !ReferenceEquals(quickCatalog, itemCatalog))
        {
            quickCatalog = itemCatalog;
            quickIndex = null;
            SearchQuickItems(resetPage: false);
        }
        if (!quickRequested || quickTask is not null || itemCatalogTask is not null)
            return;
        quickRequested = false;
        if (ItemCatalogFailed)
        {
            QuickError = "browse.catalogFailed";
            return;
        }
        runningQuickRevision = quickRevision;
        var catalog = itemCatalog;
        var index = quickIndex;
        var query = new ItemBrowseQuery(QuickQuery, ItemBrowseScope.Catalog, Quality: QuickQuality, Page: QuickPage, PageSize: 20, UseRegex: true);
        try
        {
            quickTask = background.RunCancelable(out quickTaskCancellation, token =>
            {
                using var operation = Trace.Start("items.quick.query", $"queryLength={query.Text.Length} page={query.Page}");
                try
                {
                    // 只索引共享静态目录；独立查询/分页不碰主库存筛选、个人草稿或实时库存索引。
                    var cached = index ?? new ItemBrowser(catalog, new("catalog", "", DataQuality.Unknown), [], new(), cancellationToken: token);
                    var result = cached.Query(query, token);
                    operation.Success($"rows={result.Total}");
                    return (cached, result);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    operation.Fail(ex);
                    throw;
                }
            });
        }
        catch
        {
            quickTaskCancellation = null;
            throw;
        }
    }
    private void PauseQuickSearch()
    {
        CancelQuickSearchTask("paused");
        // 工作区暂停后不留永久加载态；只有用户明确恢复读取后才接收新结果。
        quickRevision++;
        quickRequested = false;
        QuickError = "quick.paused";
        quickIndex = null;
        QuickResults = new([], 0, 0, 1);
        QuickResultsRevision++;
    }

    private void CancelQuickSearchTask(string reason)
    {
        var cancellation = quickTaskCancellation;
        if (cancellation is null)
            return;
        if (cancellation.Cancel())
        {
            Trace.Event("items.quick.cancelRequested", $"reason={reason}");
        }
        if (quickTask is null || quickTask.IsCompleted)
        {
            DisposeQuickSearchCancellation();
        }
    }

    private void DisposeQuickSearchCancellation()
    {
        quickTaskCancellation = null;
    }

    private void DisposeQuickSearchState()
    {
        CloseQuickSearch();
        quickTask = null;
        DisposeQuickSearchCancellation();
    }
}
