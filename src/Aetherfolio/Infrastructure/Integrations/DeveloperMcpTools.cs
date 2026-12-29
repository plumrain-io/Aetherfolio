using System.Text.Json;

namespace Aetherfolio.Infrastructure;

/// <summary>Immutable, bounded projections published by Framework for the local MCP transport.</summary>
public sealed record DeveloperMcpItem(
    uint ItemId,
    string Name,
    string Category,
    bool CanBeHq,
    uint IconId,
    int? StackSize);

public sealed record DeveloperMcpHolding(
    string Source,
    int? OwnerIndex,
    string StorageGroup,
    uint ItemId,
    string? Name,
    string? Category,
    bool IsHq,
    long Quantity,
    string Quality,
    bool PositionsKnown,
    DateTimeOffset? ObservedAt);

public sealed record DeveloperMcpInventory(
    string CurrentQuality,
    bool CurrentIsComplete,
    DateTimeOffset? CurrentCapturedAt,
    bool RefreshPending,
    string RetainerState,
    int RetainerOwners,
    DateTimeOffset? RetainersCapturedAt,
    string NormalSaddlebagState,
    DateTimeOffset? NormalSaddlebagCapturedAt,
    string PremiumSaddlebagState,
    DateTimeOffset? PremiumSaddlebagCapturedAt,
    IReadOnlyList<DeveloperMcpHolding> Holdings);

public sealed record DeveloperMcpIngredient(
    uint ItemId,
    string? Name,
    long Quantity);

public sealed record DeveloperMcpRecipe(
    uint RecipeId,
    uint OutputItemId,
    string OutputName,
    bool OutputCanBeHq,
    long Yield,
    uint CraftJobId,
    string CraftJob,
    int RecipeLevel,
    uint? ItemLevel,
    string Kind,
    string NotebookCategory,
    string NotebookName,
    bool IsFirstCraftCandidate,
    string Completion,
    IReadOnlyList<DeveloperMcpIngredient> Ingredients);

public sealed record DeveloperMcpRecipeCatalog(
    bool Available,
    string ProgressState,
    bool ProgressReady,
    bool ProgressPending,
    int Total,
    IReadOnlyList<DeveloperMcpRecipe> Recipes);

public sealed record DeveloperMcpReadModel(
    IReadOnlyList<DeveloperMcpItem> Items,
    DeveloperMcpInventory Inventory,
    DeveloperMcpRecipeCatalog RecipeCatalog);

