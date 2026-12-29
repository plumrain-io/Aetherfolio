using System.Globalization;

namespace Aetherfolio.UI;

/// <summary>精确ID查询以名称编辑；未编辑仍提交原ID，手工修改后立即成为普通查询。</summary>
internal sealed class ItemQueryDraft
{
    private string? observed;
    private bool editing;
    public string Query { get; private set; } = "";
    public string DisplayText { get; private set; } = "";
    public uint? ExactItemId
    {
        get; private set;
    }
    public void Sync(string query, Func<uint, string?> name, bool resolve = false)
    {
        if (!resolve && observed == query && (editing || ExactItemId.HasValue || !uint.TryParse(query.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            return;
        observed = Query = query;
        DisplayText = query;
        ExactItemId = null;
        editing = false;
        if (uint.TryParse(query.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            && name(id) is { Length: > 0 } itemName)
        {
            DisplayText = itemName;
            ExactItemId = id;
        }
    }
    public void Edit(string value)
    {
        observed = Query = DisplayText = value;
        ExactItemId = null;
        editing = true;
    }
}
