using Aetherfolio.Core;

namespace Aetherfolio.UI;

internal enum RecipeTreeStop
{
    None, MultipleSources, Cycle, DepthLimit, NodeLimit, QuantityOverflow, InvalidSource
}
internal sealed record RecipeTreeSource(uint Id, long Yield, string Job, int Level, bool CanHq);
internal sealed record RecipeTreeNode(uint ItemId, long Quantity, long Batches, RecipeTreeSource? Recipe,
    RecipeTreeStop Stop, IReadOnlyList<RecipeTreeNode> Children);

/// <summary>
/// 仅展示配方关系与毛需求，不扣库存、不选择歧义来源、不生成执行计划。
/// 调用方决定来源范围；一次构建冻结结果，UI不逐帧遍历完整配方目录。
/// </summary>
internal static class RecipeTreeModel
{
    internal const int MaximumDepth = 7;
    internal const int MaximumNodes = 512;

    public static RecipeTreeNode Build(ItemRecipeInfo root, Func<uint, IReadOnlyList<ItemRecipeInfo>> sources,
        long batches = 1, int maximumDepth = MaximumDepth, int maximumNodes = MaximumNodes)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(sources);
        if (batches <= 0 || maximumDepth is < 1 or > MaximumDepth || maximumNodes is < 1 or > MaximumNodes)
            throw new ArgumentOutOfRangeException(nameof(batches));
        if (!Valid(root))
            throw new ArgumentException("Invalid root recipe.", nameof(root));
        var used = 1;
        var path = new HashSet<uint>();
        var resolved = new Dictionary<uint, ItemRecipeInfo[]>();
        var quantity = Multiply(root.Yield, batches, out var overflow);
        return Visit(root.OutputId, quantity, root, 0, overflow, batches);

        RecipeTreeNode Visit(uint itemId, long required, ItemRecipeInfo? known, int depth, bool quantityOverflow, long knownBatches = 0)
        {
            RecipeTreeNode Stop(RecipeTreeStop reason, ItemRecipeInfo? recipe = null, long count = 0)
                => new(itemId, required, count, Info(recipe), reason, Array.Empty<RecipeTreeNode>());
            if (quantityOverflow)
                return Stop(RecipeTreeStop.QuantityOverflow, known);
            var recipe = known;
            if (recipe is null)
            {
                if (!resolved.TryGetValue(itemId, out var candidates))
                {
                    // 只需区分零、一、多来源；避免为歧义产物复制全部来源。
                    candidates = sources(itemId).DistinctBy(x => x.Id).Take(2).ToArray();
                    resolved[itemId] = candidates;
                }
                if (candidates.Length == 0)
                    return Stop(RecipeTreeStop.None);
                if (candidates.Length > 1)
                    return Stop(RecipeTreeStop.MultipleSources);
                recipe = candidates[0];
            }
            if (!Valid(recipe) || recipe.OutputId != itemId)
                return Stop(RecipeTreeStop.InvalidSource);
            // 不使用(required + yield - 1)，防止向上取整本身溢出。
            var count = knownBatches > 0 ? knownBatches : required / recipe.Yield + (required % recipe.Yield == 0 ? 0 : 1);
            if (path.Contains(recipe.Id))
                return Stop(RecipeTreeStop.Cycle, recipe, count);
            if (depth >= maximumDepth && recipe.Ingredients.Count > 0)
                return Stop(RecipeTreeStop.DepthLimit, recipe, count);
            if (recipe.Ingredients.Count > maximumNodes - used)
                return Stop(RecipeTreeStop.NodeLimit, recipe, count);
            // 先预留本层全部材料，深分支不能吃掉同层后面的材料行。
            used += recipe.Ingredients.Count;
            var ingredients = recipe.Ingredients.ToArray();
            path.Add(recipe.Id);
            try
            {
                var children = ingredients.Select(ingredient =>
                {
                    var demand = Multiply(ingredient.Quantity, count, out var capped);
                    return Visit(ingredient.ItemId, demand, null, depth + 1, capped);
                }).ToArray();
                return new(itemId, required, count, Info(recipe), RecipeTreeStop.None, Array.AsReadOnly(children));
            }
            finally
            {
                path.Remove(recipe.Id);
            }
        }
    }

    private static RecipeTreeSource? Info(ItemRecipeInfo? recipe)
        => recipe is null ? null : new(recipe.Id, recipe.Yield, recipe.Job, recipe.Level, recipe.CanHq);
    private static bool Valid(ItemRecipeInfo recipe) => recipe.Id > 0 && recipe.OutputId > 0 && recipe.Yield > 0
        && recipe.Ingredients.All(x => x.ItemId > 0 && x.Quantity > 0);
    private static long Multiply(long left, long right, out bool overflow)
    {
        overflow = left > long.MaxValue / right;
        return overflow ? long.MaxValue : left * right;
    }
}
