using System.Globalization;

using Aetherfolio.Core;
using Aetherfolio.Game;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private readonly Dictionary<ItemBrowseScope, ItemBrowserViewModel> itemPages =
        Enum.GetValues<ItemBrowseScope>().ToDictionary(scope => scope, scope => new ItemBrowserViewModel(scope));
    public ItemBrowserViewModel ItemPage => itemPages[BrowseScope];
    public ItemBrowserViewModel GetItemPage(ItemBrowseScope scope) => itemPages[scope];

    private void ResetItemPages()
    {
        foreach (var scope in Enum.GetValues<ItemBrowseScope>())
            itemPages[scope] = new(scope);
    }

    public ItemInformationSession ItemInformation { get; } = new();
    public event Action? ItemInformationRequested;

    public void OpenItemInformation(ItemFact item, bool hq = false, bool related = false)
    {
        if (disposed || item.Id == 0 || hq && !item.CanHq)
            return;
        var revision = ItemInformation.Revision;
        if (!ItemInformation.Request(Game.FindItem(item.Id) ?? item, hq,
            related ? ItemInformationNavigation.Related : ItemInformationNavigation.Entry, PolicyDirty))
            return;
        if (ItemInformation.Revision != revision)
            LoadPolicy();
        LoadKnowledge();
        ItemInformationRequested?.Invoke();
        Trace.Event("items.information.open", $"itemId={item.Id};hq={hq};related={related}");
    }

    public void OpenItemInformation(ItemBrowseRow row)
        => OpenItemInformation(new(row.Item.Id, row.Item.Name, row.Item.Category, row.Item.CanHq, row.Item.IconId), row.Key.IsHQ);

    public void BackItemInformation()
    {
        var revision = ItemInformation.Revision;
        if (ItemInformation.Back(key => Game.FindItem(key.ItemId), PolicyDirty)
            && revision != ItemInformation.Revision)
            LoadPolicy();
    }

    public void CloseItemInformation(bool force = false)
    {
        ItemInformation.Request(null, false, ItemInformationNavigation.Close, !force && PolicyDirty);
    }

    public void ContinueItemSelection(bool save)
    {
        if (ItemInformation.Resolve(save, SavePolicy) && ItemInformation.IsOpen)
            LoadPolicy();
    }

    public void CancelItemSelection() => ItemInformation.CancelPending();

    public void FindHeldItem(ItemKey key)
    {
        Navigate(WorkspacePage.Inventory);
        ResetItemFilters(requestBrowse: false);
        BrowseSource = InventorySourceFilter.All;
        BrowseQuality = key.IsHQ ? ItemQualityFilter.Hq : ItemQualityFilter.Any;
        Query = key.ItemId.ToString(CultureInfo.InvariantCulture);
        BrowseItems();
        Trace.Event("items.findHeld", $"itemId={key.ItemId};hq={key.IsHQ};scope=Inventory");
    }

    public void SelectItem(ItemFact item, bool hq = false)
    {
        autoSelectItem = false;
        ItemPage.SelectedKey = new(item.Id, hq);
        OpenItemInformation(item, hq);
    }
}
