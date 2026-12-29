namespace Aetherfolio.Core;

public sealed record RecipeIngredient(ItemKey Item, long Quantity);
public sealed record Recipe(uint RecipeId, ItemKey Output, long Yield, IReadOnlyList<RecipeIngredient> Ingredients);
public sealed record MaterialTarget(ItemKey Item, long Quantity);

public sealed record MaterialRequirement(ItemKey Item, long RequiredQuantity, long? AvailableQuantity,
    long? MissingQuantity, long? Crafts, bool IsCraftable, bool IsDirectPurchase,
    DataQuality InventoryQuality, bool IsEstimate);

public sealed record MaterialPlan(IReadOnlyList<MaterialRequirement> Requirements)
{
    public bool HasUnknownInventory => Requirements.Any(x => x.MissingQuantity is null);
    public IReadOnlyList<MaterialRequirement> Procurement => Requirements.Where(x => !x.IsCraftable || x.IsDirectPurchase).ToArray();
}

public sealed class MaterialCycleException(IReadOnlyList<ItemKey> path)
    : Exception($"Material recipe cycle: {string.Join(" -> ", path)}")
{
    public IReadOnlyList<ItemKey> Path { get; } = path;
}

public sealed class MaterialPlanner
{
    private readonly Dictionary<ItemKey, Recipe> recipes;

    public MaterialPlanner(IEnumerable<Recipe> recipes)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        this.recipes = [];
        foreach (var recipe in recipes)
        {
            if (recipe.RecipeId == 0 || recipe.Output.ItemId == 0 || recipe.Yield <= 0 || recipe.Ingredients.Any(x => x.Item.ItemId == 0 || x.Quantity <= 0))
                throw new ArgumentException("Recipe IDs, yield and ingredient quantities must be positive.", nameof(recipes));
            // IReadOnlyList 仅限制当前引用的写入接口；调用方原数组仍可变，必须复制以固定本次规则。
            if (!this.recipes.TryAdd(recipe.Output, recipe with
            {
                Ingredients = recipe.Ingredients.ToArray()
            }))
                throw new ArgumentException("Select one recipe per output item before expanding materials.", nameof(recipes));
        }
        CoreTrace.Verbose(2003, $"materials.catalog.created; recipes={this.recipes.Count}");
    }

    public MaterialPlan Expand(IEnumerable<MaterialTarget> targets, InventorySnapshot? inventory = null,
        ISet<ItemKey>? directPurchase = null)
    {
        CoreTrace.Verbose(2000, $"materials.expand.begin; inventory={inventory?.Quality ?? DataQuality.Unknown}; directPurchase={directPurchase?.Count ?? 0}");
        try
        {
            var plan = ExpandCore(targets, inventory, directPurchase);
            CoreTrace.Verbose(2002, $"materials.expand.complete; requirements={plan.Requirements.Count}; procurement={plan.Procurement.Count}; unknown={plan.HasUnknownInventory}");
            return plan;
        }
        catch (Exception ex)
        {
            CoreTrace.Failure(2099, "materials.expand.failed", ex);
            throw;
        }
    }

    private MaterialPlan ExpandCore(IEnumerable<MaterialTarget> targets, InventorySnapshot? inventory, ISet<ItemKey>? directPurchase)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var demands = new Dictionary<ItemKey, long>();
        foreach (var target in targets)
        {
            if (target.Item.ItemId == 0 || target.Quantity <= 0)
                throw new ArgumentOutOfRangeException(nameof(targets));
            demands[target.Item] = checked(demands.GetValueOrDefault(target.Item) + target.Quantity);
        }
        var order = new List<ItemKey>();
        var marks = new Dictionary<ItemKey, int>();
        var path = new List<ItemKey>();
        foreach (var item in Sort(demands.Keys))
            Visit(item);
        order.Reverse();

        var uncertain = new HashSet<ItemKey>();
        var results = new List<MaterialRequirement>();
        foreach (var item in order)
        {
            var required = demands.GetValueOrDefault(item);
            if (required == 0)
                continue;
            var count = inventory?.GetCount(item) ?? new InventoryCount(null, DataQuality.Unknown);
            var exact = !uncertain.Contains(item) && count.Quality == DataQuality.Fresh && count.Quantity.HasValue;
            var missing = exact ? Math.Max(0, required - count.Quantity!.Value) : (long?)null;
            var recipe = recipes.GetValueOrDefault(item);
            var purchased = directPurchase?.Contains(item) == true;
            var craftable = recipe is not null;
            long? crafts = null;
            if (craftable && !purchased)
            {
                // 未知库存只允许给出保守毛需求；净缺口和制作次数保持未知，并向上游传播。
                var quantityForExpansion = missing ?? required;
                var batches = DivideRoundUp(quantityForExpansion, recipe!.Yield);
                crafts = exact ? batches : null;
                foreach (var ingredient in recipe.Ingredients)
                {
                    demands[ingredient.Item] = checked(demands.GetValueOrDefault(ingredient.Item) + checked(batches * ingredient.Quantity));
                    if (!exact)
                        uncertain.Add(ingredient.Item);
                }
            }
            results.Add(new(item, required, count.Quantity, missing, crafts, craftable, purchased, count.Quality, !exact));
        }
        return new(results.OrderBy(x => x.Item.ItemId).ThenBy(x => x.Item.IsHQ).ToArray());

        void Visit(ItemKey item)
        {
            if (marks.TryGetValue(item, out var mark))
            {
                if (mark == 1)
                {
                    var cycleStart = path.IndexOf(item);
                    CoreTrace.Warning(2090, $"materials.cycle; length={path.Count - cycleStart}");
                    throw new MaterialCycleException(path.Skip(cycleStart).Append(item).ToArray());
                }
                return;
            }
            marks[item] = 1;
            path.Add(item);
            if (directPurchase?.Contains(item) != true && recipes.TryGetValue(item, out var recipe))
                foreach (var child in Sort(recipe.Ingredients.Select(x => x.Item).Distinct()))
                    Visit(child);
            path.RemoveAt(path.Count - 1);
            marks[item] = 2;
            order.Add(item);
        }
    }

    private static long DivideRoundUp(long quantity, long divisor) => quantity / divisor + (quantity % divisor == 0 ? 0 : 1);
    private static IEnumerable<ItemKey> Sort(IEnumerable<ItemKey> items) => items.OrderBy(x => x.ItemId).ThenBy(x => x.IsHQ);
}
