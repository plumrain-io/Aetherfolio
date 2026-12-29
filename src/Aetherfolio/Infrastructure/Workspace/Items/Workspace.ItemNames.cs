using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private Task<IReadOnlyList<CatalogItem>>? itemNamesTask;
    private CancellationTokenSource? itemNamesCancellation;
    private IReadOnlyList<CatalogItem>? itemNamesInput, itemNamesAttempted;
    private bool itemNamesCanBuild;
    public int ItemNamesRevision
    {
        get; private set;
    }
    public bool ItemNamesReady
    {
        get; private set;
    }
    public bool ItemNamesFailed
    {
        get; private set;
    }

    private void SetItemNamesActivity(bool canBuild)
    {
        itemNamesCanBuild = canBuild;
        if (!canBuild)
            itemNamesCancellation?.Cancel();
    }
    private void StopItemNames()
    {
        SetItemNamesActivity(false);
        var cancellation = itemNamesCancellation;
        itemNamesCancellation = null;
        // 工作仍可能使用关联token，卸载后由任务完成回调释放，不等待游戏线程。
        if (itemNamesTask is { } task)
            _ = task.ContinueWith(_ => cancellation?.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        else
            cancellation?.Dispose();
    }
    private void UpdateItemNames()
    {
        if (disposed || updatesPaused)
        {
            SetItemNamesActivity(false);
            return;
        }
        if (itemNamesTask?.IsCompleted == true)
        {
            var task = itemNamesTask;
            itemNamesTask = null;
            var cancelled = itemNamesCancellation!.IsCancellationRequested;
            itemNamesCancellation.Dispose();
            itemNamesCancellation = null;
            try
            {
                var result = task.GetAwaiter().GetResult();
                if (!cancelled && itemNamesCanBuild && ReferenceEquals(itemNamesInput, itemCatalog))
                {
                    // 原子替换共享目录；三种检索通过目录revision重查，不改变名称/ID/品质/游戏事实。
                    itemCatalog = result;
                    itemNamesAttempted = result;
                    ItemNamesReady = true;
                    ItemNamesFailed = false;
                    ItemNamesRevision++;
                    itemIndex = null;
                    BrowseItems(false, true);
                    Trace.Event("items.names.accept", $"rows={result.Count}");
                }
                else
                    Trace.Event("items.names.discard", "reason=activityOrCatalogChanged");
            }
            catch (OperationCanceledException)
            {
                Trace.Event("items.names.cancelled", "reason=activityOrUnload");
            }
            catch (Exception ex)
            {
                // 拼音索引失败只影响拼音查询，原名/正则/ID保持可用；不每帧自动重试。
                if (ReferenceEquals(itemNamesInput, itemCatalog))
                {
                    itemNamesAttempted = itemCatalog;
                    ItemNamesFailed = true;
                    ItemNamesRevision++;
                }
                Trace.Fault("items.names.build", ex);
            }
            // 完成后不能继续通过input字段持有索引构建前的整份旧目录。
            itemNamesInput = null;
        }
        if (!itemNamesCanBuild || itemNamesTask is not null || itemCatalogTask is not null || itemCatalog.Count == 0
            || ReferenceEquals(itemNamesAttempted, itemCatalog) || ItemNamesReady)
            return;
        itemNamesInput = itemCatalog;
        var catalog = itemCatalog;
        var cancellation = itemNamesCancellation = new();
        itemNamesTask = background.Run(token =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellation.Token);
            using var operation = Trace.Start("items.names.build", $"rows={catalog.Count}");
            var result = ItemNameSearchIndex.Build(catalog, linked.Token);
            operation.Success($"rows={result.Count}");
            return result;
        });
    }
}
