using System.IO.Compression;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

static class InventoryExportBoundaryTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Windows Downloads resolver uses the current user's Known Folder location including redirection", () =>
        {
            if (!OperatingSystem.IsWindows())
                return;
            var path = WindowsKnownFolders.Downloads();
            Check(Path.IsPathFullyQualified(path) && Directory.Exists(path));
            using var folders = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            if (folders?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string expected)
                Check(string.Equals(Path.GetFullPath(Environment.ExpandEnvironmentVariables(expected)),
                    Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

            Check(Task.Run(WindowsKnownFolders.Downloads).GetAwaiter().GetResult() == path);
            Exception? failure = null;
            string? staPath = null;
            var sta = new Thread(() =>
            {
                try
                {
                    staPath = WindowsKnownFolders.Downloads();
                    Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            Check(sta.Join(TimeSpan.FromSeconds(5)) && failure is null && staPath == path);
        });
        test("Inventory export resolves Downloads and compresses off the caller thread without collecting or clearing data", () => WithWorkspace((state, root) =>
        {
            var caller = Environment.CurrentManagedThreadId;
            var worker = caller;
            state.SetInventoryExportDirectory(() =>
            {
                worker = Environment.CurrentManagedThreadId;
                return Path.Combine(root, "downloads");
            });
            state.RequestInventoryExport();
            Check(state.InventoryExportBusy && !state.CanResetInventoryCache && !state.CanExportInventory);
            state.RequestInventoryExport();
            Complete(state);
            var result = state.InventoryExportResult!;
            Check(worker != caller && result.FileCount == 1 && state.InventoryExportStatusKey == "inventoryExport.complete");
            Check(state.NoticeKey == "inventoryExport.saved");
            Check(state.CacheRefreshRequests == 0 && state.CanResetInventoryCache && state.CanExportInventory);
            using var zip = ZipFile.OpenRead(result.FilePath);
            Check(zip.Entries.Single().FullName == "inventory.json");
        }));
        test("Logout cancels queued exports and a late completion cannot publish into a new character scope", () => WithWorkspace((state, root) =>
        {
            var destination = Path.Combine(root, "downloads");
            state.SetInventoryExportDirectory(() => destination);
            state.RequestInventoryExport();
            state.SwitchCacheMaintenanceScope(0);
            state.TickInventoryExport();
            Check(!state.InventoryExportBusy && !Directory.Exists(destination) && !state.CanExportInventory);
            state.SwitchCacheMaintenanceScope(1);
            state.RequestInventoryExport();
            state.TickInventoryExport();
            // 无论后台已经成功还是仍在压缩，换角色都必须清掉旧结果并撤销接收代次。
            state.SwitchCacheMaintenanceScope(2);
            Complete(state);
            Check(state.InventoryExportResult is null && state.InventoryExportStatusKey == "inventoryExport.idle");
        }));
        test("In-flight export is cancelled on scope change and leaves no half-written ZIP", () => WithWorkspace((state, root) =>
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var destination = Path.Combine(root, "downloads");
            state.SetInventoryExportDirectory(() =>
            {
                entered.Set();
                Check(release.Wait(TimeSpan.FromSeconds(5)));
                return destination;
            });
            try
            {
                state.RequestInventoryExport();
                state.TickInventoryExport();
                Check(entered.Wait(TimeSpan.FromSeconds(5)));
                state.SwitchCacheMaintenanceScope(2);
                release.Set();
                Complete(state);
                Check(state.InventoryExportResult is null && state.InventoryExportStatusKey == "inventoryExport.idle");
                Check(!Directory.Exists(destination));
            }
            finally
            {
                release.Set();
            }
        }));
        test("Export failure is contained and retry succeeds; cache reset prevents starting an export", () => WithWorkspace((state, root) =>
        {
            state.SetInventoryExportDirectory(() => throw new IOException("private path must not be shown"));
            state.RequestInventoryExport();
            Complete(state);
            Check(state.InventoryExportResult is null && state.InventoryExportStatusKey == "inventoryExport.failed"
                && state.CanExportInventory);
            state.SetInventoryExportDirectory(() => Path.Combine(root, "downloads"));
            state.RequestInventoryExport();
            Complete(state);
            Check(state.InventoryExportResult is not null);
            state.RequestInventoryCacheReset();
            state.ConfirmInventoryCacheReset();
            Check(state.InventoryCacheResetBusy && !state.CanExportInventory);
            state.RequestInventoryExport();
            Check(!state.InventoryExportBusy);
        }));
        test("User cancellation of a queued export does not write a ZIP", () => WithWorkspace((state, root) =>
        {
            var destination = Path.Combine(root, "downloads");
            state.SetInventoryExportDirectory(() => destination);
            state.RequestInventoryExport();
            state.CancelInventoryExport();
            Complete(state);
            Check(state.InventoryExportStatusKey == "inventoryExport.cancelled" && !Directory.Exists(destination));
        }));
    }

    private static void Complete(Workspace state)
    {
        Check(SpinWait.SpinUntil(() =>
        {
            state.TickInventoryExport();
            return !state.InventoryExportBusy;
        }, TimeSpan.FromSeconds(5)));
    }

    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Inventory export boundary assertion failed.");
    }

    private static void WithWorkspace(Action<Workspace, string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-inventory-export-boundary-" + Guid.NewGuid().ToString("N"));
        var state = new Workspace();
        try
        {
            state.ConfigureCacheMaintenance(root);
            var path = new CharacterDataPartition(root).OpenInventory(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "original inventory data");
            run(state, root);
        }
        finally
        {
            state.DisposeCacheMaintenance();
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