internal static class DeveloperMcpTools
{
    internal const string ProtocolVersion = "2025-03-26";
    private const int MaximumQueryLength = 128;
    private const int MaximumPageSize = 100;
    private const int MaximumOffset = 100_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static object List()
        => new
        {
            tools = new object[]
            {
                new
                {
                    name = "search_items",
                    description = "Search the local static item catalog by name or numeric item ID.",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            query = new { type = "string", minLength = 1, maxLength = MaximumQueryLength },
                            offset = new { type = "integer", minimum = 0, maximum = MaximumOffset },
                            limit = new { type = "integer", minimum = 1, maximum = MaximumPageSize }
                        },
                        required = new[] { "query" },
                        additionalProperties = false
                    },
                    annotations = new
                    {
                        readOnlyHint = true,
                        destructiveHint = false,
                        idempotentHint = true,
                        openWorldHint = false
                    }
                },
                new
                {
                    name = "list_inventory",
                    description = "Read known item holdings from the current character's published inventory snapshot. Historical locations remain marked Stale.",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            itemId = new { type = "integer", minimum = 1, maximum = uint.MaxValue },
                            isHq = new { type = "boolean" },
                            source = new { type = "string", @enum = new[] { "current", "retainer", "saddlebag" } },
                            offset = new { type = "integer", minimum = 0, maximum = MaximumOffset },
                            limit = new { type = "integer", minimum = 1, maximum = MaximumPageSize }
                        },
                        additionalProperties = false
                    },
                    annotations = new
                    {
                        readOnlyHint = true,
                        destructiveHint = false,
                        idempotentHint = true,
                        openWorldHint = false
                    }
                },
                new
                {
                    name = "list_recipes",
                    description = "Search the locally loaded crafting recipe catalog and its published completion state. Unknown completion is not the same as incomplete.",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new
                        {
                            query = new { type = "string", maxLength = MaximumQueryLength },
                            recipeId = new { type = "integer", minimum = 1, maximum = uint.MaxValue },
                            outputItemId = new { type = "integer", minimum = 1, maximum = uint.MaxValue },
                            firstCraftCandidate = new { type = "boolean" },
                            completion = new { type = "string", @enum = new[] { "any", "unknown", "incomplete", "complete", "locked" } },
                            offset = new { type = "integer", minimum = 0, maximum = MaximumOffset },
                            limit = new { type = "integer", minimum = 1, maximum = MaximumPageSize }
                        },
                        additionalProperties = false
                    },
                    annotations = new
                    {
                        readOnlyHint = true,
                        destructiveHint = false,
                        idempotentHint = true,
                        openWorldHint = false
                    }
                }
            }
        };

    internal static object Call(string name, JsonElement arguments, DeveloperMcpReadModel? model)
    {
        if (arguments.ValueKind != JsonValueKind.Object || HasDuplicateProperties(arguments))
            return ToolError("arguments_invalid");

        return name switch
        {
            "search_items" => SearchItems(arguments, model),
            "list_inventory" => ListInventory(arguments, model),
            "list_recipes" => ListRecipes(arguments, model),
            _ => ToolError("tool_not_found")
        };
    }

    private static object SearchItems(JsonElement arguments, DeveloperMcpReadModel? model)
    {
        if (!HasOnlyProperties(arguments, "query", "offset", "limit")
            || !TryGetString(arguments, "query", out var query)
            || string.IsNullOrWhiteSpace(query)
            || query.Length > MaximumQueryLength
            || !TryGetPage(arguments, out var offset, out var limit))
            return ToolError("arguments_invalid");
        if (model is null || model.Items.Count == 0)
            return ToolError("item_catalog_unavailable");

        query = query.Trim();
        var matches = model.Items.Where(item =>
                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || item.ItemId.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal))
            .ToArray();
        return ToolResult(new
        {
            total = matches.Length,
            offset,
            limit,
            items = matches.Skip(offset).Take(limit).Select(item => new
            {
                itemId = item.ItemId,
                item.Name,
                item.Category,
                canBeHq = item.CanBeHq,
                item.IconId,
                item.StackSize
            })
        });
    }

    private static object ListInventory(JsonElement arguments, DeveloperMcpReadModel? model)
    {
        if (!HasOnlyProperties(arguments, "itemId", "isHq", "source", "offset", "limit")
            || !TryGetPage(arguments, out var offset, out var limit))
            return ToolError("arguments_invalid");

        uint? itemId = null;
        if (arguments.TryGetProperty("itemId", out var itemIdElement))
        {
            if (itemIdElement.ValueKind != JsonValueKind.Number || !itemIdElement.TryGetUInt32(out var parsedId) || parsedId == 0)
                return ToolError("arguments_invalid");
            itemId = parsedId;
        }

        bool? isHq = null;
        if (arguments.TryGetProperty("isHq", out var hqElement))
        {
            if (hqElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return ToolError("arguments_invalid");
            isHq = hqElement.GetBoolean();
        }

        string? source = null;
        if (arguments.TryGetProperty("source", out var sourceElement))
        {
            if (sourceElement.ValueKind != JsonValueKind.String)
                return ToolError("arguments_invalid");
            source = sourceElement.GetString();
            if (source is not ("current" or "retainer" or "saddlebag"))
                return ToolError("arguments_invalid");
        }

        if (model is null)
            return ToolError("inventory_unavailable");

        var matches = model.Inventory.Holdings.Where(holding =>
            (itemId is null || holding.ItemId == itemId)
            && (isHq is null || holding.IsHq == isHq)
            && (source is null || holding.Source == source)).ToArray();

        return ToolResult(new
        {
            inventory = new
            {
                model.Inventory.CurrentQuality,
                model.Inventory.CurrentIsComplete,
                model.Inventory.CurrentCapturedAt,
                model.Inventory.RefreshPending,
                retainers = new
                {
                    state = model.Inventory.RetainerState,
                    owners = model.Inventory.RetainerOwners,
                    capturedAt = model.Inventory.RetainersCapturedAt
                },
                saddlebags = new
                {
                    normal = new
                    {
                        state = model.Inventory.NormalSaddlebagState,
                        capturedAt = model.Inventory.NormalSaddlebagCapturedAt
                    },
                    premium = new
                    {
                        state = model.Inventory.PremiumSaddlebagState,
                        capturedAt = model.Inventory.PremiumSaddlebagCapturedAt
                    }
                }
            },
            total = matches.Length,
            offset,
            limit,
            holdings = matches.Skip(offset).Take(limit)
        });
    }

    private static object ListRecipes(JsonElement arguments, DeveloperMcpReadModel? model)
    {
        if (!HasOnlyProperties(arguments, "query", "recipeId", "outputItemId", "firstCraftCandidate", "completion", "offset", "limit")
            || !TryGetPage(arguments, out var offset, out var limit))
            return ToolError("arguments_invalid");

        string query = "";
        if (arguments.TryGetProperty("query", out var queryElement))
        {
            if (queryElement.ValueKind != JsonValueKind.String)
                return ToolError("arguments_invalid");
            query = queryElement.GetString() ?? "";
            if (query.Length > MaximumQueryLength)
                return ToolError("arguments_invalid");
            query = query.Trim();
        }

        uint? recipeId = null;
        if (arguments.TryGetProperty("recipeId", out var recipeIdElement))
        {
            if (recipeIdElement.ValueKind != JsonValueKind.Number
                || !recipeIdElement.TryGetUInt32(out var parsedId)
                || parsedId == 0)
                return ToolError("arguments_invalid");
            recipeId = parsedId;
        }

        uint? outputItemId = null;
        if (arguments.TryGetProperty("outputItemId", out var itemIdElement))
        {
            if (itemIdElement.ValueKind != JsonValueKind.Number
                || !itemIdElement.TryGetUInt32(out var parsedId)
                || parsedId == 0)
                return ToolError("arguments_invalid");
            outputItemId = parsedId;
        }

        bool? firstCraftCandidate = null;
        if (arguments.TryGetProperty("firstCraftCandidate", out var candidateElement))
        {
            if (candidateElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return ToolError("arguments_invalid");
            firstCraftCandidate = candidateElement.GetBoolean();
        }

        var completion = "any";
        if (arguments.TryGetProperty("completion", out var completionElement))
        {
            if (completionElement.ValueKind != JsonValueKind.String)
                return ToolError("arguments_invalid");
            completion = completionElement.GetString() ?? "";
            if (completion is not ("any" or "unknown" or "incomplete" or "complete" or "locked"))
                return ToolError("arguments_invalid");
        }

        if (model is null || !model.RecipeCatalog.Available)
            return ToolError("recipe_catalog_unavailable");

        var matches = model.RecipeCatalog.Recipes.Where(recipe =>
            (recipeId is null || recipe.RecipeId == recipeId)
            && (outputItemId is null || recipe.OutputItemId == outputItemId)
            && (firstCraftCandidate is null || recipe.IsFirstCraftCandidate == firstCraftCandidate)
            && (completion == "any" || string.Equals(recipe.Completion, completion, StringComparison.OrdinalIgnoreCase))
            && (query.Length == 0
                || recipe.OutputName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || recipe.CraftJob.Contains(query, StringComparison.OrdinalIgnoreCase)
                || recipe.NotebookName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || recipe.Ingredients.Any(ingredient => ingredient.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)))
            .ToArray();

        return ToolResult(new
        {
            catalogAvailable = model.RecipeCatalog.Available,
            progressState = model.RecipeCatalog.ProgressState,
            progressReady = model.RecipeCatalog.ProgressReady,
            progressPending = model.RecipeCatalog.ProgressPending,
            total = matches.Length,
            offset,
            limit,
            recipes = matches.Skip(offset).Take(limit)
        });
    }

    private static bool TryGetPage(JsonElement arguments, out int offset, out int limit)
    {
        offset = 0;
        limit = 50;
        if (arguments.TryGetProperty("offset", out var offsetElement)
            && (offsetElement.ValueKind != JsonValueKind.Number
                || !offsetElement.TryGetInt32(out offset)
                || offset is < 0 or > MaximumOffset))
            return false;
        if (arguments.TryGetProperty("limit", out var limitElement)
            && (limitElement.ValueKind != JsonValueKind.Number
                || !limitElement.TryGetInt32(out limit)
                || limit is < 1 or > MaximumPageSize))
            return false;
        return true;
    }

    private static bool TryGetString(JsonElement value, string name, out string result)
    {
        result = "";
        if (!value.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
            return false;
        result = element.GetString() ?? "";
        return true;
    }

    internal static bool HasDuplicateProperties(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!names.Add(property.Name))
                return true;
        return false;
    }

    internal static bool HasOnlyProperties(JsonElement value, params string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object || HasDuplicateProperties(value))
            return false;
        var accepted = new HashSet<string>(allowed, StringComparer.Ordinal);
        return value.EnumerateObject().All(property => accepted.Contains(property.Name));
    }

    internal static string Serialize(object value) => JsonSerializer.Serialize(value, JsonOptions);

    internal static object ToolResult(object value)
    {
        var text = Serialize(value);
        return new
        {
            content = new[] { new { type = "text", text } },
            isError = false
        };
    }

    internal static object ToolError(string code)
        => new
        {
            content = new[] { new { type = "text", text = Serialize(new { error = code }) } },
            isError = true
        };
}
