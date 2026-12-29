namespace Aetherfolio.Infrastructure;

/// <summary>只保存稳定页面标识的有界历史；不持有筛选、选中项、角色或目录对象。</summary>
public sealed class PageNavigationHistory
{
    public const int Capacity = 16;
    public IReadOnlyList<WorkspacePage> Pages
    {
        get;
    }
    public int Position
    {
        get;
    }
    public WorkspacePage Current => Pages[Position];
    public WorkspacePage? Previous => Position > 0 ? Pages[Position - 1] : null;
    public WorkspacePage? Next => Position + 1 < Pages.Count ? Pages[Position + 1] : null;

    private PageNavigationHistory(WorkspacePage[] pages, int position)
    {
        Pages = Array.AsReadOnly(pages);
        Position = position;
    }

    public static PageNavigationHistory Start(WorkspacePage page)
        => new([Enum.IsDefined(page) ? page : WorkspacePage.Overview], 0);

    public static PageNavigationHistory Restore(WorkspacePage current, IReadOnlyList<string>? names, int position)
    {
        var fallback = Start(current);
        if (names is null || names.Count is < 1 or > Capacity || position < 0 || position >= names.Count)
            return fallback;
        var pages = new WorkspacePage[names.Count];
        for (var i = 0; i < names.Count; i++)
        {
            // 不接受数字、旧名字或大小写近似；坏游标不能将用户恢复到另一个页面。
            if (!Enum.TryParse<WorkspacePage>(names[i], out var page) || !Enum.IsDefined(page)
                || !string.Equals(names[i], page.ToString(), StringComparison.Ordinal)
                || i > 0 && pages[i - 1] == page)
                return fallback;
            pages[i] = page;
        }
        return pages[position] == fallback.Current ? new(pages, position) : fallback;
    }

    public PageNavigationHistory Visit(WorkspacePage page)
    {
        if (!Enum.IsDefined(page) || Current == page)
            return this;
        var start = Math.Max(0, Position + 2 - Capacity);
        var pages = Pages.Skip(start).Take(Position + 1 - start).Append(page).ToArray();
        return new(pages, pages.Length - 1);
    }

    public PageNavigationHistory? Move(bool forward)
    {
        var position = Position + (forward ? 1 : -1);
        return position >= 0 && position < Pages.Count ? new(Pages.ToArray(), position) : null;
    }

    public bool Matches(PageNavigationHistory other)
        => Position == other.Position && Pages.SequenceEqual(other.Pages);
}
