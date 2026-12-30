using Aetherfolio.Core;
using Aetherfolio.Game;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    public long RecipeSelectionRevision
    {
        get; private set;
    }

    private IReadOnlyDictionary<uint, ItemNameSearchName> RecipeOutputSearchNames()
    {
        if (recipeSearchNamesForItemRevision == ItemNamesRevision
            && recipeSearchNamesForCatalogRevision == Game.RecipeCatalogRevision)
            return recipeOutputSearchNames;

        var names = new Dictionary<uint, ItemNameSearchName>();
        if (ItemNamesReady)
        {
            var outputIds = Game.Recipes.Select(x => x.Output.Id).ToHashSet();
            foreach (var item in itemCatalog)
                if (outputIds.Remove(item.Id) && item.SearchName is { } searchName)
                    names.Add(item.Id, searchName);
        }
        recipeOutputSearchNames = names;
        recipeSearchNamesForItemRevision = ItemNamesRevision;
        recipeSearchNamesForCatalogRevision = Game.RecipeCatalogRevision;
        Trace.Event("recipes.names.index", $"items={names.Count};ready={ItemNamesReady}");
        return recipeOutputSearchNames;
    }

    public IReadOnlyList<RecipeBrowserRow> RecipeBrowserRows(IReadOnlySet<uint>? recipeIds = null)
    {
        var searchNames = RecipeOutputSearchNames();
        var tags = Personal.Items.Where(x => !x.Item.IsHQ).GroupBy(x => x.Item.ItemId).ToDictionary(x => x.Key,
            x => (IReadOnlyList<string>)Array.AsReadOnly(x.SelectMany(y => y.Tags).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()));
        return Game.Recipes.Where(recipe => recipeIds is null || recipeIds.Contains(recipe.Id)).Select(recipe => new RecipeBrowserRow(
            recipe.Id, new(recipe.Output.Id), recipe.Output.Name, recipe.CraftType, recipe.CraftName,
            recipe.Level, recipe.ItemLevel, recipe.Completion switch
            {
                RecipeCompletion.Complete => GoalProgress.Complete,
                RecipeCompletion.Incomplete => GoalProgress.Incomplete,
                RecipeCompletion.Locked => GoalProgress.Locked,
                _ => GoalProgress.Unknown
            }, recipe.Kind, recipe.IsFirstCraftCandidate, recipe.Output.CanHq,
            tags.GetValueOrDefault(recipe.Output.Id) ?? [], !recipe.IsFirstCraftCandidate)
        {
            SearchName = searchNames.GetValueOrDefault(recipe.Output.Id),
            OutputType = recipe.OutputType,
            IngredientNames = recipe.IngredientNames,
            NotebookCategory = recipe.NotebookCategory,
            SpecialSection = recipe.SpecialSection?.Key,
            NotebookName = recipe.NotebookName
        }).ToArray();
    }
}
