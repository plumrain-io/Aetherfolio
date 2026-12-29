using Aetherfolio.Core;
using Aetherfolio.UI;

static class RecipeTreeModelTests
{
    private static ItemRecipeInfo R(uint id, uint output, long yield, params ItemIngredient[] ingredients)
        => new(id, output, yield, "职业", 1, ingredients);
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Recipe tree assertion failed.");
    }
    private static int Count(RecipeTreeNode node) => 1 + node.Children.Sum(Count);
    public static void Register(Action<string, Action> test)
    {
        test("Shared recipe tree multiplies batches and rounds each intermediate yield upward", () =>
        {
            var root = R(1, 100, 3, new ItemIngredient(200, 5));
            var intermediate = R(2, 200, 4, new ItemIngredient(300, 2));
            var tree = RecipeTreeModel.Build(root, id => id == 200 ? [intermediate] : [], batches: 2);
            Check(tree.Quantity == 6 && tree.Batches == 2);
            var material = tree.Children.Single();
            Check(material.Quantity == 10 && material.Batches == 3 && material.Children.Single().Quantity == 6);
            Check(material.Children.Single().Recipe is null && material.Children.Single().Stop == RecipeTreeStop.None);
        });
        test("Shared recipe tree keeps repeated branches independent and resolves each item source once", () =>
        {
            var calls = new Dictionary<uint, int>();
            var child = R(2, 200, 2, new ItemIngredient(300, 3));
            var tree = RecipeTreeModel.Build(R(1, 100, 1, new ItemIngredient(200, 1), new ItemIngredient(200, 2)), id =>
            {
                calls[id] = calls.GetValueOrDefault(id) + 1;
                return id == 200 ? [child] : [];
            });
            Check(tree.Children.Count == 2 && tree.Children.All(x => x.Children.Single().Quantity == 3));
            Check(calls.Values.All(x => x == 1));
            Check(tree.Children.All(x => x.Stop == RecipeTreeStop.None));
        });
        test("Shared recipe tree stops cycles per path without suppressing sibling branches", () =>
        {
            var root = R(1, 100, 1, new ItemIngredient(200, 1), new ItemIngredient(200, 2));
            var child = R(2, 200, 1, new ItemIngredient(100, 1));
            var tree = RecipeTreeModel.Build(root, id => id == 100 ? [root] : id == 200 ? [child] : []);
            Check(tree.Children.Count == 2 && tree.Children.All(x => x.Children.Single().Stop == RecipeTreeStop.Cycle));
            Check(Count(tree) == 5);
        });
        test("Shared recipe tree respects caller source scope and does not pick ambiguous or invalid recipes", () =>
        {
            var root = R(1, 100, 1, new ItemIngredient(200, 1));
            var a = R(2, 200, 1, new ItemIngredient(300, 1));
            var b = a with
            {
                Id = 3
            };
            Check(RecipeTreeModel.Build(root, _ => [a, b]).Children.Single().Stop == RecipeTreeStop.MultipleSources);
            Check(RecipeTreeModel.Build(root, id => id == 200 ? [a] : []).Children.Single().Children.Single().ItemId == 300);
            Check(RecipeTreeModel.Build(root, _ => [a with { Yield = 0 }]).Children.Single().Stop == RecipeTreeStop.InvalidSource);
            Check(RecipeTreeModel.Build(root, _ => [a with { OutputId = 999 }]).Children.Single().Stop == RecipeTreeStop.InvalidSource);
        });
        test("Shared recipe tree bounds depth and nodes while reserving every direct material row", () =>
        {
            var chain = RecipeTreeModel.Build(R(1, 100, 1, new ItemIngredient(101, 1)), id => [R(id, id, 1, new ItemIngredient(id + 1, 1))]);
            var cursor = chain;
            for (var i = 0; i < RecipeTreeModel.MaximumDepth; i++)
                cursor = cursor.Children.Single();
            Check(cursor.Stop == RecipeTreeStop.DepthLimit && Count(chain) == RecipeTreeModel.MaximumDepth + 1);
            var bounded = RecipeTreeModel.Build(R(1, 100, 1, new ItemIngredient(200, 1), new ItemIngredient(300, 1)),
                id => [R(id, id, 1, new ItemIngredient(400, 1), new ItemIngredient(500, 1))], maximumNodes: 3);
            Check(Count(bounded) == 3 && bounded.Children.Select(x => x.ItemId).SequenceEqual([200U, 300U]));
            Check(bounded.Children.All(x => x.Stop == RecipeTreeStop.NodeLimit));
        });
        test("Shared recipe tree freezes displayed data after construction", () =>
        {
            var rootIngredients = new List<ItemIngredient> { new(200, 3) };
            var childIngredients = new List<ItemIngredient> { new(300, 2) };
            var root = R(1, 100, 1) with
            {
                Ingredients = rootIngredients
            };
            var child = R(2, 200, 2) with
            {
                Ingredients = childIngredients
            };
            var tree = RecipeTreeModel.Build(root, id => id == 200 ? [child] : []);
            rootIngredients.Clear();
            childIngredients[0] = new(999, 100);
            Check(tree.Children.Single().Quantity == 3 && tree.Children.Single().Children.Single().ItemId == 300);
            Check(tree.Children.Single().Children.Single().Quantity == 4);
        });
        test("Shared recipe tree marks overflow instead of wrapping quantities and rejects invalid requests", () =>
        {
            var rootOverflow = RecipeTreeModel.Build(R(1, 100, long.MaxValue), _ => [], batches: 2);
            Check(rootOverflow.Stop == RecipeTreeStop.QuantityOverflow && rootOverflow.Children.Count == 0);
            var tree = RecipeTreeModel.Build(R(1, 100, 1, new ItemIngredient(200, long.MaxValue)), _ => [], batches: 2);
            Check(tree.Children.Single().Stop == RecipeTreeStop.QuantityOverflow);
            var maximum = RecipeTreeModel.Build(R(1, 100, 1, new ItemIngredient(200, long.MaxValue)), id => id == 200 ? [R(2, 200, 2, new ItemIngredient(300, 1))] : []);
            Check(maximum.Children.Single().Batches == long.MaxValue / 2 + 1);
            Check(maximum.Children.Single().Children.Single().Quantity == long.MaxValue / 2 + 1);
            try
            {
                RecipeTreeModel.Build(R(1, 100, 0), _ => []);
                throw new Exception("Expected invalid recipe rejection.");
            }
            catch (ArgumentException) { }
            try
            {
                RecipeTreeModel.Build(R(1, 100, 1), _ => [], batches: 0);
                throw new Exception("Expected invalid batches rejection.");
            }
            catch (ArgumentOutOfRangeException) { }
        });
    }
}
