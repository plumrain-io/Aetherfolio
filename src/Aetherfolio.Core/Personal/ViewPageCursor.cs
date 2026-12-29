using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aetherfolio.Core;

/// <summary>页码属于视图，不进入可复用的命名筛选；只保存查询指纹与有界整数。</summary>
public sealed record ViewPageCursor(string QueryKey, int Page, int PageSize)
{
    public const int MaximumPage = 1_000_000;
    [JsonIgnore]
    public bool IsValid => Page is >= 0 and <= MaximumPage && PageSize is >= 1 and <= 100
        && QueryKey is { Length: 64 } && QueryKey.All(char.IsAsciiHexDigit);
}

public static class ItemViewPageCursor
{
    public static ViewPageCursor? Capture(ItemBrowseQuery query)
    {
        // 会话内雇员编号不稳定；不能在下一次会话将其页码用于其他雇员。
        if (query.Owner != 0 || query.Page is < 0 or > ViewPageCursor.MaximumPage || query.PageSize is < 1 or > 100)
            return null;
        return new(Key(query), query.Page, query.PageSize);
    }

    public static int Restore(ViewPageCursor? cursor, ItemBrowseQuery query)
        => cursor is { IsValid: true } && query.Owner == 0 && cursor.PageSize == query.PageSize
            && string.Equals(cursor.QueryKey, Key(query), StringComparison.Ordinal)
            ? cursor.Page : 0;

    private static string Key(ItemBrowseQuery query)
    {
        var filter = ItemBrowseFilter.FromQuery(query);
        // 持有开关不属于命名筛选，但改变它会改变分页边界，必须参与视图指纹。
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Format = 1,
            Filter = filter with
            {
                Options = filter.Options ?? new()
            },
            query.OwnedOnly,
            query.PageSize
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}
