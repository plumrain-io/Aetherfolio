using Aetherfolio.Core;
using Aetherfolio.Game;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private int recipeTreeCatalogRevision = -1;
    private Dictionary<uint, IReadOnlyList<ItemRecipeInfo>> planningTreeSources = [];
    private uint materialTreeRecipe;
    private long materialTreeBatches;
    private RecipeTreeNode? materialTree;

    private RecipeTreeNode MaterialTree(RecipeFact recipe, long batches)
    {
        if (recipeTreeCatalogRevision != state.Game.RecipeCatalogRevision)
        {
            recipeTreeCatalogRevision = state.Game.RecipeCatalogRevision;
            planningTreeSources = state.Game.Recipes.Where(x => x.IsFirstCraftCandidate)
                .Select(TreeRecipe).GroupBy(x => x.OutputId).ToDictionary(x => x.Key,
                    x => (IReadOnlyList<ItemRecipeInfo>)Array.AsReadOnly(x.Take(2).ToArray()));
            materialTree = null;
        }
        if (materialTree is null || materialTreeRecipe != recipe.Id || materialTreeBatches != batches)
        {
            materialTreeRecipe = recipe.Id;
            materialTreeBatches = batches;
            materialTree = RecipeTreeModel.Build(TreeRecipe(recipe), id => planningTreeSources.GetValueOrDefault(id) ?? [], batches);
            state.Trace.Event("ui.recipeTree.built", $"kind=planning;recipeId={recipe.Id}");
        }
        return materialTree;
    }

    private static ItemRecipeInfo TreeRecipe(RecipeFact recipe) => new(recipe.Id, recipe.Output.Id,
        recipe.Definition.Yield, recipe.CraftName, recipe.Level,
        Array.AsReadOnly(recipe.Definition.Ingredients.Select(x => new ItemIngredient(x.Item.ItemId, x.Quantity)).ToArray()), recipe.Output.CanHq);

    private void DrawSharedRecipeTree(string id, RecipeTreeNode tree, bool showOutput, bool rootHq = false,
        IReadOnlyList<RecipeTreeColumn>? columns = null, bool fillHeight = false)
        => RecipeTreeRenderer.Draw(id, tree, showOutput, true,
            itemId => state.Game.FindItem(itemId)?.Name ?? "#" + itemId,
            value => state.FormatCount(value), (key, args) => T(key, args),
            (node, labelStartScreenX) =>
            {
                var fact = state.Game.FindItem(node.ItemId);
                if (fact is null)
                    return;
                var key = new ItemKey(node.ItemId, ReferenceEquals(node, tree) && rootHq && fact.CanHq);
                ItemNameInteraction.Draw(state, fact.Name, node.ItemId, labelStartScreenX);
                DrawItemContextMenu(fact, key, includeInspect: true, recipeId: node.Recipe?.Id ?? 0);
            }, columns, fillHeight, (node, hint, target) => ItemTooltip.Show(state, textures, state.Game.FindItem(node.ItemId), hint,
                ReferenceEquals(node, tree) && rootHq, target, required: ReferenceEquals(node, tree) ? null : node.Quantity));
}
