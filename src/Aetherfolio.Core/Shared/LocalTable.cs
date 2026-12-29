namespace Aetherfolio.Core;

/// <summary>
/// 已加载表格的本地排序描述。它只描述列和方向，不携带数据源查询条件。
/// </summary>
public sealed record LocalTableSort(string Key, int Order, bool Descending);

/// <summary>
/// 公共表格列定义。FilterValue 用于当前内存快照的文本过滤，Comparer 用于稳定本地排序。
/// </summary>
public sealed record LocalTableColumn<T>(
    string Key,
    Func<T, string?> FilterValue,
    Comparison<T> Comparer,
    Func<T, bool>? Unknown = null);

/// <summary>
/// 在已加载数据上执行多列文本过滤和稳定排序。不会修改输入集合，也不会访问数据源。
/// </summary>
public static class LocalTableQuery
{
    public static IReadOnlyList<T> Apply<T>(
        IReadOnlyList<T> source,
        IReadOnlyList<LocalTableColumn<T>> columns,
        IReadOnlyDictionary<string, string>? filters = null,
        IReadOnlyList<LocalTableSort>? sorts = null)
    {
        IEnumerable<T> filtered = source;
        if (filters is { Count: > 0 })
        {
            foreach (var column in columns)
            {
                if (!filters.TryGetValue(column.Key, out var text) || string.IsNullOrWhiteSpace(text))
                    continue;

                var terms = ParseFilter(text);
                filtered = filtered.Where(row => MatchesFilter(column.FilterValue(row), terms));
            }
        }

        var activeSorts = sorts?
            .Where(x => !string.IsNullOrWhiteSpace(x.Key))
            .OrderBy(x => x.Order)
            .ToArray();
        if (activeSorts is null or { Length: 0 })
            return filtered.ToArray();

        var byKey = columns.ToDictionary(x => x.Key, StringComparer.Ordinal);
        IOrderedEnumerable<T>? ordered = null;
        foreach (var sort in activeSorts)
        {
            if (!byKey.TryGetValue(sort.Key, out var column))
                continue;

            // 未核验值独立排序；升降序只改变已知数值的次序。
            if (column.Unknown is { } unknown)
                ordered = ordered == null ? filtered.OrderBy(unknown) : ordered.ThenBy(unknown);
            var comparer = Comparer<T>.Create(column.Comparer);
            ordered = ordered is null
                ? sort.Descending ? filtered.OrderByDescending(x => x, comparer) : filtered.OrderBy(x => x, comparer)
                : sort.Descending ? ordered.ThenByDescending(x => x, comparer) : ordered.ThenBy(x => x, comparer);
        }

        return (ordered ?? filtered).ToArray();
    }

    /// <summary>
    /// Parses a compact local table expression. Whitespace-separated terms are ANDed;
    /// terms prefixed with '-' exclude rows containing that term. A lone '-' is
    /// ignored while the user is editing an exclusion.
    /// </summary>
    public static bool MatchesFilter(string? value, string expression)
        => MatchesFilter(value, ParseFilter(expression));

    private readonly record struct FilterTerm(string Text, bool Excluded);

    private static FilterTerm[] ParseFilter(string expression)
    {
        return expression.Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(term => term != "-")
            .Select(term => term[0] == '-'
                ? new FilterTerm(term[1..], true)
                : new FilterTerm(term, false))
            .ToArray();
    }

    private static bool MatchesFilter(string? value, FilterTerm[] terms)
    {
        var haystack = value ?? "";
        foreach (var term in terms)
        {
            var contains = haystack.Contains(term.Text, StringComparison.OrdinalIgnoreCase);
            if (contains == term.Excluded)
            {
                return false;
            }
        }

        return true;
    }
}
