namespace Aetherfolio.Core;

public sealed record LocalTablePage<T>(IReadOnlyList<T> Rows, int Page, int PageCount, int Total);

/// <summary>
/// 每张表只保留一份当前快照的投影。数据源、表头或外部事实变化时重算，
/// 离页/关窗时由持有者 Release；不保留旧数据源、查询或列回调。
/// 外部事实集合可通过弱引用识别，原地更新仍须推进 factsVersion。
/// 可选 predicate 的条件变化同样须推进 factsVersion 或 context；不持有谓词委托。
/// </summary>
public sealed class LocalTableProjection<T>
{
    private WeakReference<IReadOnlyList<T>>? sourceReference;
    private WeakReference<LocalTableStateModel>? tableReference;
    private WeakReference<object>? factsReference;
    private IReadOnlyList<T>? rows;
    private long tableRevision = -1;
    private long factsRevision = -1;
    private string? contextKey;
    private LocalTablePage<T>? page;
    private int pageSize;

    public long Revision
    {
        get; private set;
    }

    public IReadOnlyList<T> Get(
        IReadOnlyList<T> source,
        LocalTableStateModel table,
        Func<IReadOnlyList<LocalTableColumn<T>>> columns,
        long factsVersion = 0,
        string? context = null,
        object? factsSource = null,
        Func<T, bool>? predicate = null)
    {
        if (rows is not null
            && tableRevision == table.Revision
            && factsRevision == factsVersion
            && string.Equals(contextKey, context, StringComparison.Ordinal)
            && (factsSource is null
                ? factsReference is null
                : factsReference is not null
                    && factsReference.TryGetTarget(out var previousFacts)
                    && ReferenceEquals(previousFacts, factsSource))
            && tableReference is not null
            && tableReference.TryGetTarget(out var previousTable)
            && ReferenceEquals(previousTable, table)
            && sourceReference is not null
            && sourceReference.TryGetTarget(out var previous)
            && ReferenceEquals(previous, source))
        {
            return rows;
        }

        // 先计算再发布；失败不把旧投影错误标记为新输入的结果。
        var projected = LocalTableQuery.Apply(source, columns(), table.Filters, table.Sorts);
        if (predicate is not null)
            projected = projected.Where(predicate).ToArray();
        sourceReference ??= new(source);
        sourceReference.SetTarget(source);
        tableReference ??= new(table);
        tableReference.SetTarget(table);
        if (factsSource is null)
        {
            factsReference = null;
        }
        else
        {
            factsReference ??= new(factsSource);
            factsReference.SetTarget(factsSource);
        }
        rows = projected;
        tableRevision = table.Revision;
        factsRevision = factsVersion;
        contextKey = context;
        page = null;
        Revision++;
        return projected;
    }

    /// <summary>分页只截取当前本地投影，不重新查询业务数据；每表仅保留当前一页。</summary>
    public LocalTablePage<T> GetPage(
        IReadOnlyList<T> source,
        LocalTableStateModel table,
        Func<IReadOnlyList<LocalTableColumn<T>>> columns,
        int requestedPage,
        int requestedPageSize,
        long factsVersion = 0,
        string? context = null,
        object? factsSource = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestedPageSize);
        var projected = Get(source, table, columns, factsVersion, context, factsSource);
        var pages = (int)Math.Max(1, ((long)projected.Count + requestedPageSize - 1) / requestedPageSize);
        var current = Math.Clamp(requestedPage, 0, pages - 1);
        if (page is not null && page.Page == current && pageSize == requestedPageSize)
        {
            return page;
        }
        var start = current * requestedPageSize;
        var count = Math.Min(requestedPageSize, projected.Count - start);
        var items = new T[count];
        for (var index = 0; index < count; index++)
        {
            items[index] = projected[start + index];
        }
        pageSize = requestedPageSize;
        return page = new(Array.AsReadOnly(items), current, pages, projected.Count);
    }

    public void Release()
    {
        sourceReference = null;
        tableReference = null;
        factsReference = null;
        rows = null;
        page = null;
        pageSize = 0;
        contextKey = null;
        tableRevision = factsRevision = -1;
        Revision++;
    }
}
