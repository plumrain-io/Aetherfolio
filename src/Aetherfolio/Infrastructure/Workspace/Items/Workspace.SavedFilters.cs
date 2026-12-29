using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    public IReadOnlyList<SavedItemFilterDefinition> SavedFilters => Personal.SavedFilters;

    // 保存确认时使用进入弹窗的不可变快照，不能重新读取可能已变化的当前查询。
    public bool SaveItemFilter(string name, ItemBrowseFilter filter)
        => ChangePersonal("personal.filter.create", data => SavedItemFilterRegistry.Create(data, name, filter));

    public bool RenameSavedFilter(Guid id, string name)
        => ChangePersonal("personal.filter.rename", data => SavedItemFilterRegistry.Rename(data, id, name));

    public bool DeleteSavedFilter(Guid id)
        => ChangePersonal("personal.filter.delete", data => SavedItemFilterRegistry.Delete(data, id));

    public bool ApplySavedFilter(Guid id)
    {
        if (PolicyDirty)
        {
            NoticeKey = "browse.resolveDraftFirst";
            return false;
        }
        var saved = Personal.SavedFilters.FirstOrDefault(x => x.Id == id);
        if (saved is null)
            return false;
        var filter = saved.Filter;
        Navigate(WorkspaceNavigation.PageForItems(filter.Scope));
        Query = filter.Text;
        BrowseCategory = filter.Category;
        BrowseTag = filter.Tag;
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
        BrowseCategoryGroup = filter.CategoryGroup;
        BrowsePage = 0;
        ExpandCatalogForConditions();
        ItemPage.SelectedKey = null;
        BrowseItems();
        NoticeKey = "filters.applied";
        Trace.Event("personal.filter.apply", $"filterId={id:N}");
        return true;
    }
}
