using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Aetherfolio.Core;

/// <summary>配方在浏览器中的来源分类。它只描述静态表事实，不代表可以执行制作。</summary>
public enum RecipeKind
{
    Standard,
    Collectable,
    Master,
    Expert,
    Quest,
    Secondary,
    Other
}

public enum RecipeProgressFilter
{
    Any,
    Uncrafted,
    Craftable,
    Complete,
    Locked,
    Unknown
}

public enum RecipeSort
{
    Level,
    ItemLevel,
    Name,
    Progress
}

/// <summary>原生制作笔记分类；未知关联不推断为特殊配方。</summary>
public enum RecipeNotebookCategory
{
    Unknown,
    LevelBased,
    Special,
    Master
}

/// <summary>只按原生分类与分区键匹配；选中分类时包含其下所有分区，不按显示名匹配。</summary>
public readonly record struct RecipeSpecialFilter(uint CategoryId, uint? DivisionId = null)
{
    public bool Matches(RecipeSpecialFilter? section)
        => section is { } value && value.CategoryId == CategoryId
            && (!DivisionId.HasValue || value.DivisionId == DivisionId);
}

public enum RecipeNotebookFilter
{
    General,
    All,
    LevelBased,
    Special,
    Master
}

/// <summary>
/// 已冻结的配方浏览行。完成状态由游戏适配层回读，后台筛选只消费这个托管值。
/// </summary>
public sealed record RecipeBrowserRow(uint RecipeId, ItemKey Output, string Name, uint CraftType, string CraftName,
    int RecipeLevel, uint? ItemLevel, GoalProgress Progress, RecipeKind Kind, bool IsSelectable, bool OutputCanHq = false,
    IReadOnlyList<string>? Tags = null, bool IsSpecial = false)
{
    public ItemNameSearchName? SearchName
    {
        get; init;
    }
    public ItemTypeFacts? OutputType
    {
        get; init;
    }
    public RecipeNotebookCategory NotebookCategory
    {
        get; init;
    }
    public RecipeSpecialFilter? SpecialSection
    {
        get; init;
    }
    public string NotebookName
    {
        get; init;
    } = "";
    public IReadOnlyList<string> IngredientNames { get; init; } = [];
}

public sealed record RecipeBrowserQuery(string Text = "", IReadOnlySet<uint>? CraftTypes = null,
    int? MinLevel = null, int? MaxLevel = null, RecipeProgressFilter Progress = RecipeProgressFilter.Uncrafted,
    RecipeKind? Kind = null, IReadOnlySet<uint>? OutputItems = null, bool IncludeUnknown = true, bool UseRegex = false,
    RecipeSort Sort = RecipeSort.Level, bool ReverseSort = false, string Tag = "", ItemTypeFilter? OutputType = null,
    RecipeNotebookFilter Notebook = RecipeNotebookFilter.General, RecipeSpecialFilter? SpecialSection = null);

public sealed record RecipeBrowserResult(IReadOnlyList<RecipeBrowserRow> Rows, int Total);

