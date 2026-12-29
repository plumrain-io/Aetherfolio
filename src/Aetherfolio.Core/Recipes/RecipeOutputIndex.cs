namespace Aetherfolio.Core;

/// <summary>
/// 配方产物的轻量反向索引。它只保存产物 ID 与配方数量，不持有完整配方或物品定义。
/// </summary>
public sealed class RecipeOutputIndex
{
    private readonly IReadOnlyDictionary<uint, int> counts;

    private RecipeOutputIndex(IReadOnlyDictionary<uint, int> counts) => this.counts = counts;

    public int DistinctItemCount => counts.Count;
    public int CountFor(uint itemId) => counts.GetValueOrDefault(itemId);
    public bool Contains(uint itemId) => CountFor(itemId) > 0;

    public static RecipeOutputIndex FromCounts(IEnumerable<KeyValuePair<uint, int>> itemRecipeCounts)
    {
        ArgumentNullException.ThrowIfNull(itemRecipeCounts);
        var result = new Dictionary<uint, int>();
        foreach (var (itemId, count) in itemRecipeCounts)
        {
            if (itemId == 0 || count <= 0)
                continue;
            result[itemId] = count;
        }
        return new(result);
    }

    public static RecipeOutputIndex Create(IEnumerable<uint> outputItemIds)
    {
        ArgumentNullException.ThrowIfNull(outputItemIds);
        var result = new Dictionary<uint, int>();
        foreach (var itemId in outputItemIds)
        {
            if (itemId == 0)
                continue;
            result[itemId] = result.GetValueOrDefault(itemId) + 1;
        }
        return new(result);
    }
}
