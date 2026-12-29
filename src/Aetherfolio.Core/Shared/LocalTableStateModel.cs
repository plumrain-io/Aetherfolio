namespace Aetherfolio.Core;

/// <summary>与渲染器无关的轻量表头状态；不持有任何行或数据源。</summary>
public class LocalTableStateModel
{
    private readonly LocalTableStateStore? store;
    private readonly Dictionary<string, string> filters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> columns = new(StringComparer.Ordinal);
    private IReadOnlyList<LocalTableSort> sorts = [];
    public string Key
    {
        get;
    }
    public IReadOnlyDictionary<string, string> Filters => filters;
    public IReadOnlyList<LocalTableSort> Sorts => sorts;
    public IReadOnlyDictionary<string, bool> Columns => columns;
    public int Page
    {
        get; private set;
    }
    public uint? SelectedId
    {
        get; private set;
    }
    public long Revision
    {
        get; private set;
    }

    public LocalTableStateModel(string key = "", LocalTableStateStore? store = null)
    {
        Key = key;
        this.store = store;
        if (store is not null && store.TryGet(key, out var saved))
        {
            foreach (var (column, text) in saved.Filters)
                filters.Add(column, text);
            sorts = saved.Sorts;
            Page = saved.Page;
            SelectedId = saved.SelectedId;
            foreach (var (column, visible) in saved.Columns ?? new Dictionary<string, bool>())
                columns.Add(column, visible);
        }
    }

    public string Filter(string key) => filters.GetValueOrDefault(key, "");
    public bool ColumnVisible(string key, bool defaultVisible) => columns.GetValueOrDefault(key, defaultVisible);
    public void SetColumnVisible(string key, bool visible)
    {
        if (columns.TryGetValue(key, out var previous) && previous == visible)
            return;
        columns[key] = visible;
        CaptureSnapshot();
    }
    public void ResetColumns()
    {
        columns.Clear();
        CaptureSnapshot();
    }
    public void ClearFilters()
    {
        if (filters.Count == 0)
            return;
        filters.Clear();
        Capture();
    }
    public bool SetFilter(string key, string value)
    {
        value ??= "";
        if (string.Equals(Filter(key), value, StringComparison.Ordinal))
            return false;
        if (string.IsNullOrWhiteSpace(value))
            filters.Remove(key);
        else
            filters[key] = value;
        Capture();
        return true;
    }

    public bool AcceptSortSpecs(IReadOnlyList<LocalTableSort> next, bool dirty)
    {
        // 干净帧不覆盖恢复值，也不反复复制排序数组。
        if (!dirty)
            return false;
        var normalized = next.OrderBy(x => x.Order)
            .Select((x, index) => x with { Order = index }).ToArray();
        if (sorts.SequenceEqual(normalized))
            return false;
        sorts = normalized;
        Capture();
        return true;
    }

    public bool SetPage(int page)
    {
        if (page is < 0 or > LocalTableStateStore.MaximumPageIndex || Page == page)
            return false;
        Page = page;
        CaptureSnapshot();
        return true;
    }

    public bool SetSelectedId(uint? id)
    {
        if (id == 0 || SelectedId == id)
            return false;
        SelectedId = id;
        CaptureSnapshot();
        return true;
    }

    public bool ReconcileFilters(IReadOnlyCollection<string> columns)
    {
        if (filters.Keys.All(columns.Contains))
            return false;
        foreach (var key in filters.Keys.Where(x => !columns.Contains(x)).ToArray())
            filters.Remove(key);
        Capture();
        return true;
    }

    public bool ReconcileSorts(IReadOnlyCollection<string> columns)
    {
        if (sorts.All(x => columns.Contains(x.Key)))
            return false;
        sorts = sorts.Where(x => columns.Contains(x.Key)).Select((x, index) => x with { Order = index }).ToArray();
        Capture();
        return true;
    }

    private void Capture()
    {
        Revision++;
        CaptureSnapshot();
    }

    private void CaptureSnapshot() => store?.Capture(new(Key, filters, sorts, Page, SelectedId, columns));
}
