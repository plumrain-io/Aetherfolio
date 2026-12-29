namespace Aetherfolio.Core;

/// <summary>用户提交时解析的品质快捷语法；只有末尾精确大写 HQ 才是快捷后缀。</summary>
public static class ItemSearchText
{
    public static bool TryRemoveHqSuffix(string query, out string text)
    {
        text = query;
        var trimmed = query.AsSpan().Trim();
        if (!trimmed.EndsWith("HQ", StringComparison.Ordinal))
            return false;
        var keywords = trimmed[..^2].Trim();
        // 单独的HQ仍是普通查询，不能变成全目录的品质筛选。
        if (keywords.IsEmpty)
            return false;
        text = keywords.ToString();
        return true;
    }
}
