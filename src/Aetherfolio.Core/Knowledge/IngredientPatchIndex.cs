namespace Aetherfolio.Core;

/// <summary>只保存原料到配方产物及版本的静态边，不携带名称、商店或地图数据。</summary>
public sealed class IngredientPatchIndex
{
    private const int MaximumRows = 100_000;
    private const int MaximumVisitedItems = 4_096;
    private const int MaximumDepth = 128;
    private const int MaximumVisitedEdges = 16_384;
    private readonly Dictionary<uint, (uint OutputId, decimal Patch)[]> uses;
    private readonly ItemPatchCatalog? itemPatches;

    public static IngredientPatchIndex Empty { get; } = new([]);

    public int EdgeCount
    {
        get;
    }

    public IngredientPatchIndex(IEnumerable<(uint IngredientId, uint OutputId, decimal Patch)> edges, ItemPatchCatalog? itemPatches = null)
    {
        this.itemPatches = itemPatches;
        var grouped = new Dictionary<uint, List<(uint OutputId, decimal Patch)>>();
        var count = 0;
        foreach (var edge in edges)
        {
            if (edge.IngredientId == 0 || edge.OutputId == 0 || edge.Patch < 0)
                throw new InvalidDataException("Invalid ingredient patch edge.");
            if (++count > MaximumRows)
                throw new InvalidDataException("Ingredient patch index exceeds its limit.");
            if (!grouped.TryGetValue(edge.IngredientId, out var values))
                grouped.Add(edge.IngredientId, values = []);
            values.Add((edge.OutputId, edge.Patch));
        }

        uses = grouped.ToDictionary(x => x.Key, x => x.Value.Distinct().ToArray());
        EdgeCount = count;
    }

    /// <summary>沿配方依赖树返回最高已知版本；循环和超大关系图都在固定预算内停止。</summary>
    public decimal? HighestPatch(uint itemId)
    {
        decimal? highest = null;
        foreach (var edge in Walk(itemId))
            if (edge.Patch > 0)
                highest = Max(highest, edge.Patch);
        return highest;
    }

    public ItemPatchVersion? IntroductionPatch(uint itemId) => itemPatches?.Read(itemId);

    public ItemPatchVersion? HighestItemPatch(uint itemId)
    {
        ItemPatchVersion? highest = null;
        foreach (var edge in Walk(itemId))
        {
            var patch = itemPatches is null
                ? edge.Patch > 0 ? new ItemPatchVersion(edge.Patch) : (ItemPatchVersion?)null
                : itemPatches.Read(edge.OutputId);
            if (patch is { } known && (highest is null || known.CompareTo(highest.Value) > 0))
                highest = known;
        }
        return highest;
    }

    private IEnumerable<(uint OutputId, decimal Patch)> Walk(uint itemId)
    {
        if (itemId == 0)
            yield break;
        var queue = new Queue<(uint ItemId, int Depth)>();
        var visited = new HashSet<uint> { itemId };
        queue.Enqueue((itemId, 0));
        var visitedEdges = 0;
        while (queue.TryDequeue(out var current))
        {
            if (current.Depth > MaximumDepth || !uses.TryGetValue(current.ItemId, out var rows))
                continue;
            foreach (var edge in rows)
            {
                if (++visitedEdges > MaximumVisitedEdges)
                    yield break;
                yield return edge;
                if (visited.Count >= MaximumVisitedItems || !visited.Add(edge.OutputId))
                    continue;
                queue.Enqueue((edge.OutputId, current.Depth + 1));
            }
        }
    }

    private static decimal? Max(decimal? left, decimal right)
        => !left.HasValue || right > left.Value ? right : left;
}
