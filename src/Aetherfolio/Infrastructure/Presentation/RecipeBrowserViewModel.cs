using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

/// <summary>配方页的查询、详情和勾选独立于物品页；不持有游戏服务或绘制 API。</summary>
public sealed class RecipeBrowserViewModel
{
    public string Text = "";
    public string Tag = "";
    public bool Regex = true;
    public int Progress = (int)RecipeProgressFilter.Uncrafted;
    public int Kind;
    public int Sort = (int)RecipeSort.Level;
    public int MinimumLevel = 1;
    public int MaximumLevel = 100;
    public uint SelectedId;
    public uint? SuspendedId;
    public bool SelectedHq;
    public int PreviewBatches = 1;
    public readonly HashSet<uint> CraftTypes = [];
    public readonly HashSet<uint> Checked = [];
    public bool IncludeUnknown = true;
    public int Notebook = (int)RecipeNotebookFilter.General;
    public RecipeSpecialFilter? SpecialSection;
    public ItemTypeFilter OutputType = new();
    public string IngredientText = "";
    public long IngredientRevision;
    public bool Initialized;
    public bool JobsInitialized;
    public bool Dirty = true;
    public DateTimeOffset Due = DateTimeOffset.MinValue;
    public int CatalogRevision = -1;
    public long OutputFilterRevision = -1;
    public float ScrollY;
    public RecipeBrowserQuery Query { get; set; } = new();
    public RecipeBrowserResult Results { get; set; } = new([], 0);
    public string? Error
    {
        get; set;
    }

    public void Leave()
    {
        // 未提交的输入留在本页；离页时不把旧防抖动作投递至其他页面。
        Due = DateTimeOffset.MinValue;
        Results = new([], 0);
    }

    public void Reset()
    {
        Text = Tag = IngredientText = "";
        Regex = IncludeUnknown = true;
        Progress = (int)RecipeProgressFilter.Uncrafted;
        Kind = 0;
        Sort = (int)RecipeSort.Level;
        MinimumLevel = PreviewBatches = 1;
        MaximumLevel = 100;
        SelectedId = 0;
        SuspendedId = null;
        SelectedHq = false;
        CraftTypes.Clear();
        Checked.Clear();
        Notebook = (int)RecipeNotebookFilter.General;
        SpecialSection = null;
        OutputType = new();
        IngredientRevision++;
        Initialized = JobsInitialized = false;
        Dirty = true;
        CatalogRevision = -1;
        OutputFilterRevision = -1;
        ScrollY = 0;
        Query = new();
        Error = null;
        Leave();
    }
}
