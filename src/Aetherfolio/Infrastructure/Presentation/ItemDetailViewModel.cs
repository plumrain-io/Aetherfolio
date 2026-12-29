using Aetherfolio.Core;
using Aetherfolio.Game;

namespace Aetherfolio.Infrastructure;

/// <summary>一个详情组件只保留当前目标的表现快照，索引弱引用不延长共享缓存寿命。</summary>
public sealed record ItemVendorPreview(string Npc, string Cost, long Quantity, bool Conditional);

public sealed class ItemDetailViewModel(Func<uint, string?>? itemName = null)
{
    private WeakReference<ItemKnowledgeIndex>? knowledge;
    private ItemDefinition? definition;
    private bool loading, failed;
    private string? locale;
    public ItemDetailPresentation? Presentation
    {
        get; private set;
    }
    public long ProjectionCount
    {
        get; private set;
    }
    public double LastProjectionMilliseconds
    {
        get; private set;
    }
    public IReadOnlyList<ItemVendorPreview> VendorPreview { get; private set; } = [];
    public IReadOnlyList<ItemGatheringSource> GatheringSources { get; private set; } = [];
    public ItemFishingMethod FishMethods
    {
        get; private set;
    }

    public ItemDetailPresentation Update(ItemFact item, ItemKey key, ItemKnowledgeIndex? index, bool busy, bool unavailable,
        ITextLocalizer? text = null)
    {
        var sameIndex = index is null ? knowledge is null
            : knowledge?.TryGetTarget(out var previous) == true && ReferenceEquals(previous, index);
        if (Presentation is not null && Presentation.Item == key && ReferenceEquals(definition, item.Definition)
            && sameIndex && busy == loading && unavailable == failed && locale == text?.Locale)
            return Presentation;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        definition = item.Definition;
        knowledge = index is null ? null : new(index);
        loading = busy;
        failed = unavailable;
        locale = text?.Locale;
        ProjectionCount++;
        Presentation = ItemDetailPresentation.Build(key, definition, index, busy, unavailable);
        GatheringSources = index?.Gathering(item.Id).Where(x => !x.Spearfishing).ToArray() ?? [];
        FishMethods = index?.FishMethods(item.Id) ?? ItemFishingMethod.None;
        VendorPreview = text is null ? [] : CreateVendorPreview(Presentation, text);
        LastProjectionMilliseconds = timer.Elapsed.TotalMilliseconds;
        return Presentation;
    }

    private IReadOnlyList<ItemVendorPreview> CreateVendorPreview(ItemDetailPresentation presentation, ITextLocalizer text)
        // 只聚合相同可见摘要，完整购买记录/不同条件及位置仍由来源窗口逐项保留。
        => presentation.Purchases.Select(offer => new ItemVendorPreview(offer.Npc,
            offer.Costs.Count == 0 ? text.T("common.unknown") : string.Join(" + ", offer.Costs.Select(cost =>
                !cost.Resolved ? text.T("common.unknown") : cost.Quantity.ToString("N0", text.Culture) + " "
                    + (cost.ItemId is { } id ? itemName?.Invoke(id) ?? "#" + id : cost.Currency)
                    + (cost.IsHQ ? " HQ" : ""))),
            offer.Receives.First(x => x.Item == presentation.Item).Quantity,
            offer.Conditional || offer.EntryRoutes.Incomplete || offer.EntryRoutes.Paths.Any(x => x.Requirements.Count > 0)))
            .Distinct().Take(2).ToArray();

    public void Reset()
    {
        Presentation = null;
        definition = null;
        knowledge = null;
        VendorPreview = [];
        GatheringSources = [];
        FishMethods = ItemFishingMethod.None;
    }
}
