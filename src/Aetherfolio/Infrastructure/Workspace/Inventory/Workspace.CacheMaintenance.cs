using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private ulong? cacheResetConfirmationOwner, cacheResetRequestedOwner, cacheResetRunningOwner, cacheResetStatusOwner;
    private Task<bool>? cacheResetTask;
    public bool InventoryCacheResetBusy => cacheResetRequestedOwner.HasValue || cacheResetTask is not null;
    public bool CanResetInventoryCache => !disposed && session.CanRead && session.ConfirmedOwner is > 0
        && !InventoryCacheResetBusy && !InventoryExportBusy;
    public bool InventoryCacheResetConfirmation => cacheResetConfirmationOwner.HasValue;
    public string? InventoryCacheResetStatusKey
    {
        get; private set;
    }

    /// <summary>命令和按钮只打开确认，不在UI/命令回调删除文件或读取原生库存。</summary>
    public void RequestInventoryCacheReset()
    {
        Navigate(WorkspacePage.Settings);
        if (!CanResetInventoryCache)
            return;
        cacheResetConfirmationOwner = session.ConfirmedOwner;
        InventoryCacheResetStatusKey = null;
    }
    public void CancelInventoryCacheReset() => cacheResetConfirmationOwner = null;
    public void ConfirmInventoryCacheReset()
    {
        if (!CanResetInventoryCache || cacheResetConfirmationOwner != session.ConfirmedOwner)
            return;
        cacheResetRequestedOwner = cacheResetConfirmationOwner;
        cacheResetConfirmationOwner = null;
    }

    /// <returns>正在清理当前角色时暂停采集，其他角色仍按各自会话门禁运行。</returns>
    private bool UpdateInventoryCacheReset(ulong currentOwner)
    {
        if (cacheResetConfirmationOwner.HasValue && cacheResetConfirmationOwner != currentOwner)
            CancelInventoryCacheReset();
        if (cacheResetStatusOwner.HasValue && cacheResetStatusOwner != currentOwner && cacheResetTask is null)
        {
            cacheResetStatusOwner = null;
            InventoryCacheResetStatusKey = null;
        }
        if (cacheResetRequestedOwner is { } requested)
        {
            cacheResetRequestedOwner = null;
            if (requested != currentOwner || session.ConfirmedOwner != requested || !session.CanRead)
                return false;
            // 先撤销待写值/内存候选/后台检索版本，再在后台清理当前分区的固定文件白名单。
            CharacterInventory.ForgetCurrentCache();
            RetainerInventory.ForgetCurrentCache();
            SaddlebagInventory.ForgetCurrentCache();
            Game.Clear("inventory.cacheReset");
            Storage = [];
            Plan = null;
            rebuildPlanAfterRefresh = false;
            observedCurrentStorage = observedRetainerStorage = observedSaddlebagStorage = null;
            itemIndex = null;
            BrowseOwner = 0;
            BrowseContainer = null;
            BrowseItems(false);
            ownedIndex = null;
            SearchOwnedAfterCacheReset();
            ResetInventoryOptimization(resetQuery: false);
            ResetRecipeProgressState(requestAgain: false);
            cacheResetRunningOwner = cacheResetStatusOwner = requested;
            InventoryCacheResetStatusKey = "maintenance.running";
            cacheResetTask = background.Run(_ =>
            {
                using var operation = Trace.Start("inventory.cache.reset");
                try
                {
                    var files = partitions.ClearInventoryCaches(requested);
                    operation.Success($"files={files}");
                    return true;
                }
                catch (Exception ex)
                {
                    var result = ex is InventoryCacheResetException reset
                        ? $"reset={reset.ResetFiles};failed={reset.FailedFiles}"
                        : "";
                    operation.Fail(ex, result);
                    return false;
                }
            });
        }
        if (cacheResetTask is not { } task)
            return false;
        if (!task.IsCompleted)
            return cacheResetRunningOwner == currentOwner;
        var owner = cacheResetRunningOwner;
        cacheResetTask = null;
        cacheResetRunningOwner = null;
        bool success;
        try
        {
            success = task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Trace.Fault("inventory.cache.reset.accept", ex);
            success = false;
        }
        if (owner != currentOwner || session.ConfirmedOwner != currentOwner)
        {
            cacheResetStatusOwner = null;
            InventoryCacheResetStatusKey = null;
            return false;
        }
        CharacterInventory.SwitchScope(currentOwner);
        RetainerInventory.SwitchScope(currentOwner);
        SaddlebagInventory.SwitchScope(currentOwner);
        if (CharacterInventory.Sample is { } remaining)
            Game.RestoreInventory(remaining);
        InventoryCacheResetStatusKey = success ? "maintenance.complete" : "maintenance.failed";
        // 清理本身不跳过切区/会话门禁。初始化只放行一次，然后恢复制作/采集抑制。
        inventoryRefresh.Reset(initialize: true);
        ResetRecipeProgressState(requestAgain: true);
        RequestRefresh();
        return false;
    }
    private void SearchOwnedAfterCacheReset()
    {
        // 保留用户查询、来源与品质；增加版本使清理前晚到的成功/失败均不能恢复旧数量。
        ownedRevision++;
        ownedRequested = ownedActive;
        OwnedError = null;
        ClearOwnedResults();
    }
}
