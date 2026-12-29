using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private readonly record struct DeveloperMcpHoldingKey(
        string Source,
        int? OwnerIndex,
        string StorageGroup,
        ItemKey Item,
        DataQuality Quality,
        bool PositionsKnown,
        DateTimeOffset? ObservedAt);

    private IReadOnlyList<CatalogItem>? developerMcpCatalogSource;
    private IReadOnlyList<DeveloperMcpItem> developerMcpItems = [];
    private IReadOnlyDictionary<uint, DeveloperMcpItem> developerMcpItemById = new Dictionary<uint, DeveloperMcpItem>();
    private IReadOnlyList<Aetherfolio.Game.RecipeFact>? developerMcpRecipeSource;
    private IReadOnlyList<CatalogItem>? developerMcpRecipeItemSource;
    private IReadOnlyList<DeveloperMcpRecipe> developerMcpRecipes = [];
    private IReadOnlyList<DeveloperMcpRecipe> developerMcpRecipesWithoutProgress = [];

    private void PublishDeveloperMcpData()
    {
        if (developerApi is null)
            return;

        if (!ReferenceEquals(developerMcpCatalogSource, itemCatalog))
        {
            developerMcpCatalogSource = itemCatalog;
            developerMcpItems = Array.AsReadOnly(itemCatalog.Select(item => new DeveloperMcpItem(
                item.Id, item.Name, item.Category, item.CanHq, item.IconId, item.StackSize)).ToArray());
            developerMcpItemById = developerMcpItems.ToDictionary(item => item.ItemId);
        }

        if (!ReferenceEquals(developerMcpRecipeSource, Game.Recipes)
            || !ReferenceEquals(developerMcpRecipeItemSource, itemCatalog))
        {
            developerMcpRecipeSource = Game.Recipes;
            developerMcpRecipeItemSource = itemCatalog;
            var recipes = Game.Recipes.Select(recipe =>
            {
                var ingredients = recipe.Definition.Ingredients.Select(ingredient =>
                {
                    var name = developerMcpItemById.TryGetValue(ingredient.Item.ItemId, out var item)
                        ? item.Name
                        : Game.FindItem(ingredient.Item.ItemId)?.Name;
                    return new DeveloperMcpIngredient(ingredient.Item.ItemId, name, ingredient.Quantity);
                }).ToArray();

                return new DeveloperMcpRecipe(
                    recipe.Id,
                    recipe.Output.Id,
                    recipe.Output.Name,
                    recipe.Output.CanHq,
                    recipe.Definition.Yield,
                    recipe.CraftType,
                    recipe.CraftName,
                    recipe.Level,
                    recipe.ItemLevel,
                    recipe.Kind.ToString(),
                    recipe.NotebookCategory.ToString(),
                    recipe.NotebookName,
                    recipe.IsFirstCraftCandidate,
                    recipe.Completion.ToString(),
                    Array.AsReadOnly(ingredients));
            }).ToArray();
            developerMcpRecipes = Array.AsReadOnly(recipes);
            developerMcpRecipesWithoutProgress = Array.AsReadOnly(recipes
                .Select(recipe => recipe with { Completion = "Unknown" })
                .ToArray());
        }

        // 不在已确认角色会话内公开任何角色库存；临时登出/切换只保留非个人静态目录。
        var canReadCurrentOwner = session.CanRead;
        var holdings = canReadCurrentOwner ? BuildDeveloperMcpHoldings(Storage) : [];
        var recipeCatalogAvailable = Game.Recipes.Count > 0;
        var recipeProgressState = !canReadCurrentOwner
            ? "unavailable"
            : !recipeCatalogAvailable
            ? catalogTask is not null ? "loading" : RecipeCatalogFailed ? "unavailable" : "notLoaded"
            : RecipeProgressReady ? "ready"
            : RecipeProgressInProgress ? "loading"
            : RecipeProgressPending ? "pending"
            : RecipeProgressFailed ? "unavailable"
            : "unknown";

        developerApi.PublishMcpModel(new(
            developerMcpItems,
            new DeveloperMcpInventory(
                canReadCurrentOwner ? Game.Snapshot.Quality.ToString() : DataQuality.Unavailable.ToString(),
                canReadCurrentOwner && Game.Snapshot.IsComplete,
                canReadCurrentOwner ? Game.Snapshot.CapturedAt : null,
                canReadCurrentOwner && InventoryPending,
                canReadCurrentOwner ? RetainerInventory.State.ToString() : "Unknown",
                canReadCurrentOwner ? RetainerInventory.Owners.Count : 0,
                canReadCurrentOwner ? RetainerInventory.CapturedAt : null,
                canReadCurrentOwner ? SaddlebagInventory.State(SaddlebagGroup.Normal).ToString() : "Unknown",
                canReadCurrentOwner ? SaddlebagInventory.CapturedAt(SaddlebagGroup.Normal) : null,
                canReadCurrentOwner ? SaddlebagInventory.State(SaddlebagGroup.Premium).ToString() : "Unknown",
                canReadCurrentOwner ? SaddlebagInventory.CapturedAt(SaddlebagGroup.Premium) : null,
                holdings),
            new(
                recipeCatalogAvailable,
                recipeProgressState,
                canReadCurrentOwner && RecipeProgressReady,
                canReadCurrentOwner && (RecipeProgressPending || RecipeProgressInProgress || catalogTask is not null),
                developerMcpRecipes.Count,
                canReadCurrentOwner ? developerMcpRecipes : developerMcpRecipesWithoutProgress)));
    }

    private IReadOnlyList<DeveloperMcpHolding> BuildDeveloperMcpHoldings(IReadOnlyList<StorageContainer> storage)
    {
        var quantities = new Dictionary<DeveloperMcpHoldingKey, long>();
        foreach (var container in storage)
        {
            // 此只读接口没有装备中、兵装库或估算标识，不能把新来源当水晶或把推算值当实读。
            if (container.Source is "equipped" or "armory" || container.RosterListings.HasValue)
                continue;
            int? ownerIndex = null;
            if (container.Source == "retainer" && container.Owner > 0)
            {
                var rank = RetainerInventory.DisplayOrder.RetainerRank(container.Owner);
                if (rank != int.MaxValue)
                    ownerIndex = rank + 1;
            }

            var group = DeveloperMcpStorageGroup(container);
            var observedAt = DeveloperMcpObservedAt(container);
            foreach (var slot in container.Slots)
            {
                if (slot.Item is not { } item || slot.Excluded)
                    continue;

                var key = new DeveloperMcpHoldingKey(
                    container.Source,
                    ownerIndex,
                    group,
                    item,
                    container.Quality,
                    container.PositionKind != SlotPositionKind.Unknown,
                    observedAt);
                quantities[key] = checked(quantities.GetValueOrDefault(key) + slot.Quantity);
            }
        }

        var rows = quantities.Select(entry =>
        {
            var key = entry.Key;
            developerMcpItemById.TryGetValue(key.Item.ItemId, out var fact);
            var fallback = fact is null ? Game.FindItem(key.Item.ItemId) : null;
            return new DeveloperMcpHolding(
                key.Source,
                key.OwnerIndex,
                key.StorageGroup,
                key.Item.ItemId,
                fact?.Name ?? fallback?.Name,
                fact?.Category ?? fallback?.Category,
                key.Item.IsHQ,
                entry.Value,
                key.Quality.ToString(),
                key.PositionsKnown,
                key.ObservedAt);
        });

        return Array.AsReadOnly(rows
            .OrderBy(x => x.Source, StringComparer.Ordinal)
            .ThenBy(x => x.OwnerIndex)
            .ThenBy(x => x.StorageGroup, StringComparer.Ordinal)
            .ThenBy(x => x.ItemId)
            .ThenBy(x => x.IsHq)
            .ToArray());
    }

    private static string DeveloperMcpStorageGroup(StorageContainer container)
    {
        if (container.Source == "saddlebag")
            return container.Container >= 4100 ? "premium" : "normal";

        if (container.Source == "retainer")
        {
            if (container.Container is >= 10000 and <= 10006)
                return "inventory";
            return container.Container switch
            {
                12001 => "crystals",
                12002 => "market",
                12999 => "combined",
                _ => "other"
            };
        }

        return container.Container <= 3 ? "bags" : "crystals";
    }

    private DateTimeOffset? DeveloperMcpObservedAt(StorageContainer container) => container.Source switch
    {
        "current" => Game.Snapshot.CapturedAt,
        "saddlebag" => SaddlebagInventory.CapturedAt(container.Container >= 4100
            ? SaddlebagGroup.Premium : SaddlebagGroup.Normal),
        "retainer" when container.Container == 12002
            => RetainerInventory.Owners.FirstOrDefault(owner => owner.Alias == container.Owner)?.MarketCapturedAt,
        "retainer" => RetainerInventory.Owners.FirstOrDefault(owner => owner.Alias == container.Owner)?.InventoryCapturedAt,
        _ => null
    };
}
