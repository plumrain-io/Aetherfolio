using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

/// <summary>页面只持有轻量交互条件与活动结果；静态目录和索引仍由共享查询编排提供。</summary>
public sealed class ItemBrowserViewModel(ItemBrowseScope scope)
{
    public ItemBrowseScope Scope { get; } = scope;
    public string Query { get; set; } = "";
    public ItemQualityFilter Quality
    {
        get; set;
    }
    public ItemPolicyFilter Policy
    {
        get; set;
    }
    public ItemBrowseSort Sort
    {
        get; set;
    }
    public string Category { get; set; } = "";
    public int? CategoryGroup
    {
        get; set;
    }
    public string Tag { get; set; } = "";
    public int Page
    {
        get; set;
    }
    public int PageSize { get; set; } = 30;
    public InventorySourceFilter Source
    {
        get; set;
    } = scope == ItemBrowseScope.Catalog
        ? InventorySourceFilter.All : InventorySourceFilter.Current;
    public int Owner
    {
        get; set;
    }
    public uint? Container
    {
        get; set;
    }
    public long? Minimum
    {
        get; set;
    }
    public long? Maximum
    {
        get; set;
    }
    public DataQuality? Status
    {
        get; set;
    }
    public bool Reverse
    {
        get; set;
    }
    public bool Regex { get; set; } = true;
    public ItemSearchOptions Options { get; set; } = new();
    public ItemKey? SelectedKey
    {
        get; set;
    }
    public HashSet<ItemKey> Checked { get; } = [];
    public bool ShowFilters;
    public bool BatchMode;
    public readonly HashSet<Guid> BatchTags = [];
    public int BatchTagAction;
    public int BatchProtectionAction;
    public Guid? ActiveSavedFilter;
    public float ScrollY
    {
        get; set;
    }
    public float SlotScrollY
    {
        get; set;
    }
    public long Revision
    {
        get; set;
    }
    public ItemBrowsePage Results { get; set; } = new([], 0, 0, 1);
    public string? Error
    {
        get; set;
    }
    public bool Failed
    {
        get; set;
    }

    public void ReleaseResults() => Results = new([], 0, 0, 1);
}
