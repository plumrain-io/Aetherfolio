using System.Text.Json;

namespace Aetherfolio.Core;

/// <summary>
/// Serializes the user's recipe list into Artisan's clipboard import shape.
/// This is a passive export only; it does not call Artisan or change its state.
/// </summary>
public static class ArtisanImportSerializer
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string Serialize(string name, IEnumerable<CraftingListEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var normalized = Normalize(entries);
        if (normalized.Count == 0)
            return "";

        var document = new ArtisanDocument(
            0,
            string.IsNullOrWhiteSpace(name) ? "Aetherfolio Crafting List" : name.Trim(),
            normalized.Select(x => new ArtisanRecipe(x.RecipeId, x.Crafts,
                new ArtisanListItemOptions(false, false))).ToArray(),
            [],
            false,
            false,
            false,
            false,
            50,
            false,
            true,
            false);
        return JsonSerializer.Serialize(document, Options);
    }

    public static IReadOnlyList<CraftingListEntry> Normalize(IEnumerable<CraftingListEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var merged = new Dictionary<uint, int>();
        foreach (var entry in entries)
        {
            if (entry.RecipeId == 0 || entry.Crafts is < 1 or > UserInputLimits.MaximumCrafts)
                throw new ArgumentOutOfRangeException(nameof(entries), "Recipe IDs and craft counts must be positive.");
            merged[entry.RecipeId] = checked(merged.GetValueOrDefault(entry.RecipeId) + entry.Crafts);
            if (merged[entry.RecipeId] > UserInputLimits.MaximumCrafts)
                throw new ArgumentOutOfRangeException(nameof(entries), "Merged craft count exceeds the supported limit.");
        }
        return merged.OrderBy(x => x.Key).Select(x => new CraftingListEntry(x.Key, x.Value)).ToArray();
    }

    private sealed record ArtisanDocument(
        uint ID,
        string Name,
        IReadOnlyList<ArtisanRecipe> Recipes,
        IReadOnlyList<uint> ExpandedList,
        bool SkipIfEnough,
        bool SkipLiteral,
        bool Materia,
        bool Repair,
        int RepairPercent,
        bool AddAsQuickSynth,
        bool TidyAfter,
        bool OnlyRestockNonCrafted);

    private sealed record ArtisanRecipe(uint ID, int Quantity, ArtisanListItemOptions ListItemOptions);
    private sealed record ArtisanListItemOptions(bool NQOnly, bool Skipping);
}

/// <summary>
/// Computes direct ingredients for a saved crafting list.
/// It intentionally does not recurse into recipes for those ingredients.
/// </summary>
public sealed record DirectMaterialRequirement(ItemKey Item, long RequiredQuantity);

public sealed record DirectMaterialAnalysis(
    IReadOnlyList<DirectMaterialRequirement> Requirements,
    IReadOnlyList<uint> UnknownRecipeIds)
{
    public bool IsComplete => UnknownRecipeIds.Count == 0;
}

public static class CraftingMaterialAnalyzer
{
    public static DirectMaterialAnalysis Analyze(
        IEnumerable<CraftingListEntry> entries,
        IEnumerable<Recipe> recipes)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(recipes);

        var byId = new Dictionary<uint, Recipe>();
        foreach (var recipe in recipes)
        {
            if (recipe.RecipeId == 0 || recipe.Output.ItemId == 0 || recipe.Yield <= 0
                || recipe.Ingredients.Any(x => x.Item.ItemId == 0 || x.Quantity <= 0))
                throw new ArgumentException("Recipe IDs, outputs and ingredient quantities must be positive.", nameof(recipes));
            if (!byId.TryAdd(recipe.RecipeId, recipe with
            {
                Ingredients = recipe.Ingredients.ToArray()
            }))
                throw new ArgumentException("Recipe IDs must be unique.", nameof(recipes));
        }

        var requirements = new Dictionary<ItemKey, long>();
        var unknown = new HashSet<uint>();
        foreach (var entry in ArtisanImportSerializer.Normalize(entries))
        {
            if (!byId.TryGetValue(entry.RecipeId, out var recipe))
            {
                unknown.Add(entry.RecipeId);
                continue;
            }

            foreach (var ingredient in recipe.Ingredients)
                requirements[ingredient.Item] = checked(requirements.GetValueOrDefault(ingredient.Item)
                    + checked(ingredient.Quantity * entry.Crafts));
        }

        return new(
            requirements.OrderBy(x => x.Key.ItemId).ThenBy(x => x.Key.IsHQ)
                .Select(x => new DirectMaterialRequirement(x.Key, x.Value)).ToArray(),
            unknown.Order().ToArray());
    }
}
