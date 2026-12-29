using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    /// <summary>创建公共标签可以与详情草稿并存；成功后仅把新标签加入当前 Session 草稿。</summary>
    public bool CreateItemInformationTag(string name)
    {
        if (disposed || updatesPaused || InventoryCacheResetBusy || !CanSave || store is null
            || !session.CanRead || !ItemInformation.IsOpen || ItemInformation.Scope != PersonalScopeRevision
            || string.IsNullOrWhiteSpace(name))
            return false;
        using var operation = Trace.Start("personal.information.createTag");
        try
        {
            var trimmed = name.Trim();
            Personal = PersonalDataEditor.SaveChanges(Personal, data => TagRegistry.Create(data, trimmed), store.Save);
            var assigned = PersonalDataEditor.ParseTags(ItemInformation.Tags).ToHashSet(StringComparer.OrdinalIgnoreCase);
            assigned.Add(trimmed);
            ItemInformation.Tags = string.Join(", ", assigned);
            BrowseItems(false);
            NoticeKey = "common.saved";
            operation.Success();
            return true;
        }
        catch (Exception ex)
        {
            operation.Fail(ex);
            Fail("personal.information.createTag", ex);
            return false;
        }
    }

    /// <summary>标签、筛选等角色私有数据统一使用相同的会话与保存门禁。</summary>
    public bool CanEditPersonalData => !disposed && !updatesPaused && !InventoryCacheResetBusy
        && CanSave && store is not null && session.CanRead && !PolicyDirty;

    private bool ChangePersonal(string operationName, Action<PersonalData> change, Action<PersonalData>? after = null)
    {
        if (!CanEditPersonalData)
            return false;
        using var operation = Trace.Start(operationName);
        try
        {
            Personal = PersonalDataEditor.SaveChanges(Personal, change, store!.Save);
            after?.Invoke(Personal);
            BrowseItems(false);
            NoticeKey = "common.saved";
            operation.Success($"policies={Personal.Items.Count};tags={Personal.TagDefinitions.Count};filters={Personal.SavedFilters.Count}");
            return true;
        }
        catch (Exception ex)
        {
            operation.Fail(ex);
            Fail(operationName, ex);
            return false;
        }
    }

    /// <summary>右键菜单为当前角色的单个 ItemKey 立即分配或移除一个已注册标签。</summary>
    public bool SetItemTag(ItemKey item, Guid tagId, bool assigned)
    {
        if (item.ItemId == 0)
            return false;
        return ChangePersonal("personal.tag.assign", data => PersonalItemTags.Set(data, item, tagId, assigned), data =>
        {
            // 右键操作也更新正在打开的详情草稿，避免旧标签在下一次保存时覆盖刚完成的修改。
            if (SelectedItem is not null && SelectedKey == item)
                LoadPolicy();
        });
    }

    /// <summary>创建或复用同名公共标签，只应用到指定品质。</summary>
    public bool CreateAndAssignItemTag(ItemKey item, string name)
    {
        if (item.ItemId == 0 || string.IsNullOrWhiteSpace(name))
            return false;
        return ChangePersonal("personal.tag.createAndAssign", data => PersonalItemTags.CreateAndAssign(data, item, name), data =>
        {
            if (SelectedItem is not null && SelectedKey == item)
                LoadPolicy();
        });
    }

    /// <summary>跳转至当前角色的标签结果；标签数据与库存来源均限于当前角色分区。</summary>
    public bool ApplyTagFilter(Guid id, bool includeMissing)
    {
        if (PolicyDirty)
        {
            NoticeKey = "browse.resolveDraftFirst";
            return false;
        }
        var tag = Personal.TagDefinitions.FirstOrDefault(x => x.Id == id);
        if (tag is null)
            return false;
        Navigate(includeMissing ? WorkspacePage.Personal : WorkspacePage.Inventory);
        ResetItemFilters(requestBrowse: false);
        ItemPage.SelectedKey = null;
        BrowseSource = InventorySourceFilter.All;
        BrowseTag = tag.Name;
        BrowseItems();
        NoticeKey = null;
        Trace.Event("personal.tag.filter", $"tagId={id:N};scope={BrowseScope}");
        return true;
    }

    /// <summary>将精确品质的物品身份转换为目录筛选，不丢弃尚未保存的个人策略草稿。</summary>
    public bool ApplyItemFilter(ItemKey item)
    {
        if (item.ItemId == 0)
            return false;
        if (PolicyDirty)
        {
            NoticeKey = "browse.resolveDraftFirst";
            return false;
        }
        Navigate(WorkspacePage.Catalog);
        ResetItemFilters(clearQuery: false, requestBrowse: false);
        BrowseSource = InventorySourceFilter.All;
        BrowseQuality = item.IsHQ ? ItemQualityFilter.Hq : ItemQualityFilter.Nq;
        Query = item.ItemId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ItemPage.SelectedKey = null;
        SubmitItemSearch();
        Trace.Event("items.filter.identity", $"itemId={item.ItemId};hq={item.IsHQ}");
        return true;
    }
}
