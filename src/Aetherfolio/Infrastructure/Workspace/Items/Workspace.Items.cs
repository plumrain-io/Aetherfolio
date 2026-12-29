using Aetherfolio.Core;
using Aetherfolio.Game;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private IReadOnlyList<CatalogItem> itemCatalog = [];
    public IReadOnlyList<CatalogItem> ItemCatalog => itemCatalog;
    public int MaximumEquipmentFilterLevel { get; private set; } = 100;
    public int MaximumItemFilterLevel { get; private set; } = 999;
    private Task<IReadOnlyList<CatalogItem>>? itemCatalogTask;
    private Task<(ItemBrowser Index, ItemBrowsePage Page)>? itemBrowseTask;
    private BackgroundOperationCancellation? itemBrowseCancellation;
    private bool itemBrowseActive;
    private InventorySnapshot? observedInventory;
    private PersonalData? observedPersonal;
    private IReadOnlyList<StorageContainer>? observedStorage;
    private long browseRevision;
    private long runningBrowseRevision;
    private bool browseRequested = true;
    private bool autoSelectItem;
    private ItemBrowser? itemIndex;
    private ItemBrowseQuery? lastCatalogConditions;
    public BooleanPreference CatalogOwnedOnly { get; internal set; } = new(true);
    public BooleanPreference CopyItemNameOnDoubleClick { get; internal set; } = new(true);
    public BooleanPreference ItemContextMenuActions { get; internal set; } = new(false);
    public BooleanPreference ShowItemLocationTooltip { get; internal set; } = new(false);
    public IntegerPreference ItemLocationTooltipMaxResults
    {
        get; internal set;
    } =
        new(ItemTooltipLimits.MaximumLocationRows, minimum: 1, maximum: ItemTooltipLimits.MaximumLocationRows);
    public BooleanPreference ShowIngredientPatchTooltip { get; internal set; } = new(false);
    public BooleanPreference ShowFirstCraftTooltip { get; internal set; } = new(false);
    public BooleanPreference ShowFloatingLauncher { get; internal set; } = new(false);
    public long FloatingLauncherPositionRevision
    {
        get; private set;
    }
    public void ResetFloatingLauncherPosition() => FloatingLauncherPositionRevision++;
    public ItemQualityFilter BrowseQuality
    {
        get => ItemPage.Quality; set => ItemPage.Quality = value;
    }
    public ItemPolicyFilter BrowsePolicy
    {
        get => ItemPage.Policy; set => ItemPage.Policy = value;
    }
    public ItemBrowseSort BrowseSort
    {
        get => ItemPage.Sort; set => ItemPage.Sort = value;
    }
    public string BrowseCategory
    {
        get => ItemPage.Category; set => ItemPage.Category = value;
    }
    public int? BrowseCategoryGroup
    {
        get => ItemPage.CategoryGroup; set => ItemPage.CategoryGroup = value;
    }
    public string BrowseTag
    {
        get => ItemPage.Tag; set => ItemPage.Tag = value;
    }
    public int BrowsePage
    {
        get => ItemPage.Page; set => ItemPage.Page = value;
    }
    public InventorySourceFilter BrowseSource
    {
        get => ItemPage.Source; set => ItemPage.Source = value;
    }
    public int BrowseOwner
    {
        get => ItemPage.Owner; set => ItemPage.Owner = value;
    }
    public uint? BrowseContainer
    {
        get => ItemPage.Container; set => ItemPage.Container = value;
    }
    public long? BrowseMin
    {
        get => ItemPage.Minimum; set => ItemPage.Minimum = value;
    }
    public long? BrowseMax
    {
        get => ItemPage.Maximum; set => ItemPage.Maximum = value;
    }
    public DataQuality? BrowseStatus
    {
        get => ItemPage.Status; set => ItemPage.Status = value;
    }
    public bool BrowseReverse
    {
        get => ItemPage.Reverse; set => ItemPage.Reverse = value;
    }
    public bool BrowseRegex
    {
        get => ItemPage.Regex; set => ItemPage.Regex = value;
    }

    public ItemSearchOptions SearchOptions
    {
        get => ItemPage.Options;
        // 装备属性从属于左侧装备范围；切换或恢复筛选时不能让隐藏条件继续生效。
        set => ItemPage.Options = value.Equippable == true ? value : value with
        {
            MinLevel = null,
            MaxLevel = null,
            MinMateriaSlots = null,
            MaxMateriaSlots = null,
            AdvancedMelding = null
        };
    }
    public string? ItemQueryError
    {
        get => ItemPage.Error; private set => ItemPage.Error = value;
    }
    public long FilterResetRevision
    {
        get; private set;
    }
    public ItemBrowsePage ItemResults
    {
        get => ItemPage.Results; private set => ItemPage.Results = value;
    }
    public IReadOnlyList<string> ItemCategories { get; private set; } = [];
    public IReadOnlyList<string> ItemTags { get; private set; } = [];
    public IReadOnlyList<GameItemCategory> NativeItemCategories { get; private set; } = [];
    public bool ItemsBusy => itemBrowseActive && !updatesPaused && !ItemBrowseFailed
        && (itemCatalogTask is not null || itemBrowseTask is not null || browseRequested);
    public bool ItemCatalogFailed
    {
        get; private set;
    }
    public bool ItemBrowseFailed
    {
        get => ItemPage.Failed; private set => ItemPage.Failed = value;
    }

    public void SetItemBrowserActive(bool active)
    {
        if (disposed || itemBrowseActive == active)
            return;
        itemBrowseActive = active;
        if (active)
            BrowseItems(resetPage: false, keepAutoSelection: true);
        else
        {
            CancelItemBrowseTask();
            browseRevision++;
            ItemPage.Revision++;
            browseRequested = false;
            ReleaseItemBrowserInputs();
        }
    }

    private void ReleaseItemBrowserInputs()
    {
        itemIndex = null;
        observedInventory = null;
        observedPersonal = null;
        observedStorage = null;
        observedCabinet = null;
        ItemResults = new([], 0, 0, 1);
        ItemTags = [];
        // 分类是小型公共目录，库存优化页也需要；不借用物品浏览索引的寿命。
    }

    public void SelectItemCategory(int? group, string category, bool? equippable = null)
    {
        // 原生分类与“装备/非装备”是同一个类别入口，不能保留上一入口的交叉限制。
        BrowseCategoryGroup = group;
        BrowseCategory = category;
        if (group.HasValue || category.Length > 0)
        {
            var members = itemCatalog.Where(x => (!group.HasValue || x.NativeCategory?.MajorOrder == group)
                && (category.Length == 0 || x.Category == category));
            var hasMembers = false;
            var allEquipment = true;
            foreach (var member in members)
            {
                hasMembers = true;
                allEquipment &= member.Facts?.Equippable == true;
            }
            equippable = hasMembers && allEquipment ? true : null;
        }
        SearchOptions = SearchOptions with
        {
            Equippable = equippable
        };
        BrowseItems();
    }

    public void LoadItemCatalog()
    {
        if (disposed || itemCatalogTask is not null)
            return;
        ItemCatalogFailed = false;
        itemCatalogTask = background.Run(token =>
        {
            using var operation = Trace.Start("items.catalog.read");
            try
            {
                var result = Game.ReadItemCatalog(token);
                operation.Success($"rows={result.Count}");
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                operation.Fail(ex);
                throw;
            }
        });
    }

    // CLI查询清除旧筛选，确保从任何页面都能定位指定物品；UI查询保留当前视角。
    public void Search()
    {
        var requestedQuery = Query;
        Navigate(WorkspacePage.Catalog);
        Query = requestedQuery;
        ResetItemFilters(false, false);
        BrowseSource = InventorySourceFilter.All;
        SubmitItemSearch();
        autoSelectItem = true;
    }
    public void ResetItemFilters(bool clearQuery = true, bool requestBrowse = true)
    {
        FilterResetRevision++;
        BrowsePage = 0;
        if (clearQuery)
            Query = "";
        BrowseCategory = "";
        BrowseTag = "";
        BrowseQuality = ItemQualityFilter.Any;
        BrowseCategoryGroup = null;
        BrowsePolicy = ItemPolicyFilter.Any;
        BrowseSort = ItemBrowseSort.Id;
        BrowseSource = BrowseScope == ItemBrowseScope.Catalog ? InventorySourceFilter.All : InventorySourceFilter.Current;
        BrowseOwner = 0;
        BrowseContainer = null;
        BrowseMin = null;
        BrowseMax = null;
        BrowseStatus = null;
        BrowseReverse = false;
        BrowseRegex = true;
        SearchOptions = new();
        if (requestBrowse)
            BrowseItems();
    }
    public void BrowseItems(bool resetPage = true, bool keepAutoSelection = false)
    {
        CancelItemBrowseTask();
        var conditions = CatalogConditions();
        // 仅实际检索条件变更扩大目录范围；刷新、翻页以及主动重新勾选不能把开关再改回去。
        if (BrowseScope == ItemBrowseScope.Catalog && lastCatalogConditions != conditions && HasCatalogConditions(conditions)
            && CatalogOwnedOnly.Value)
            CatalogOwnedOnly.Set(false);
        lastCatalogConditions = conditions;
        if (resetPage)
            BrowsePage = 0;
        CaptureItemViewState();
        if (!keepAutoSelection)
            autoSelectItem = false;
        browseRevision++;
        ItemPage.Revision++;
        browseRequested = itemBrowseActive && !updatesPaused;
        ItemBrowseFailed = false;
        ItemQueryError = null;
        // 更新期间不显示旧数量，避免换角或保存后误读上一份结果。
        ItemResults = new([], 0, 0, 1);
    }
    public void SetCatalogOwnedOnly(bool value)
    {
        CatalogOwnedOnly.Set(value);
        lastCatalogConditions = CatalogConditions();
        BrowseItems();
    }
    private ItemBrowseQuery CatalogConditions() => CurrentItemQuery() with
    {
        OwnedOnly = false,
        Page = 0,
        PageSize = 30,
        Sort = ItemBrowseSort.Id,
        ReverseSort = false
    };
    public void SubmitItemSearch()
    {
        if (ItemSearchText.TryRemoveHqSuffix(Query, out var keywords))
        {
            Query = keywords;
            BrowseQuality = ItemQualityFilter.Hq;
        }
        else if (BrowseScope == ItemBrowseScope.Inventory)
            BrowseQuality = ItemQualityFilter.Any;
        ExpandCatalogForConditions();
        BrowseItems();
    }
    private void ExpandCatalogForConditions()
    {
        if (BrowseScope == ItemBrowseScope.Catalog && CatalogOwnedOnly.Value && HasCatalogConditions(CurrentItemQuery()))
            CatalogOwnedOnly.Set(false);
    }
    private static bool HasCatalogConditions(ItemBrowseQuery query) => !string.IsNullOrWhiteSpace(query.Text)
        || query.Category.Length > 0 || query.CategoryGroup.HasValue || query.Tag.Length > 0
        || query.Quality != ItemQualityFilter.Any || query.Policy != ItemPolicyFilter.Any
        || query.Source != InventorySourceFilter.All || query.Owner != 0 || query.Container.HasValue
        || query.MinQuantity.HasValue || query.MaxQuantity.HasValue || query.Status.HasValue
        || query.Options is not null && query.Options != new ItemSearchOptions();
    public void SelectItem(ItemBrowseRow row)
        => SelectItem(new ItemFact(row.Item.Id, row.Item.Name, row.Item.Category, row.Item.CanHq, row.Item.IconId), row.Key.IsHQ);

    private CabinetEvidence? observedCabinet;
    private void UpdateItemBrowser()
    {
        if (disposed)
            return;
        var cabinet = Game.CabinetObservation.Current;
        if (!ReferenceEquals(observedCabinet, cabinet))
        {
            observedCabinet = cabinet;
            if (itemBrowseActive && !updatesPaused && SearchOptions.Cabinet is CabinetFilter.Missing or CabinetFilter.Unverified or CabinetFilter.Stored)
                BrowseItems(false, true);
        }
        if (itemBrowseActive && !updatesPaused && (!ReferenceEquals(observedInventory, Game.Snapshot)
            || !ReferenceEquals(observedPersonal, Personal) || !ReferenceEquals(observedStorage, Storage)))
        {
            observedInventory = Game.Snapshot;
            observedPersonal = Personal;
            observedStorage = Storage;
            itemIndex = null;
            BrowseItems(false, true);
        }
        if (itemCatalogTask?.IsCompleted == true)
        {
            var task = itemCatalogTask;
            itemCatalogTask = null;
            try
            {
                itemCatalog = task.GetAwaiter().GetResult();
                MaximumEquipmentFilterLevel = Math.Max(1, itemCatalog.Select(x => x.Facts?.EquipLevel ?? 0).DefaultIfEmpty().Max());
                MaximumItemFilterLevel = Math.Max(1, (int)itemCatalog.Select(x => x.Facts?.ItemLevel ?? 0).DefaultIfEmpty().Max());
                itemIndex = null;
                ItemCategories = Array.AsReadOnly(itemCatalog.Select(x => x.Category).Where(x => x.Length > 0)
                    .Distinct().Order(StringComparer.Ordinal).ToArray());
                NativeItemCategories = Array.AsReadOnly(itemCatalog.Select(x => x.NativeCategory).OfType<GameItemCategory>()
                    .Distinct().OrderBy(x => x.MajorOrder).ThenBy(x => x.MinorOrder).ThenBy(x => x.Id).ToArray());
                ItemNamesReady = false;
                ItemNamesFailed = false;
                ItemNamesRevision++;
                itemNamesCancellation?.Cancel();
                BrowseItems(false, true);
            }
            catch (Exception ex)
            {
                ItemCatalogFailed = true;
                ItemNamesFailed = true;
                ItemNamesRevision++;
                Fail("items.catalog.accept", ex);
            }
        }
        if (itemBrowseTask?.IsCompleted == true)
        {
            var task = itemBrowseTask;
            itemBrowseTask = null;
            itemBrowseCancellation = null;
            try
            {
                var result = task.GetAwaiter().GetResult();
                if (itemBrowseActive && !updatesPaused && runningBrowseRevision == browseRevision)
                {
                    ItemResults = result.Page;
                    BrowsePage = result.Page.Page;
                    // 当前目录可能缩小，保存实际钳制后的页码，不能反复恢复越界页。
                    CaptureItemViewState();
                    itemIndex = result.Index;
                    ItemCategories = result.Index.Categories;
                    ItemTags = result.Index.Tags;
                    NativeItemCategories = result.Index.NativeCategories;
                    if (autoSelectItem && result.Page.Total > 0 && result.Page.Rows.Select(x => x.Item.Id).Distinct().Count() == 1 && result.Page.Total <= 2)
                        SelectItem(result.Page.Rows[0]);
                    autoSelectItem = false;
                    Trace.Event("items.browse.accept", $"rows={ItemResults.Total} page={BrowsePage}");
                }
                else
                    Trace.Event("items.browse.discard", "reason=inputsChanged");
            }
            catch (OperationCanceledException)
            {
                Trace.Event("items.browse.cancelled");
            }
            catch (Exception ex)
            {
                if (itemBrowseActive && !updatesPaused && runningBrowseRevision == browseRevision)
                {
                    ItemBrowseFailed = true;
                    if (ex is ItemQueryException queryError)
                    {
                        ItemQueryError = queryError.Code;
                        Trace.Event("items.query.rejected", $"code={queryError.Code}");
                    }
                    else
                        Fail("items.browse.accept", ex);
                }
                else
                    Trace.Fault("items.browse.discardedFailure", ex);
            }
        }
        if (!itemBrowseActive || updatesPaused || !browseRequested || itemBrowseTask is not null || itemCatalogTask is not null)
            return;
        browseRequested = false;
        runningBrowseRevision = browseRevision;
        // 捕获托管不可变快照；任务不接触服务或UI，过期任务仅观察结果、不回写。
        var snapshot = Game.Snapshot;
        var presence = Game.Locations.GroupBy(x => x.Item).Select(x => new InventoryPresence(x.Key, x.Count())).ToArray();
        var personal = Personal;
        var catalog = itemCatalog;
        var cachedIndex = itemIndex;
        var storage = Storage;
        var query = CurrentItemQuery();
        try
        {
            itemBrowseTask = background.RunCancelable(out itemBrowseCancellation, token =>
        {
            using var operation = Trace.Start("items.browse", $"scope={query.Scope} queryLength={query.Text.Length} page={query.Page}");
            try
            {
                var index = cachedIndex ?? new ItemBrowser(catalog, snapshot, presence, personal, storage, token);
                var result = index.Query(query, token,
                    query.Options?.IncludeDescription == true ? Game.ReadItemDescription : null, cabinet);
                operation.Success($"rows={result.Total} pageRows={result.Rows.Count}");
                return (index, result);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                operation.Fail(ex);
                throw;
            }
        });
        }
        catch
        {
            itemBrowseCancellation = null;
            throw;
        }

    }
    public ItemBrowseQuery CurrentItemQuery() => new(Query, BrowseScope, BrowseCategory, BrowseTag, BrowseQuality, BrowsePolicy, BrowseSort, BrowsePage,
        PageSize: ItemPage.PageSize,
        Source: BrowseSource, Owner: BrowseOwner, Container: BrowseContainer, MinQuantity: BrowseMin, MaxQuantity: BrowseMax, Status: BrowseStatus, ReverseSort: BrowseReverse,
        Options: SearchOptions, UseRegex: BrowseRegex, CategoryGroup: BrowseCategoryGroup,
        OwnedOnly: BrowseScope == ItemBrowseScope.Catalog && CatalogOwnedOnly.Value);
    private void PauseItemBrowser()
    {
        BrowseItems(false);
        browseRequested = false;
        ItemBrowseFailed = true;
        ReleaseItemBrowserInputs();
    }
    private void CancelItemBrowseTask() => itemBrowseCancellation?.Cancel();
    private void DisposeItemBrowser()
    {
        CancelItemBrowseTask();
        itemBrowseActive = browseRequested = false;
        browseRevision++;
        ItemPage.Revision++;
        itemBrowseTask = null;
        itemBrowseCancellation = null;
        ReleaseItemBrowserInputs();
    }
}
