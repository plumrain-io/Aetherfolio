using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private IReadOnlyList<CatalogItem>? ownedCatalog;
    private InventorySnapshot? ownedInventory;
    private IReadOnlyList<StorageContainer>? ownedStorage;
    private ItemBrowser? ownedIndex;
    private Task<(ItemBrowser Index, ItemBrowsePage Page)>? ownedTask;
    private BackgroundOperationCancellation? ownedTaskCancellation;
    private long ownedRevision, runningOwnedRevision;
    private bool ownedRequested, ownedActive;
    public string OwnedQuery { get; set; } = "";
    public InventorySourceFilter OwnedSource { get; set; } = InventorySourceFilter.All;
    public ItemQualityFilter OwnedQuality
    {
        get; set;
    }
    public int OwnedPage
    {
        get; set;
    }
    public ItemBrowsePage OwnedResults { get; private set; } = new([], 0, 0, 1);
    public string? OwnedError
    {
        get; private set;
    }
    public bool OwnedBusy => ownedActive && !updatesPaused && (ownedRequested || ownedTask is not null);
    public long OwnedResultsRevision
    {
        get; private set;
    }

    public void SearchOwnedItems(string? query = null, bool resetPage = true)
    {
        if (disposed)
            return;
        CancelOwnedSearchTask("queryReplaced");
        if (query is not null)
        {
            OwnedQuery = query.Trim();
            if (ItemSearchText.TryRemoveHqSuffix(OwnedQuery, out var keywords))
            {
                OwnedQuery = keywords;
                OwnedQuality = ItemQualityFilter.Hq;
            }
            else
                OwnedQuality = ItemQualityFilter.Any;
        }
        if (resetPage)
            OwnedPage = 0;
        ownedActive = true;
        ownedRequested = true;
        ownedRevision++;
        OwnedError = null;
        ClearOwnedResults();
        if (updatesPaused)
        {
            ownedRequested = false;
            OwnedError = "quick.paused";
        }
    }
    public void CloseOwnedSearch()
    {
        CancelOwnedSearchTask("closed");
        ownedActive = false;
        ownedRequested = false;
        ownedRevision++;
        ownedIndex = null;
        ClearOwnedResults();
        ownedCatalog = null;
        ownedInventory = null;
        ownedStorage = null;
    }
    private void ClearOwnedResults()
    {
        OwnedResults = new([], 0, 0, 1);
        OwnedResultsRevision++;
    }
    private void ResetOwnedSearch()
    {
        CancelOwnedSearchTask("sessionReset");
        OwnedQuery = "";
        OwnedPage = 0;
        OwnedSource = InventorySourceFilter.All;
        OwnedQuality = ItemQualityFilter.Any;
        ownedRevision++;
        ownedIndex = null;
        ownedCatalog = null;
        ownedInventory = null;
        ownedStorage = null;
        OwnedError = null;
        ClearOwnedResults();
        ownedRequested = ownedActive;
    }
    private void UpdateOwnedSearch()
    {
        if (disposed)
            return;
        if (ownedTask?.IsCompleted == true)
        {
            var task = ownedTask;
            ownedTask = null;
            try
            {
                var result = task.GetAwaiter().GetResult();
                if (ownedActive && runningOwnedRevision == ownedRevision)
                {
                    ownedIndex = result.Index;
                    OwnedResults = result.Page;
                    OwnedPage = result.Page.Page;
                    OwnedResultsRevision++;
                    Trace.Event("items.owned.accept", $"rows={result.Page.Total};page={result.Page.Page}");
                }
                else
                    Trace.Event("items.owned.discard", "reason=inputsChanged");
            }
            catch (OperationCanceledException)
            {
                Trace.Event("items.owned.cancelled", "reason=operationStopped");
            }
            catch (Exception ex)
            {
                if (ownedActive && runningOwnedRevision == ownedRevision)
                {
                    OwnedError = ex is ItemQueryException error ? error.Code : "common.failed";
                    if (ex is ItemQueryException)
                        Trace.Event("items.owned.rejected", $"code={OwnedError}");
                    else
                        Trace.Fault("items.owned.accept", ex);
                }
                else
                    Trace.Fault("items.owned.discardedFailure", ex);
            }
            DisposeOwnedSearchCancellation();
        }
        if (updatesPaused)
            return;
        // 自有缓存及原位排序变动也更新；只观察不可变托管快照，不增加游戏扫描。
        if (ownedActive && (!ReferenceEquals(ownedCatalog, itemCatalog) || !ReferenceEquals(ownedInventory, Game.Snapshot)
            || !ReferenceEquals(ownedStorage, Storage)))
        {
            ownedCatalog = itemCatalog;
            ownedInventory = Game.Snapshot;
            ownedStorage = Storage;
            ownedIndex = null;
            SearchOwnedItems(resetPage: false);
        }
        if (!ownedActive || !ownedRequested || ownedTask is not null || itemCatalogTask is not null)
            return;
        ownedRequested = false;
        runningOwnedRevision = ownedRevision;
        var catalog = itemCatalog;
        var snapshot = Game.Snapshot;
        var storage = Storage;
        var index = ownedIndex;
        var query = new ItemBrowseQuery(OwnedQuery, ItemBrowseScope.Inventory, Quality: OwnedQuality, Sort: ItemBrowseSort.Name,
            Page: OwnedPage, PageSize: 20, Source: OwnedSource, UseRegex: true);
        try
        {
            ownedTask = background.RunCancelable(out ownedTaskCancellation, token =>
        {
            using var operation = Trace.Start("items.owned.query", $"queryLength={query.Text.Length};source={query.Source};page={query.Page}");
            try
            {
                // 只为实际持有身份建索引，避免为库存查找建立全部物品目录的NQ/HQ行。
                var cached = index;
                if (cached is null)
                {
                    var held = new HashSet<uint>();
                    foreach (var container in storage)
                    {
                        token.ThrowIfCancellationRequested();
                        foreach (var location in container.Locations)
                            held.Add(location.Item.ItemId);
                    }
                    var selectedFacts = new List<CatalogItem>();
                    foreach (var fact in catalog)
                    {
                        token.ThrowIfCancellationRequested();
                        if (held.Contains(fact.Id))
                            selectedFacts.Add(fact);
                    }
                    var facts = selectedFacts.ToArray();
                    var presence = storage.Where(x => x.Source == "current").SelectMany(x => x.Locations)
                        .GroupBy(x => x.Item).Select(x => new InventoryPresence(x.Key, x.Count())).ToArray();
                    cached = new(facts, snapshot, presence, new(), storage, token);
                }
                var result = cached.Query(query, token);
                operation.Success($"rows={result.Total};pageRows={result.Rows.Count}");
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
            ownedTaskCancellation = null;
            throw;
        }

    }
    private void PauseOwnedSearch()
    {
        CancelOwnedSearchTask("paused");
        ownedRevision++;
        ownedRequested = false;
        ownedIndex = null;
        // 只保留当前Workspace已经持有的观察对象，不让搜索缓存再挂住已替换的旧快照。
        ownedCatalog = itemCatalog;
        ownedInventory = Game.Snapshot;
        ownedStorage = Storage;
        OwnedError = "quick.paused";
        ClearOwnedResults();
    }

    private void CancelOwnedSearchTask(string reason)
    {
        var cancellation = ownedTaskCancellation;
        if (cancellation is null)
            return;
        if (cancellation.Cancel())
        {
            Trace.Event("items.owned.cancelRequested", $"reason={reason}");
        }
        if (ownedTask is null || ownedTask.IsCompleted)
            DisposeOwnedSearchCancellation();
    }

    private void DisposeOwnedSearchCancellation()
    {
        ownedTaskCancellation = null;
    }

    private void DisposeOwnedSearchState()
    {
        CloseOwnedSearch();
        ownedTask = null;
        DisposeOwnedSearchCancellation();
    }
}
