using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private Func<string> inventoryExportDirectory = WindowsKnownFolders.Downloads;
    private ulong? inventoryExportRequestedOwner;
    private Task<InventoryCacheExportResult?>? inventoryExportTask;
    private BackgroundOperationCancellation? inventoryExportCancellation;
    private long inventoryExportRevision, inventoryExportRunningRevision;

    public bool InventoryExportBusy => inventoryExportRequestedOwner.HasValue || inventoryExportTask is not null;
    public bool CanExportInventory => !disposed && session.CanRead && session.ConfirmedOwner is > 0
        && !InventoryExportBusy && !InventoryCacheResetBusy;
    public InventoryCacheExportResult? InventoryExportResult
    {
        get; private set;
    }
    public string InventoryExportStatusKey { get; private set; } = "inventoryExport.idle";

    /// <summary>按钮只排队，系统目录解析、文件读取和压缩均在受管理的后台任务内完成。</summary>
    public void RequestInventoryExport()
    {
        if (!CanExportInventory)
            return;
        inventoryExportRequestedOwner = session.ConfirmedOwner;
        InventoryExportResult = null;
        InventoryExportStatusKey = "inventoryExport.running";
    }

    public void CancelInventoryExport()
    {
        inventoryExportRequestedOwner = null;
        inventoryExportCancellation?.Cancel();
        InventoryExportStatusKey = "inventoryExport.cancelled";
    }

    private void ResetInventoryExport()
    {
        inventoryExportRevision++;
        CancelInventoryExport();
        InventoryExportResult = null;
        InventoryExportStatusKey = "inventoryExport.idle";
    }

    private void UpdateInventoryExport()
    {
        if (inventoryExportRequestedOwner is { } owner)
        {
            inventoryExportRequestedOwner = null;
            if (!session.CanRead || session.ConfirmedOwner != owner || InventoryCacheResetBusy)
            {
                InventoryExportStatusKey = "inventoryExport.cancelled";
                return;
            }
            var cancellation = new BackgroundOperationCancellation();
            inventoryExportCancellation = cancellation;
            inventoryExportRunningRevision = inventoryExportRevision;
            var partition = partitions;
            var downloads = inventoryExportDirectory;
            var trace = Trace;
            var exportedAt = DateTimeOffset.Now;
            try
            {
                inventoryExportTask = background.Run(token =>
                {
                    using var operation = trace.Start("inventory.export");
                    try
                    {
                        var result = partition.ExportInventoryCaches(owner, downloads(), exportedAt, token);
                        operation.Success($"files={result.FileCount};missing={result.MissingFiles.Count}");
                        return (InventoryCacheExportResult?)result;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        operation.Success("cancelled=true");
                        return null;
                    }
                    catch (InventoryCacheExportEmptyException)
                    {
                        operation.Success("files=0;empty=true");
                        throw;
                    }
                    catch (Exception ex)
                    {
                        operation.Fail(ex);
                        throw;
                    }
                }, cancellation.Token);
            }
            catch
            {
                cancellation.Dispose();
                inventoryExportCancellation = null;
                InventoryExportStatusKey = "inventoryExport.failed";
                throw;
            }
        }
        if (inventoryExportTask is not { IsCompleted: true } task)
            return;

        inventoryExportTask = null;
        var cancelled = inventoryExportCancellation?.IsCancellationRequested == true;
        inventoryExportCancellation?.Dispose();
        inventoryExportCancellation = null;
        var current = inventoryExportRunningRevision == inventoryExportRevision;
        try
        {
            var result = task.GetAwaiter().GetResult();
            if (!current)
                return;
            InventoryExportResult = result;
            InventoryExportStatusKey = result is not null ? "inventoryExport.complete" : "inventoryExport.cancelled";
            if (result is not null)
                NoticeKey = "inventoryExport.saved";
        }
        catch (OperationCanceledException) when (cancelled)
        {
            if (current)
                InventoryExportStatusKey = "inventoryExport.cancelled";
        }
        catch (Exception ex)
        {
            if (current)
                InventoryExportStatusKey = ex is InventoryCacheExportEmptyException ? "inventoryExport.empty" : "inventoryExport.failed";
        }
    }

    private void DisposeInventoryExport()
    {
        ResetInventoryExport();
        inventoryExportCancellation?.Dispose();
        inventoryExportCancellation = null;
        inventoryExportTask = null;
    }
}
