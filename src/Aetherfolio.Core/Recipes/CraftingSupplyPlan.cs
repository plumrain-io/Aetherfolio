namespace Aetherfolio.Core;

public enum CraftingGoalKind
{
    AdditionalCrafts, AdditionalItems, StockTarget
}
public sealed record CraftingSupplyGoal(uint RecipeId, CraftingGoalKind Kind, long Quantity);
public sealed record CraftingBatch(ItemKey Output, long Requested, long Allocated, long Crafts, long Extra);
public sealed record CraftingSupplyPlan(IReadOnlyList<CraftingBatch> Batches, MaterialPlan Materials)
{
    /// <summary>成品先按目标分配，剩余库存仅交给同一份拓扑展开。多来源不擅自选择配方。</summary>
    public static CraftingSupplyPlan Build(IReadOnlyList<CraftingSupplyGoal> goals, IEnumerable<Recipe> catalog,
        InventorySnapshot bag, ISet<ItemKey> direct, CancellationToken token = default)
    {
        if (bag.Quality != DataQuality.Fresh || !bag.IsComplete)
            throw new InvalidOperationException("Fresh complete bag required.");
        var definitions = catalog.ToDictionary(x => x.RecipeId);
        var batches = new List<CraftingBatch>();
        var ingredients = new List<MaterialTarget>();
        var reserved = new Dictionary<ItemKey, long>();
        foreach (var goal in goals)
        {
            token.ThrowIfCancellationRequested();
            if (goal.Quantity <= 0 || !Enum.IsDefined(goal.Kind) || !definitions.TryGetValue(goal.RecipeId, out var recipe)
                || recipe.Yield <= 0 || reserved.ContainsKey(recipe.Output))
                throw new ArgumentException("Missing or ambiguous output.");
            var requested = goal.Kind == CraftingGoalKind.AdditionalCrafts ? checked(goal.Quantity * recipe.Yield) : goal.Quantity;
            var allocated = goal.Kind == CraftingGoalKind.StockTarget
                ? Math.Min(requested, bag.GetCount(recipe.Output).Quantity!.Value) : 0;
            reserved.Add(recipe.Output, allocated);
            var need = requested - allocated;
            var crafts = need == 0 ? 0 : 1 + (need - 1) / recipe.Yield;
            batches.Add(new(recipe.Output, requested, allocated, crafts, checked(crafts * recipe.Yield) - need));
            if (crafts > 0)
                foreach (var part in recipe.Ingredients)
                    ingredients.Add(new(part.Item, checked(part.Quantity * crafts)));
        }
        token.ThrowIfCancellationRequested();
        if (ingredients.Count == 0)
            return new(batches, new([]));
        var candidates = definitions.Values.GroupBy(r => r.Output).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First());
        var reachable = new HashSet<ItemKey>();
        var queue = new Queue<ItemKey>(ingredients.Select(x => x.Item));
        var counts = new Dictionary<ItemKey, long>();
        while (queue.TryDequeue(out var key))
        {
            token.ThrowIfCancellationRequested();
            if (!reachable.Add(key))
                continue;
            counts[key] = bag.GetCount(key).Quantity!.Value - reserved.GetValueOrDefault(key);
            if (candidates.TryGetValue(key, out var recipe) && !direct.Contains(key))
                foreach (var part in recipe.Ingredients)
                    queue.Enqueue(part.Item);
        }
        var planner = new MaterialPlanner(candidates.Values.Where(x => reachable.Contains(x.Output)));
        return new(batches.AsReadOnly(), planner.Expand(ingredients,
            new(bag.SourceId, bag.OwnerLabel, DataQuality.Fresh, counts, true, bag.CapturedAt), direct));
    }
}
