namespace Aetherfolio.UI;

/// <summary>
/// 通用多选数据模型。冻结页面提供的候选集合，以业务键操作；选择状态由调用方持有。
/// 清空只撤销本范围的选择，不删除候选项、扩大候选范围或改动其他筛选。
/// </summary>
internal sealed class DataPickerSelection<TValue, TItem> where TValue : notnull
{
    private readonly (TValue Value, TItem Item)[] entries;
    private readonly HashSet<TValue> values;
    public IReadOnlyList<TItem> Items
    {
        get;
    }

    public DataPickerSelection(IEnumerable<TItem> items, Func<TItem, TValue> key)
    {
        values = [];
        entries = items.Select(item => (Value: key(item), Item: item)).Where(x => values.Add(x.Value)).ToArray();
        Items = Array.AsReadOnly(entries.Select(x => x.Item).ToArray());
    }

    public bool Contains(TValue value) => values.Contains(value);
    public IReadOnlyList<TValue> GetSelected(ISet<TValue> selected)
        => Array.AsReadOnly(entries.Where(x => selected.Contains(x.Value)).Select(x => x.Value).ToArray());
    public IReadOnlyList<TItem> GetSelectedItems(ISet<TValue> selected)
        => Array.AsReadOnly(entries.Where(x => selected.Contains(x.Value)).Select(x => x.Item).ToArray());
    public bool IsAllSelected(ISet<TValue> selected) => values.Count > 0 && values.All(selected.Contains);
    public bool SelectAll(ISet<TValue> selected)
    {
        var changed = false;
        foreach (var value in values)
            changed |= selected.Add(value);
        return changed;
    }
    public bool Clear(ISet<TValue> selected)
    {
        var changed = false;
        foreach (var value in values)
            changed |= selected.Remove(value);
        return changed;
    }
    public bool SetSelected(TValue value, bool active, ISet<TValue> selected)
        => values.Contains(value) && (active ? selected.Add(value) : selected.Remove(value));
    public bool Toggle(TValue value, ISet<TValue> selected)
    {
        if (!values.Contains(value))
            return false;
        if (!selected.Remove(value))
            selected.Add(value);
        return true;
    }
}
