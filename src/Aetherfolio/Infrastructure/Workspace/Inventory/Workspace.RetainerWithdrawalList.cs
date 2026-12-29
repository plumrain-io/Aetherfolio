using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private RetainerWithdrawalListStore? withdrawalListStore;
    private ulong withdrawalListOwner;
    public IReadOnlyList<RetainerWithdrawalItem> RetainerWithdrawalItems { get; private set; } = [];
    public long RetainerWithdrawalOpenRevision
    {
        get; private set;
    }
    public string? RetainerWithdrawalListError
    {
        get; private set;
    }
    public bool CanEditRetainerWithdrawalList => !disposed && !updatesPaused && !InventoryCacheResetBusy
        && !RetainerAutomationBusy && CanSave && !PolicyDirty && withdrawalListStore is not null
        && session.CanRead && session.ConfirmedOwner == withdrawalListOwner;

    private void ReleaseRetainerWithdrawalList()
    {
        withdrawalListStore = null;
        withdrawalListOwner = 0;
        RetainerWithdrawalItems = [];
        RetainerWithdrawalOpenRevision = 0;
        RetainerWithdrawalListError = null;
    }

    private void LoadRetainerWithdrawalList(ulong owner)
    {
        if (owner == 0 || !CanSave || !session.CanRead || session.ConfirmedOwner != owner)
            return;
        try
        {
            var candidate = partitions.OpenRetainerWithdrawalList(owner);
            var loaded = candidate.Load();
            withdrawalListStore = candidate;
            withdrawalListOwner = owner;
            RetainerWithdrawalItems = loaded.Items;
            RetainerWithdrawalListError = null;
            Trace.Event("inventory.withdrawalList.loaded", $"items={loaded.Items.Count};recovered={loaded.RecoveredFromBackup}");
        }
        catch (Exception ex)
        {
            ReleaseRetainerWithdrawalList();
            RetainerWithdrawalListError = "retainer.withdraw.list.loadFailed";
            Trace.Fault("inventory.withdrawalList.load", ex);
        }
    }

    public void RetryRetainerWithdrawalList()
    {
        if (!RetainerAutomationBusy && session.ConfirmedOwner is { } owner)
            LoadRetainerWithdrawalList(owner);
    }

    public bool SaveRetainerWithdrawalItems(IEnumerable<RetainerWithdrawalItem> items, bool merge = false)
    {
        if (!CanEditRetainerWithdrawalList)
            return false;
        try
        {
            var rows = merge ? RetainerWithdrawalList.Merge(RetainerWithdrawalItems, items) : RetainerWithdrawalList.Validate(items);
            if (rows.Any(x => Game.FindItem(x.ItemId) is not { } item || x.Hq && !item.CanHq))
                throw new ArgumentException("retainer.withdraw.invalid");
            if (RetainerWithdrawalItems.SequenceEqual(rows))
            {
                RetainerWithdrawalListError = null;
                return true;
            }
            withdrawalListStore!.Save(rows);
            RetainerWithdrawalItems = rows;
            RetainerWithdrawalListError = null;
            Trace.Event("inventory.withdrawalList.saved", $"items={rows.Count}");
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            RetainerWithdrawalListError = "retainer.withdraw.invalid";
            return false;
        }
        catch (Exception ex)
        {
            RetainerWithdrawalListError = "retainer.withdraw.list.saveFailed";
            Trace.Fault("inventory.withdrawalList.save", ex);
            return false;
        }
    }

    public bool AddRetainerWithdrawalItem(ItemKey key, long quantity = 1)
    {
        var saved = SaveRetainerWithdrawalItems([new(key.ItemId, quantity, key.IsHQ)], merge: true);
        NoticeKey = saved ? "retainer.withdraw.list.added" : RetainerWithdrawalListError ?? "retainer.withdraw.list.unavailable";
        return saved;
    }

    public bool SetRetainerWithdrawalQuantity(ItemKey key, long quantity)
        => SaveRetainerWithdrawalItems(RetainerWithdrawalItems.Select(x => x.Key == key ? x with { Quantity = quantity } : x));

    public bool RemoveRetainerWithdrawalItem(ItemKey key)
        => SaveRetainerWithdrawalItems(RetainerWithdrawalItems.Where(x => x.Key != key));

    public void OpenRetainerWithdrawalList()
    {
        if (Navigate(WorkspacePage.Retainers))
            RetainerWithdrawalOpenRevision++;
    }
}