/// <summary>
/// 只读配方发现与筛选：职业、等级、完成状态和配方来源分类均为独立条件。
/// 只提供基于静态配方数据的发现与筛选；不包含队列、宏、自动制作或任何游戏操作。
/// </summary>
public static class RecipeBrowser
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan QueryBudget = TimeSpan.FromSeconds(1);

    public static RecipeBrowserResult Query(IReadOnlyList<RecipeBrowserRow> rows, RecipeBrowserQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        var text = query.Text ?? "";
        if (text.Length > UserInputLimits.SearchExpression)
            throw new RecipeQueryException("recipe.search.tooLong");
        if (query.MinLevel < 0 || query.MaxLevel < 0 || query.MinLevel > query.MaxLevel)
            throw new RecipeQueryException("recipe.invalidRange");
        if (!Enum.IsDefined(query.Progress) || query.Kind.HasValue && !Enum.IsDefined(query.Kind.Value)
            || !Enum.IsDefined(query.Sort) || !Enum.IsDefined(query.Notebook))
            throw new ArgumentOutOfRangeException(nameof(query));

        uint? exactId = uint.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
        Regex? regex = null;
        var phoneticQuery = ItemNameSearchName.IsPhoneticQuery(text) ? text : null;
        if (query.UseRegex && exactId is null)
        {
            try
            {
                regex = new(text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                // 前导/连续*是拼音通配符；其余无效正则仍明确报错。
                if (phoneticQuery is null || !text.Contains('*', StringComparison.Ordinal))
                    throw new RecipeQueryException("recipe.invalidRegex");
            }
        }

        var started = Stopwatch.StartNew();
        var filtered = new List<RecipeBrowserRow>();
        var outputTags = new Dictionary<uint, HashSet<string>>();
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (started.Elapsed >= QueryBudget)
                throw new RecipeQueryException("recipe.queryTimeout");
            if (!MatchesNotebook(row.NotebookCategory, query.Notebook)
                || query.Notebook == RecipeNotebookFilter.Special && query.SpecialSection is { } section && !section.Matches(row.SpecialSection))
                continue;
            if (query.CraftTypes is { } craftTypes && !craftTypes.Contains(row.CraftType))
                continue;
            if (query.OutputItems is { } outputItems && !outputItems.Contains(row.Output.ItemId))
                continue;
            if (query.OutputType is { } type && !type.Matches(row.OutputType?.Category?.Name ?? "",
                row.OutputType?.Category, row.OutputType?.Equippable))
                continue;
            var level = row.RecipeLevel;
            if (query.MinLevel is { } min && level < min || query.MaxLevel is { } max && level > max)
                continue;
            if (query.Kind is { } kind && row.Kind != kind)
                continue;
            if (query.Tag.Length > 0)
            {
                if (!outputTags.TryGetValue(row.Output.ItemId, out var tags))
                {
                    tags = row.Tags is null ? new(StringComparer.OrdinalIgnoreCase)
                        : new(row.Tags, StringComparer.OrdinalIgnoreCase);
                    outputTags.Add(row.Output.ItemId, tags);
                }
                if (!tags.Contains(query.Tag))
                    continue;
            }
            // 已完成/未解锁只接收明确证据；未知仅可追加到全部或未制作候选。
            if (row.Progress == GoalProgress.Unknown)
            {
                if (!IncludesUnknown(query))
                    continue;
            }
            else if (query.Progress != RecipeProgressFilter.Any && !MatchesProgress(row.Progress, query.Progress))
                continue;
            if (!MatchesText(row, text, regex, exactId, phoneticQuery))
                continue;
            filtered.Add(row);
        }

        IOrderedEnumerable<RecipeBrowserRow> ordered = query.Sort switch
        {
            RecipeSort.Name => filtered.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
            RecipeSort.ItemLevel => filtered.OrderByDescending(x => x.ItemLevel.HasValue).ThenByDescending(x => x.ItemLevel),
            RecipeSort.Progress => filtered.OrderBy(x => x.Progress),
            _ => filtered.OrderBy(x => x.RecipeLevel)
        };
        var all = ordered.ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.RecipeId).ToArray();
        if (query.ReverseSort && query.Sort == RecipeSort.ItemLevel)
        {
            var known = all.Where(x => x.ItemLevel.HasValue).Reverse().ToArray();
            var unknown = all.Where(x => !x.ItemLevel.HasValue).ToArray();
            all = known.Concat(unknown).ToArray();
        }
        else if (query.ReverseSort)
            Array.Reverse(all);
        CoreTrace.Verbose(3020, $"recipes.query.complete; rows={all.Length}; sort={query.Sort}");
        return new(Array.AsReadOnly(all), all.Length);
    }

    public static bool IncludesUnknown(RecipeBrowserQuery query)
        => query.Progress == RecipeProgressFilter.Unknown
            || query.IncludeUnknown && query.Progress is RecipeProgressFilter.Any
                or RecipeProgressFilter.Uncrafted or RecipeProgressFilter.Craftable;

    private static bool MatchesNotebook(RecipeNotebookCategory category, RecipeNotebookFilter filter) => filter switch
    {
        RecipeNotebookFilter.General => category != RecipeNotebookCategory.Special,
        RecipeNotebookFilter.LevelBased => category == RecipeNotebookCategory.LevelBased,
        RecipeNotebookFilter.Special => category == RecipeNotebookCategory.Special,
        RecipeNotebookFilter.Master => category == RecipeNotebookCategory.Master,
        _ => true
    };

    private static bool MatchesProgress(GoalProgress progress, RecipeProgressFilter filter) => filter switch
    {
        RecipeProgressFilter.Uncrafted => progress is GoalProgress.Incomplete or GoalProgress.Locked,
        RecipeProgressFilter.Craftable => progress == GoalProgress.Incomplete,
        RecipeProgressFilter.Complete => progress == GoalProgress.Complete,
        RecipeProgressFilter.Locked => progress == GoalProgress.Locked,
        RecipeProgressFilter.Unknown => progress == GoalProgress.Unknown,
        _ => true
    };

    private static bool MatchesText(RecipeBrowserRow row, string text, Regex? regex, uint? exactId, string? phoneticQuery)
    {
        if (text.Length == 0)
            return true;
        if (exactId is { } identity)
            return row.Output.ItemId == identity || row.RecipeId == identity;
        if (regex is not null)
        {
            try
            {
                return regex.IsMatch(row.Name)
                    || regex.IsMatch(row.RecipeId.ToString(CultureInfo.InvariantCulture))
                    || regex.IsMatch(row.Output.ItemId.ToString(CultureInfo.InvariantCulture))
                    || phoneticQuery is not null && row.SearchName?.Matches(phoneticQuery) == true;
            }
            catch (RegexMatchTimeoutException)
            {
                throw new RecipeQueryException("recipe.queryTimeout");
            }
        }
        if (phoneticQuery is not null && text.Contains('*', StringComparison.Ordinal))
            return row.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || row.SearchName?.Matches(phoneticQuery) == true;
        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return tokens.All(token => uint.TryParse(token, out var id) ? row.Output.ItemId == id || row.RecipeId == id
            : row.Name.Contains(token, StringComparison.OrdinalIgnoreCase)
                || row.SearchName?.Matches(token) == true);
    }
}

public sealed class RecipeQueryException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
