using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

// 页面身份独立于共享的物品渲染器；调用方不能把“物品页”与浏览范围拆开写入。
public enum WorkspacePage
{
    Overview, Inventory, Catalog, Personal, InventoryOptimization, Goals, Retainers, CraftingList, GatheringNotebook, Tags, Filters, Settings, Achievements
}

public static class WorkspaceNavigation
{
    public static WorkspacePage PageForItems(ItemBrowseScope scope) => scope switch
    {
        ItemBrowseScope.Inventory => WorkspacePage.Inventory,
        ItemBrowseScope.Catalog => WorkspacePage.Catalog,
        ItemBrowseScope.Personal => WorkspacePage.Personal,
        _ => throw new ArgumentOutOfRangeException(nameof(scope))
    };

    internal static ItemBrowseScope? ItemScope(WorkspacePage page) => page switch
    {
        WorkspacePage.Inventory => ItemBrowseScope.Inventory,
        WorkspacePage.Catalog => ItemBrowseScope.Catalog,
        WorkspacePage.Personal => ItemBrowseScope.Personal,
        _ => null
    };
}

public sealed partial class Workspace
{
    public WorkspacePage Page
    {
        get; private set;
    }
    // 离开物品页仍保留最后的查询范围；其他页面不能暗中把它改为库存。
    public ItemBrowseScope BrowseScope { get; private set; } = ItemBrowseScope.Inventory;
    public bool IsItemPage => WorkspaceNavigation.ItemScope(Page).HasValue;
    public PageNavigationHistory NavigationHistory { get; private set; } = PageNavigationHistory.Start(WorkspacePage.Overview);

    public void RestoreNavigationHistory(PageNavigationHistory history)
    {
        if (disposed || !Navigate(history.Current, recordHistory: false))
            return;
        NavigationHistory = history;
    }

    public bool MoveNavigationHistory(bool forward)
    {
        if (disposed || NavigationHistory.Move(forward) is not { } next
            || !Navigate(next.Current, recordHistory: false))
            return false;
        NavigationHistory = next;
        Trace.Event("ui.navigate.history", $"direction={(forward ? "forward" : "back")};page={Page}");
        return true;
    }

    public bool Navigate(WorkspacePage page) => Navigate(page, recordHistory: true);

    private bool Navigate(WorkspacePage page, bool recordHistory)
    {
        if (disposed || !Enum.IsDefined(page))
        {
            Trace.Event("ui.navigate.rejected", "reason=unknownPage");
            return false;
        }
        if (Page == page)
            return true;
        var previous = Page;
        Page = page;
        if (recordHistory)
            NavigationHistory = NavigationHistory.Visit(page);
        // 离页后的旧查询可以更新数据，但不能把用户从新页面拉回去。
        autoSelectItem = false;
        if (WorkspaceNavigation.ItemScope(page) is { } scope && BrowseScope != scope)
        {
            ItemPage.ReleaseResults();
            BrowseScope = scope;
            // 递增查询版本，拒收切换前的后台结果；具体动作随后设置自己的查询参数。
            BrowseItems(resetPage: false);
        }
        Trace.Event("ui.navigate", $"from={previous};page={page}");
        return true;
    }
}
