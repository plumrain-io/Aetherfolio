namespace Aetherfolio.Infrastructure;

/// <summary>全局轻量外观状态，不包含角色、雇员、查询正文、物品或结果集。</summary>
public sealed record MainWindowNavigationState(WorkspacePage Page, bool Collapsed, float Width, bool WidthCustomized = true)
{
    public const float DefaultWidth = 210;
    public static MainWindowNavigationState Normalize(string? page, bool collapsed, float width, bool widthCustomized = true)
    {
        // 配置使用稳定名字；不接受枚举数字，避免页面顺序变化时跳到其他功能。
        var selected = Enum.TryParse<WorkspacePage>(page, out var value) && Enum.IsDefined(value)
            && string.Equals(value.ToString(), page, StringComparison.Ordinal) ? value : WorkspacePage.Overview;
        // 自动宽度只由当前字体和内容决定，不把每帧测量结果写成新的用户偏好。
        return new(selected, collapsed, widthCustomized && float.IsFinite(width) ? Math.Clamp(width, 128, 420) : DefaultWidth,
            widthCustomized);
    }
}

/// <summary>事件触发保存，重复成功状态不写盘；保存失败只报告一次事件并保留会话状态供显式重试。</summary>
public sealed class MainWindowNavigationPreference
{
    private readonly Action save;
    private readonly Action<string, Exception> report;
    private readonly bool writable;
    private MainWindowNavigationState persisted;
    private PageNavigationHistory persistedHistory;
    public MainWindowNavigationState Value
    {
        get; private set;
    }
    public PageNavigationHistory History
    {
        get; private set;
    }
    public string? ErrorKey
    {
        get; private set;
    }

    public MainWindowNavigationPreference(MainWindowNavigationState initial, Action save,
        Action<string, Exception> report, bool writable = true, PageNavigationHistory? history = null)
    {
        Value = persisted = MainWindowNavigationState.Normalize(initial.Page.ToString(), initial.Collapsed, initial.Width, initial.WidthCustomized);
        History = persistedHistory = history?.Current == Value.Page ? history : PageNavigationHistory.Start(Value.Page);
        this.save = save;
        this.report = report;
        this.writable = writable;
        ErrorKey = writable ? null : "preferences.readOnly";
    }

    public void Set(WorkspacePage page, bool collapsed, float width, PageNavigationHistory? history = null, bool widthCustomized = true)
    {
        Value = MainWindowNavigationState.Normalize(page.ToString(), collapsed, width, widthCustomized);
        History = history?.Current == Value.Page ? history : History.Visit(Value.Page);
        if (!writable)
            return;
        if (Value == persisted && History.Matches(persistedHistory))
        {
            ErrorKey = null;
            return;
        }
        try
        {
            save();
            persisted = Value;
            persistedHistory = History;
            ErrorKey = null;
        }
        catch (Exception ex)
        {
            ErrorKey = "preferences.saveFailed";
            ExceptionBoundary.Run("settings.navigation.report", () => report("settings.navigation.save", ex), (_, _) => { });
        }
    }
}
