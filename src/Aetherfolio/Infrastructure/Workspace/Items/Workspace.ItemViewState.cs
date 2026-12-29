using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private ItemViewStateStore? itemViewStore;
    private ItemBrowseFilter? pendingItemView, persistedItemView;
    private ViewPageCursor? pendingItemCursor, persistedItemCursor;
    private long itemViewScope;
    private ulong itemViewOwner;

    private void CaptureItemViewState()
    {
        if (disposed || itemViewStore is null || itemViewScope != PersonalScopeRevision
            || session.ConfirmedOwner != itemViewOwner)
            return;
        var query = CurrentItemQuery();
        var filter = ItemBrowseFilter.FromQuery(query);
        try
        {
            ItemViewStateStore.Validate(filter);
            pendingItemView = filter;
            pendingItemCursor = ItemViewPageCursor.Capture(query);
        }
        catch (InvalidDataException) { /* 输入范围编辑中不替换最后一个有效视图。 */ }
    }

    // 仅在切页、关窗、换角及卸载时落盘，不逐帧/逐按键写入，也不序列化目录或策略。
    public void FlushItemViewState()
    {
        if (itemViewStore is null || pendingItemView is not { } filter
            || Equals(filter, persistedItemView) && Equals(pendingItemCursor, persistedItemCursor))
            return;
        try
        {
            itemViewStore.Save(filter, pendingItemCursor);
            persistedItemView = filter;
            persistedItemCursor = pendingItemCursor;
            Trace.Event("items.view.saved");
        }
        catch (Exception ex)
        {
            Trace.Fault("items.view.save", ex);
        }
    }

    private void ReleaseItemViewState()
    {
        itemViewStore = null;
        pendingItemView = persistedItemView = null;
        pendingItemCursor = persistedItemCursor = null;
        itemViewScope = 0;
        itemViewOwner = 0;
    }

    private void LoadItemViewState(ulong owner)
    {
        if (owner == 0 || !session.CanRead || session.ConfirmedOwner != owner)
            return;
        try
        {
            var store = partitions.OpenItemView(owner);
            var loaded = store.Load();
            itemViewStore = store;
            itemViewScope = PersonalScopeRevision;
            itemViewOwner = owner;
            pendingItemView = persistedItemView = loaded.Filter;
            pendingItemCursor = persistedItemCursor = loaded.Cursor;
            if (loaded.Filter is not { } filter)
                return;
            // 路由仍由当前页面决定；加载物品条件不能把用户从配方/成就页拉走。
            BrowseScope = WorkspaceNavigation.ItemScope(Page) ?? filter.Scope;
            Query = filter.Text;
            BrowseCategory = filter.Category;
            BrowseCategoryGroup = filter.CategoryGroup;
            BrowseTag = Personal.TagDefinitions.Any(x => string.Equals(x.Name, filter.Tag, StringComparison.OrdinalIgnoreCase))
                ? filter.Tag : "";
            BrowseQuality = filter.Quality;
            BrowsePolicy = filter.Policy;
            BrowseSort = filter.Sort;
            BrowseSource = filter.Source;
            BrowseOwner = 0;
            BrowseContainer = filter.Container;
            BrowseMin = filter.MinQuantity;
            BrowseMax = filter.MaxQuantity;
            BrowseStatus = filter.Status;
            BrowseReverse = filter.ReverseSort;
            SearchOptions = filter.Options ?? new();
            BrowseRegex = filter.UseRegex;
            BrowsePage = ItemViewPageCursor.Restore(loaded.Cursor, CurrentItemQuery());
            FilterResetRevision++;
            // 恢复不能因“条件变化”再次覆盖用户已经保存的“仅显示持有”开关。
            lastCatalogConditions = CatalogConditions();
            BrowseItems(resetPage: false);
            Trace.Event("items.view.loaded", $"recovered={loaded.RecoveredFromBackup}");
        }
        catch (Exception ex)
        {
            ReleaseItemViewState();
            Trace.Fault("items.view.load", ex);
        }
    }
}
