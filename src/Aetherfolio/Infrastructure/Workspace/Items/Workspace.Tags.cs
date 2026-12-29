using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private PersonalData? observedTagUsageData;
    private InventorySnapshot? observedTagUsageSnapshot;
    private IReadOnlyDictionary<Guid, TagUsage> tagUsages = new Dictionary<Guid, TagUsage>();
    public IReadOnlyDictionary<Guid, TagUsage> TagUsages
    {
        get
        {
            UpdateTagUsages();
            return tagUsages;
        }
    }

    private void UpdateTagUsages()
    {
        if (ReferenceEquals(observedTagUsageData, Personal) && ReferenceEquals(observedTagUsageSnapshot, Game.Snapshot))
            return;
        observedTagUsageData = Personal;
        observedTagUsageSnapshot = Game.Snapshot;
        tagUsages = TagRegistry.Usage(Personal, Game.Snapshot);
    }

    public bool ChangeTags(Action<PersonalData> change)
    {
        if (!CanSave || store is null || !session.CanRead || PolicyDirty)
            return false;
        var selectedTagId = Personal.TagDefinitions.FirstOrDefault(x => string.Equals(x.Name, BrowseTag, StringComparison.OrdinalIgnoreCase))?.Id;
        return ChangePersonal("personal.tags.save", change, data =>
        {
            // 当前页面的标签条件跟随注册表 ID 改名；删除后清空失效条件。
            BrowseTag = selectedTagId is { } id ? data.TagDefinitions.FirstOrDefault(x => x.Id == id)?.Name ?? "" : "";
            if (SelectedItem is not null)
                LoadPolicy();
        });
    }

    /// <summary>切换并保存当前角色的界面语言；保存失败时恢复原语言。</summary>
    public bool SetLocale(string locale)
    {
        if (disposed || updatesPaused || InventoryCacheResetBusy || !CanSave || store is null || !session.CanRead)
            return false;
        var previous = Text.Locale;
        if (string.Equals(previous, locale, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!Text.SetLocale(locale))
            return false;
        using var operation = Trace.Start("personal.locale.save");
        try
        {
            // 语言设置独立于物品策略草稿保存，切换语言不应迫使用户先处理未保存的物品编辑。
            Personal = PersonalDataEditor.SaveChanges(Personal, data => data.Locale = Text.Locale, store.Save);
            NoticeKey = "common.saved";
            operation.Success($"locale={Text.Locale}");
            return true;
        }
        catch (Exception ex)
        {
            Text.SetLocale(previous);
            operation.Fail(ex);
            Fail("personal.locale.save", ex);
            return false;
        }
    }

    private void SwitchPersonalScope(ulong currentCharacter)
    {
        FlushItemViewState();
        ReleaseItemViewState();
        FlushNotebookViewState();
        ReleaseNotebookViewState();
        FlushOptimizationTags();
        ReleaseOptimizationTags();
        ReleaseRetainerWithdrawalList();
        // 换角清空草稿、选择与筛选，旧后台结果由浏览版本门禁拒绝。
        Personal = new();
        store = null;
        CanSave = false;
        Recovered = false;
        SelectedCraftingRecipes.Clear();
        CraftingListRevision++;
        RestorePlanningSelection();
        PersonalScopeRevision++;
        CancelItemBatch();
        ResetOrganizationChecklist();
        ResetQuickSearch();
        ResetOwnedSearch();
        ResetInventoryOptimization();
        Interlocked.Exchange(ref requestedMap, null);
        Interlocked.Exchange(ref requestedItemLink, null);
        ReleaseNotebooks();
        ItemInformation.Reset(PersonalScopeRevision);
        RecipePage.Reset();
        ResetItemPages();
        ResetItemFilters();
        NoticeKey = null;
        if (currentCharacter == 0)
            return;
        using var operation = Trace.Start("personal.scope.load");
        try
        {
            store = partitions.OpenCurrent(currentCharacter);
            var result = store.Load();
            Personal = result.Data;
            Recovered = result.RecoveredFromBackup;
            RestorePlanningSelection();
            Text.SetLocale(Personal.Locale);
            CanSave = true;
            operation.Success($"policies={Personal.Items.Count};tags={Personal.TagDefinitions.Count};recipeTargets={SelectedRecipes.Count};directPurchase={DirectPurchase.Count};recovered={Recovered}");
        }
        catch (Exception ex)
        {
            operation.Fail(ex);
            DiagnosticCode = ex.GetType().Name;
            NoticeKey = "common.failed";
        }
        LoadItemViewState(currentCharacter);
        LoadNotebookViewState(currentCharacter);
        LoadOptimizationTags(currentCharacter);
        LoadRetainerWithdrawalList(currentCharacter);
    }
}
